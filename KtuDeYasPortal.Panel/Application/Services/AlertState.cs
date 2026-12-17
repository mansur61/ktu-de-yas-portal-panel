using System.Collections.Concurrent;

namespace KtuDeYasPortal.Panel.Application.Services;

public sealed record FieldAlert(
    string AlarmId,
    string DeviceId,
    string LocationId,
    string Severity,
    string Message,
    DateTime Timestamp,
    string? Metric,
    double? Value,
    double? Threshold,
    bool IsActive = true,
    Guid? StructureId = null);

/// <summary>Portal kullanıcılarının "Merkeze İlet" ile gönderdiği escalation DTO.</summary>
public sealed record PortalEscalation(
    Guid     Id,
    string   AlarmId,
    string   DeviceId,
    string?  LocationId,
    string   Severity,
    string   Message,
    string   EscalatedBy,
    Guid?    StructureId,
    string?  Note,
    DateTime EscalatedAt);

/// <summary>
/// Redis'ten gelen son saha alertlerinin ve portal escalation'larının
/// panel belleğindeki canlı listesi. Saha geçmişi açılışta Redis'ten yüklenir.
/// </summary>
public sealed class AlertState
{
    private readonly ConcurrentDictionary<string, FieldAlert> _alerts = new(StringComparer.OrdinalIgnoreCase);

    public event Action<FieldAlert>?        OnFieldAlertReceived;
    public event Action<FieldAlert>?        OnRuleTriggered;
    public event Action<PortalEscalation>?  OnEscalationReceived;

    public IEnumerable<FieldAlert> ActiveFieldAlerts => _alerts.Values.Where(alert => alert.IsActive);

    public int FieldAlertCount => _alerts.Values.Count(a=>a.IsActive);

    public IReadOnlyList<FieldAlert> FieldAlerts => _alerts.Values
        .OrderByDescending(alert => alert.Timestamp)
        .Take(100)
        .ToList();

    public void ResolveIfUnchanged(FieldAlert observed)
    {
        var resolved = observed with { IsActive = false };
        if (observed.IsActive && _alerts.TryUpdate(observed.AlarmId, resolved, observed))
            OnFieldAlertReceived?.Invoke(resolved);
    }

    public void UpsertFieldAlert(FieldAlert alert, bool ruleTriggered = false)
    {
        if (!alert.IsActive && _alerts.TryGetValue(alert.AlarmId,out var previous)) alert=previous with {IsActive=false, Timestamp=alert.Timestamp};
        _alerts[alert.AlarmId] = alert;
        OnFieldAlertReceived?.Invoke(alert);
        if (ruleTriggered && alert.IsActive) OnRuleTriggered?.Invoke(alert);
    }

    /// <summary>
    /// PanelRealtimeForwarder tarafından paydaş eskalasyon mesajı geldiğinde
    /// çağrılır; Paydaş Alertleri sayfasına iletir.
    /// </summary>
    public void PushEscalation(PortalEscalation escalation) =>
        OnEscalationReceived?.Invoke(escalation);
}
