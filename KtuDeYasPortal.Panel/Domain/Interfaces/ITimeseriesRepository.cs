namespace KtuDeYasPortal.Panel.Domain.Interfaces;

public record SensorDataPoint(
    string DeviceId,
    string LocationId,
    DateTime Timestamp,
    Dictionary<string, double> Metrics,
    List<double>? Samples = null, double? SamplingRate = null);

public interface ITimeseriesRepository
{
    Task<SensorDataPoint?> GetLatestAsync(
        string deviceId,
        Guid structureId,
        CancellationToken ct = default);

    Task<List<SensorDataPoint>> QueryAsync(
        string? deviceId,
        string? locationId,
        DateTime from,
        DateTime to,
        int limit = 1000,
        string? structureId = null,
        CancellationToken ct = default);
}
