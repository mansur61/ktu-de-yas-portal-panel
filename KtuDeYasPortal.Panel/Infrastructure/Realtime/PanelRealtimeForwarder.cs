using System.Text.Json;
using DeYas.Contracts.Realtime;
using DeYas.Realtime;
using KtuDeYasPortal.Panel.Application.Services;

namespace KtuDeYasPortal.Panel.Infrastructure.Realtime;

/// <summary>
/// Panel-side Redis Pub/Sub message handler.
///
/// Data flow (fully independent of Portal):
///   Kafka → Timeseries Service → TimescaleDB insert
///   → Redis Pub/Sub (timeseries.updated)
///   → PanelRealtimeForwarder.HandleAsync (this class)
///   → SensorDataState.Update (singleton in-memory state)
///   → Blazor components re-render via OnSensorDataReceived event
///
/// The panel subscribes directly to Redis — no dependency on the Portal process.
/// </summary>
public sealed class PanelRealtimeForwarder : IRealtimeMessageHandler
{
    private readonly SensorDataState _state;
    private readonly AlertState _alertState;
    private readonly ILogger<PanelRealtimeForwarder> _logger;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public PanelRealtimeForwarder(
        SensorDataState state,
        AlertState alertState,
        ILogger<PanelRealtimeForwarder> logger)
    {
        _state      = state;
        _alertState = alertState;
        _logger     = logger;
    }

    public async Task HandleAsync(string channel, string message, CancellationToken ct = default)
    {
        try
        {
            if (channel == RealtimeChannels.FieldAlertCreated || channel == RealtimeChannels.AlarmCreated || channel == RealtimeChannels.AlarmResolved)
                await HandleFieldAlertCreatedAsync(message, channel == RealtimeChannels.AlarmResolved);
            else if (channel == RealtimeChannels.TimeseriesUpdated || channel == RealtimeChannels.SensorUpdated)
                await HandleTimeseriesAsync(message);
            else if (channel == RealtimeChannels.StakeholderAlertEscalated)
                HandleEscalationAsync(message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[panel-forwarder] Parse error ch={Channel}", channel);
        }
    }

    private Task HandleFieldAlertCreatedAsync(string json, bool resolved = false)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var payload = root.TryGetPropertyIgnoreCase("payload", out var p) ? p : root;
        if (payload.TryGetString("source") == "alert-evaluator" && payload.TryGetString("severity") != "critical") return Task.CompletedTask;
        var alarmId = payload.TryGetString("alarmId") ?? root.TryGetString("alarmId") ?? Guid.NewGuid().ToString("N");
        var deviceId = payload.TryGetString("deviceId") ?? root.TryGetString("deviceId") ?? "unknown";

        var alert = new FieldAlert(
            AlarmId: alarmId,
            DeviceId: deviceId,
            LocationId: payload.TryGetString("locationId") ?? root.TryGetString("locationId") ?? "default",
            Severity: payload.TryGetString("severity") ?? root.TryGetString("severity") ?? "warning",
            Message: payload.TryGetString("message") ?? root.TryGetString("message") ?? "Yeni alert",
            Timestamp: payload.TryGetDateTime(),
            Metric: payload.TryGetString("metric") ?? root.TryGetString("metric"),
            Value: payload.TryGetNumber("value"),
            Threshold: payload.TryGetNumber("threshold"),
            IsActive: !resolved && (!payload.TryGetPropertyIgnoreCase("isActive",out var active) || active.ValueKind == JsonValueKind.True),
            StructureId: payload.TryGetGuid("structureId") ?? root.TryGetGuid("structureId")
                ?? payload.TryGetGuid("structure_id") ?? root.TryGetGuid("structure_id"));

        _alertState.UpsertFieldAlert(alert, ruleTriggered: payload.TryGetString("source") == "alert-evaluator");
        _logger.LogInformation("[panel-forwarder] Field alert received alarm={AlarmId} device={DeviceId}", alarmId, deviceId);
        return Task.CompletedTask;
    }

    private void HandleEscalationAsync(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var payload = root.TryGetPropertyIgnoreCase("payload", out var p) ? p : root;

            var idStr = payload.TryGetString("id") ?? root.TryGetString("id") ?? Guid.NewGuid().ToString();
            _ = Guid.TryParse(idStr, out var id);

            var structureIdStr = payload.TryGetString("structureId") ?? root.TryGetString("structureId");
            Guid? structureId = Guid.TryParse(structureIdStr, out var sid) ? sid : null;

            DateTime escalatedAt = DateTime.UtcNow;
            if (payload.TryGetPropertyIgnoreCase("escalatedAt", out var ts) && ts.TryGetDateTime(out var dt))
                escalatedAt = dt;

            var escalation = new PortalEscalation(
                Id:          id,
                AlarmId:     payload.TryGetString("alarmId")     ?? root.TryGetString("alarmId")     ?? string.Empty,
                DeviceId:    payload.TryGetString("deviceId")    ?? root.TryGetString("deviceId")    ?? "unknown",
                LocationId:  payload.TryGetString("locationId")  ?? root.TryGetString("locationId"),
                Severity:    payload.TryGetString("severity")    ?? root.TryGetString("severity")    ?? "warning",
                Message:     payload.TryGetString("message")     ?? root.TryGetString("message")     ?? string.Empty,
                EscalatedBy: payload.TryGetString("escalatedBy") ?? root.TryGetString("escalatedBy") ?? string.Empty,
                StructureId: structureId,
                Note:        payload.TryGetString("note")        ?? root.TryGetString("note"),
                EscalatedAt: escalatedAt);

            _alertState.PushEscalation(escalation);
            _logger.LogInformation(
                "[panel-forwarder] Escalation received id={Id} device={DeviceId} by={By}",
                escalation.Id, escalation.DeviceId, escalation.EscalatedBy);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[panel-forwarder] Escalation parse error");
        }
    }

    private Task HandleTimeseriesAsync(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        // Unwrap envelope: { eventType, payload: { deviceId, metrics, ... } }
        var payload = root.TryGetPropertyIgnoreCase("payload", out var p)
            ? p
            : root;

        var deviceId = payload.TryGetString("deviceId")
                    ?? root.TryGetString("deviceId")
                    ?? payload.TryGetString("device_id")
                    ?? root.TryGetString("device_id")
                    ?? payload.TryGetString("sensorId")
                    ?? root.TryGetString("sensorId")
                    ?? payload.TryGetString("sensor_id")
                    ?? root.TryGetString("sensor_id")
                    ?? string.Empty;

        if (string.IsNullOrWhiteSpace(deviceId))
        {
            _logger.LogDebug("[panel-forwarder] Skipped — deviceId missing");
            return Task.CompletedTask;
        }

        // Parse metrics — try nested "metrics" object first, then flat keys
        var metrics = payload.TryGetMetrics();
        if (metrics.Count == 0) metrics = root.TryGetMetrics();
        if (metrics.Count == 0) metrics = payload.TryGetFlatMetrics();
        if (metrics.Count == 0) metrics = root.TryGetFlatMetrics();

        var evt = new SensorUpdatedEvent(
            SensorId     : payload.TryGetString("sensorId")
                        ?? root.TryGetString("sensorId")
                        ?? payload.TryGetString("sensor_id")
                        ?? root.TryGetString("sensor_id")
                        ?? deviceId,
            DeviceId     : deviceId,
            LocationId   : payload.TryGetString("locationId")
                        ?? root.TryGetString("locationId")
                        ?? payload.TryGetString("location_id")
                        ?? root.TryGetString("location_id")
                        ?? "default",
            CurrentValue : metrics.Values.FirstOrDefault(),
            MetricKey    : metrics.Keys.FirstOrDefault() ?? "value",
            Timestamp    : payload.TryGetDateTime(),
            Status       : "ok",
            AllMetrics   : metrics,
            StructureId  : payload.TryGetGuid("structureId") ?? root.TryGetGuid("structureId")
                         ?? payload.TryGetGuid("structure_id") ?? root.TryGetGuid("structure_id"));

        _logger.LogDebug(
            "[panel-forwarder] device={DeviceId} metrics={Count}",
            evt.DeviceId, evt.AllMetrics.Count);

        _state.Update(evt);
        return Task.CompletedTask;
    }
}

// ── JSON helpers (self-contained, no dependency on portal's extensions) ────────

file static class JsonElementExtensions
{
    public static bool TryGetPropertyIgnoreCase(this JsonElement el, string name, out JsonElement value)
    {
        foreach (var prop in el.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    public static string? TryGetString(this JsonElement el, string key) =>
        el.TryGetPropertyIgnoreCase(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    public static Guid? TryGetGuid(this JsonElement el, string key) =>
        Guid.TryParse(el.TryGetString(key), out var value) ? value : null;

    public static DateTime TryGetDateTime(this JsonElement el, string key = "timestamp")
    {
        if (el.TryGetPropertyIgnoreCase(key, out var v) && v.TryGetDateTime(out var dt))
            return dt;
        return DateTime.UtcNow;
    }

    private static bool TryGetNumber(this JsonElement v, out double d)
    {
        if (v.TryGetDouble(out d)) return true;
        if (v.ValueKind == JsonValueKind.String &&
            double.TryParse(v.GetString(),
                System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out d))
            return true;
        d = 0;
        return false;
    }

    public static double? TryGetNumber(this JsonElement el, string key) =>
        el.TryGetPropertyIgnoreCase(key, out var value) && value.TryGetNumber(out var number) ? number : null;

    public static Dictionary<string, double> TryGetMetrics(this JsonElement el)
    {
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (!el.TryGetPropertyIgnoreCase("metrics", out var m) ||
            m.ValueKind != JsonValueKind.Object)
            return result;

        foreach (var p in m.EnumerateObject())
            if (p.Value.TryGetNumber(out var d)) result[p.Name] = d;
        return result;
    }

    private static readonly HashSet<string> MetaKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "deviceId","sensorId","locationId","timestamp","status","eventType",
        "payload","id","sourceClientId","serviceType","protocolType","dataKind","metrics"
    };

    public static Dictionary<string, double> TryGetFlatMetrics(this JsonElement el)
    {
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in el.EnumerateObject())
        {
            if (MetaKeys.Contains(p.Name)) continue;
            if (p.Value.TryGetNumber(out var d)) result[p.Name] = d;
        }
        return result;
    }
}
