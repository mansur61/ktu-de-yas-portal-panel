using DeYas.Contracts.Sensors;
using KtuDeYasPortal.Panel.Application.UseCases;
using KtuDeYasPortal.Panel.Domain.Entities;
using KtuDeYasPortal.Panel.Domain.Interfaces;
using KtuDeYasPortal.Panel.Infrastructure.Persistence;

namespace KtuDeYasPortal.Panel.Application.Services;

public sealed record MonitoredSensor(Guid SiteId, string SiteName, Sensor Sensor, SensorDataPoint? Reading);
public sealed record SensorIssue(Guid SiteId, string SiteName, Sensor Sensor, string Status, string? Reason);

public sealed record PanelAlertSnapshot(IReadOnlyList<MonitoredSensor> Sensors, IReadOnlyList<AlertRuleDto> Rules, bool Partial)
{
    public IReadOnlyDictionary<Guid, string> Sites { get; init; } = new Dictionary<Guid, string>();
    // A received alert and an exceeded threshold may describe the same sensor.
    // Keep computed states out of the Redis notification history.
    public List<SensorIssue> CurrentIssues(AlertState alerts, SensorDataState live, DateTime now, bool thresholdsOnly = false)
    {
        var active = alerts.ActiveFieldAlerts.ToLookup(a => (a.DeviceId, a.LocationId));
        var issues = new List<SensorIssue>();
        foreach (var (siteId, siteName, sensor, reading) in Sensors)
        {
            var (status, _) = PanelSensorHealth.Evaluate(sensor, siteId, reading,
                live.GetLatestForStructure(sensor.DeviceId, siteId),
                active[(sensor.DeviceId, sensor.LocationId)], Rules, now, thresholdsOnly, out var reason);
            if (status is "critical" or "warning")
                issues.Add(new(siteId, siteName, sensor, status, reason));
        }
        return issues.OrderByDescending(i => i.Status == "critical").ThenBy(i => i.SiteName)
            .ThenBy(i => i.Sensor.EffectiveDisplayName).ToList();
    }
}

public sealed class PanelAlertReader(IStructureRepository structures, StructureUseCases inventory,
    AlertRuleHttpRepository rules, ITimeseriesRepository measurements, ILogger<PanelAlertReader> logger)
{
    public async Task<PanelAlertSnapshot> ReadAsync(CancellationToken ct)
    {
        var sites = await structures.GetAllWithSensorsAsync(ct);
        var registered = (await inventory.GetAllSensorsAsync(ct)).ToDictionary(s => s.Id);
        var failed = 0;
        List<AlertRuleDto> thresholds;
        try { thresholds = await rules.GetAllAsync(ct); }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            logger.LogWarning(ex, "Alarm kuralları okunamadı.");
            failed++;
            thresholds = [];
        }

        var links = sites.SelectMany(site => site.Sensors.Select(link => (site.Id, site.Name, link.SensorId)))
            .DistinctBy(x => (x.Id, x.SensorId));
        var result = new System.Collections.Concurrent.ConcurrentBag<MonitoredSensor>();
        await Parallel.ForEachAsync(links, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 4 },
            async (link, token) =>
            {
                if (!registered.TryGetValue(link.SensorId, out var sensor))
                {
                    Interlocked.Increment(ref failed);
                    return;
                }
                SensorDataPoint? reading = null;
                if (sensor.SensorType != SensorType.Camera)
                {
                    try { reading = await measurements.GetLatestAsync(sensor.DeviceId, link.Id, token); }
                    catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException or InvalidDataException or System.Text.Json.JsonException)
                    {
                        logger.LogWarning(ex, "Son ölçüm alınamadı: {SensorId}", sensor.Id);
                        Interlocked.Increment(ref failed);
                    }
                }
                result.Add(new(link.Id, link.Name, sensor, reading));
            });
        return new(result.ToArray(), thresholds, failed > 0)
        {
            Sites = sites.OrderBy(s => s.Name).ToDictionary(s => s.Id, s => s.Name)
        };
    }
}
