using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KtuDeYasPortal.Panel.Infrastructure.Persistence;

/// <summary>
/// alert-config-service /api/alert-rules endpoint'lerine HTTP üzerinden erişim.
/// Panel doğrudan DB'ye bağlanmaz.
/// </summary>
public sealed class AlarmApprovalData(string reason, int minutes)
{
    public string Reason => reason;
    public int Minutes => minutes;
}

public class AlertRuleHttpRepository
{
    private readonly HttpClient _http;
    private static readonly JsonSerializerOptions _json = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public AlertRuleHttpRepository(KtuDeYasPortal.Panel.Infrastructure.Persistence.PanelApiClients factory)
    {
        _http = factory.CreateClient("alert-config-api");
    }

    public async Task<List<AlertRuleDto>> GetAllAsync(CancellationToken ct = default)
    {
        var result = await _http.GetFromJsonAsync<List<AlertRuleDto>>("api/alert-rules", _json, ct);
        return result ?? [];
    }

    public async Task<Dictionary<Guid, DateTime>> SilencesAsync() =>
        await _http.GetFromJsonAsync<Dictionary<Guid, DateTime>>("api/alert-rules/silences") ?? [];

    public Task SaveAsync(Guid? id, AlertRuleDto dto, AlarmApprovalData approval)
    {
        dto.Reason = approval.Reason;
        return SendAsync(id.HasValue ? HttpMethod.Put : HttpMethod.Post,
            id.HasValue ? $"api/alert-rules/{id}" : "api/alert-rules", dto);
    }

    public Task DeleteAsync(Guid id, AlarmApprovalData approval) =>
        SendAsync(HttpMethod.Delete, $"api/alert-rules/{id}", new { approval.Reason });

    public Task SilenceAsync(Guid id, AlarmApprovalData approval) =>
        SendAsync(HttpMethod.Post, $"api/alert-rules/{id}/silence", new { approval.Reason, approval.Minutes });

    public Task CloseAsync(Guid id, AlarmApprovalData approval) =>
        SendAsync(HttpMethod.Post, $"api/anomaly-events/{id}/close", new { note = approval.Reason });

    private async Task SendAsync(HttpMethod method, string path, object body)
    {
        using var request = new HttpRequestMessage(method, new Uri(_http.BaseAddress!, path)) { Content = JsonContent.Create(body) };
        using var response = await _http.SendAsync(request);
        response.EnsureSuccessStatusCode();
    }
}

public class AlertRuleDto
{
    public string? Reason { get; set; }
    public DeYas.Contracts.SensorAlarmGroup? SensorGroup { get; set; }
    public Guid? StructureId { get; set; }
    public string? SensorType { get; set; }
    public Guid     Id         { get; set; }
    public string   DeviceId   { get; set; } = string.Empty;
    public string   Metric     { get; set; } = string.Empty;
    public string   Operator   { get; set; } = ">";
    public double   Threshold  { get; set; }
    public double? ThresholdLower { get; set; }
    public double? ThresholdUpper { get; set; }
    public TimeOnly? StartTime { get; set; }
    public TimeOnly? EndTime { get; set; }
    public string TimeZoneId { get; set; } = "Europe/Istanbul";
    public string   Severity   { get; set; } = "warning";
    public bool     IsActive   { get; set; } = true;
    /// <summary>"timeseries" | "video" | "lidar" | "media" | "*"</summary>
    public string   DataSource { get; set; } = "timeseries";
    public DateTime CreatedAt  { get; set; }
    public DateTime UpdatedAt  { get; set; }
}
