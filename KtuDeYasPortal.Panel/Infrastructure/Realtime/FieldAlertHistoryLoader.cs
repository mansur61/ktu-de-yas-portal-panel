using System.Net.Http.Json;
using System.Text.Json;
using DeYas.Realtime;
using KtuDeYasPortal.Panel.Application.Services;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace KtuDeYasPortal.Panel.Infrastructure.Realtime;

/// <summary>
/// Redis Pub/Sub geçmiş tutmadığı için panel başlangıcında son saha alertlerini
/// kalıcı Redis indeksinden yükler. Paydaş alert akışını kullanmaz.
/// </summary>
public sealed class FieldAlertHistoryLoader : BackgroundService
{
    private const string FieldAlertHash = "deyas:field-alerts";
    private const string FieldAlertOrder = "deyas:field-alerts:order";

    private readonly IHttpClientFactory _clients;
    private readonly RealtimeOptions _options;
    private readonly AlertState _state;
    private readonly ILogger<FieldAlertHistoryLoader> _logger;

    public FieldAlertHistoryLoader(IHttpClientFactory clients, IOptions<RealtimeOptions> options, AlertState state, ILogger<FieldAlertHistoryLoader> logger)
    {
        _clients = clients;
        _options = options.Value;
        _state = state;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled) return;
        await RestoreAsync();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        do
        {
            try
            {
                foreach (var batch in _state.ActiveFieldAlerts.Chunk(200))
                {
                    using var client = _clients.CreateClient("alert-config-api");
                    using var response = await client.PostAsJsonAsync("api/alarms/closed-notifications",
                        batch.Select(a => a.AlarmId).ToArray(), stoppingToken);
                    response.EnsureSuccessStatusCode();
                    var closed = await response.Content.ReadFromJsonAsync<ClosedNotification[]>(stoppingToken);
                    if (closed is null) continue;
                    var keys = closed.ToHashSet();
                    foreach (var alert in batch)
                        if (keys.Contains(new(alert.AlarmId, alert.DeviceId, alert.StructureId)))
                            _state.ResolveIfUnchanged(alert);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Saha alarm kapanışları doğrulanamadı. Aktif bildirimler korunuyor.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private sealed record ClosedNotification(string AlarmId, string DeviceId, Guid? StructureId);

    private async Task RestoreAsync()
    {

        try
        {
            var cfg = ConfigurationOptions.Parse(_options.ConnectionString);
            cfg.AbortOnConnectFail = false;
            cfg.ConnectRetry = 5;
            cfg.ReconnectRetryPolicy = new ExponentialRetry(1_000, 30_000);

            await using var mux = await ConnectionMultiplexer.ConnectAsync(cfg).ConfigureAwait(false);
            var db = mux.GetDatabase();
            var alarmIds = await db.SortedSetRangeByRankAsync(FieldAlertOrder, 0, 99, Order.Descending).ConfigureAwait(false);
            if (alarmIds.Length == 0) return;

            var values = await db.HashGetAsync(FieldAlertHash, alarmIds).ConfigureAwait(false);
            var loaded = 0;
            foreach (var value in values)
            {
                if (!value.HasValue) continue;
                var alert = JsonSerializer.Deserialize<PersistedFieldAlert>(value.ToString(), new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });
                if (alert is null) continue;

                _state.UpsertFieldAlert(new FieldAlert(
                    alert.AlarmId, alert.DeviceId, alert.LocationId ?? "default",
                    alert.Severity, alert.Message, alert.Timestamp,
                    alert.Metric, alert.Value, alert.Threshold, StructureId: alert.StructureId));
                loaded++;
            }

            _logger.LogInformation("[field-alert-history] Redis'ten {Count} saha alerti yüklendi", loaded);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[field-alert-history] Saha alert geçmişi yüklenemedi");
        }
    }

    private sealed record PersistedFieldAlert(
        string AlarmId, string DeviceId, string? LocationId, string Severity,
        string Message, DateTime Timestamp, string? Metric, double? Value, double? Threshold, Guid? StructureId = null);
}
