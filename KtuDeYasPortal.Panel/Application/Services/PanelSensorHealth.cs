using DeYas.Contracts;
using DeYas.Contracts.Realtime;
using KtuDeYasPortal.Panel.Domain.Entities;
using KtuDeYasPortal.Panel.Domain.Interfaces;
using KtuDeYasPortal.Panel.Infrastructure.Persistence;

namespace KtuDeYasPortal.Panel.Application.Services;

public static class PanelSensorHealth
{
    public static (string Status, DateTime? Seen) Evaluate(Sensor sensor, Guid siteId,
        SensorDataPoint? stored, SensorUpdatedEvent? live, IEnumerable<FieldAlert> alerts,
        IEnumerable<AlertRuleDto> rules, DateTime now, bool thresholdsOnly = false)
    {
        if (live?.LocationId != sensor.LocationId || live?.StructureId is Guid id && id != siteId) live = null;
        if (stored?.LocationId != sensor.LocationId) stored = null;
        var seen = stored?.Timestamp;
        if (live != null && (seen == null || live.Timestamp > seen)) seen = live.Timestamp;
        var severity = thresholdsOnly ? new List<string>() : alerts.Where(a => a.IsActive && a.DeviceId == sensor.DeviceId && a.LocationId == sensor.LocationId
            && (a.StructureId == null || a.StructureId == siteId)).Select(a => a.Severity).ToList();
        if (sensor.IsActive && sensor.IsEnabled)
        {
            foreach (var rule in rules)
            {
                if (!rule.IsActive || rule.StructureId is Guid site && site != siteId ||
                    rule.SensorType != null && !string.Equals(rule.SensorType, sensor.SensorType.ToString(), StringComparison.OrdinalIgnoreCase) ||
                    rule.DeviceId != "*" && rule.DeviceId != sensor.DeviceId || rule.DataSource is not ("timeseries" or "*")) continue;
                var time = stored?.Timestamp;
                IEnumerable<double> values = [];
                if (stored != null && stored.Metrics.TryGetValue(rule.Metric, out var scalar)) values = [scalar];
                if (rule.Metric.Equals("samples", StringComparison.OrdinalIgnoreCase) && stored?.Samples is { Count: > 0 } samples)
                    values = values.Concat(samples);
                if (live != null && (time == null || live.Timestamp >= time) && live.AllMetrics.TryGetValue(rule.Metric, out var current))
                {
                    values = time == live.Timestamp ? values.Prepend(current) : [current];
                    time = live.Timestamp;
                }
                if (time.HasValue && MonitoringHealth.Sensor(time, null, [], now) != "no-data" &&
                    MonitoringHealth.WithinWindow(time.Value, rule.StartTime, rule.EndTime, rule.TimeZoneId) &&
                    values.Any(v => double.IsFinite(v) && MonitoringHealth.ThresholdMatches(v, rule.Operator,
                        rule.Threshold, rule.ThresholdLower, rule.ThresholdUpper)))
                    severity.Add(rule.Severity);
            }
        }
        var status = MonitoringHealth.Sensor(seen, thresholdsOnly ? null : live?.Status ?? (sensor.Status.ToString() is "Warning" or "Alarm" ? sensor.Status.ToString() : null), severity, now);
        return (status == "healthy" && (!sensor.IsActive || !sensor.IsEnabled) ? "no-data" : status, seen);
    }
}
