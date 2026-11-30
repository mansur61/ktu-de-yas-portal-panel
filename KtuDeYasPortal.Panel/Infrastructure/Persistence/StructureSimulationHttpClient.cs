using System.Net.Http.Json;
using System.Text.Json;

namespace KtuDeYasPortal.Panel.Infrastructure.Persistence;

public interface IStructureSimulationClient
{
    Task CaptureCameraAsync(string edgeApiUrl, Guid structureId, string deviceId, CancellationToken ct = default);
    Task<EdgeLifecycleState> GetStateAsync(string edgeApiUrl, Guid structureId, CancellationToken ct = default);
    Task StartAsync(string edgeApiUrl, Guid structureId, CancellationToken ct = default);
    Task SyncLocalModeAsync(string edgeApiUrl, Guid structureId, CancellationToken ct = default);
    Task StopAsync(string edgeApiUrl, Guid structureId, CancellationToken ct = default);
    Task SetMonitoringAsync(string edgeApiUrl, Guid structureId, bool enabled, CancellationToken ct = default);
    Task SetForwardingAsync(string edgeApiUrl, Guid structureId, bool enabled, CancellationToken ct = default);
    Task UpdateConfigAsync(string edgeApiUrl, EdgeConfigUpdateRequest request, CancellationToken ct = default);
}

public sealed record EdgeConfigUpdateRequest(
    Guid Id, string Name, string? Description, string? Province, string? District,
    double? Latitude, double? Longitude, string? Address, string? StructureType,
    string? NodeRedUrl, string? EdgeApiUrl, bool IsActive, string? ApiBaseUrl = null,
    bool AutoRegister = true);

public sealed class EdgeLifecycleState
{
    public Guid StructureId { get; init; }
    public bool? MonitoringEnabled { get; init; }
    public bool LocalPipelinesEnabled { get; init; }
    public bool? LocalMonitoringEnabled { get; init; }
    public bool ForwardingEnabled { get; init; }
    public Dictionary<string, EdgeDeviceLifecycleState> DeviceStates { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class EdgeDeviceLifecycleState
{
    public bool RuntimeEnabled { get; init; } = true;
    public bool ForwardingEnabled { get; init; } = true;
}

public sealed class StructureSimulationHttpClient : IStructureSimulationClient
{
    private readonly KtuDeYasPortal.Panel.Infrastructure.Persistence.PanelApiClients _factory;

    public StructureSimulationHttpClient(KtuDeYasPortal.Panel.Infrastructure.Persistence.PanelApiClients factory) => _factory = factory;

    public async Task CaptureCameraAsync(string edgeApiUrl, Guid structureId, string deviceId, CancellationToken ct = default)
    {
        using var http = CreateEdgeClient(edgeApiUrl);
        using var response = await http.PostAsync($"api/edge/cameras/{structureId}/{Uri.EscapeDataString(deviceId)}/capture", null, ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"[{(int)response.StatusCode}] {await response.Content.ReadAsStringAsync(ct)}");
    }

    public async Task<EdgeLifecycleState> GetStateAsync(string edgeApiUrl, Guid structureId, CancellationToken ct = default)
    {
        using var http = CreateEdgeClient(edgeApiUrl);
        var state = await http.GetFromJsonAsync<EdgeLifecycleState>($"api/edge/lifecycle/{structureId}", ct);
        return state ?? throw new InvalidOperationException("Edge lifecycle durumu boş döndü.");
    }

    public async Task SyncLocalModeAsync(string edgeApiUrl, Guid structureId, CancellationToken ct = default)
    {
        using var http = CreateEdgeClient(edgeApiUrl);
        using var response = await http.PostAsync($"api/edge/lifecycle/local-monitoring/{structureId}/sync", null, ct);
        response.EnsureSuccessStatusCode();
    }

    public async Task StartAsync(string edgeApiUrl, Guid structureId, CancellationToken ct = default)
    {
        using var http = CreateEdgeClient(edgeApiUrl);
        var resp = await http.PostAsync($"api/edge/lifecycle/start/{structureId}", null, ct);

        if (!resp.IsSuccessStatusCode)
        {
            // Hata detayını body'den oku
            string detail;
            try
            {
                var body = await resp.Content.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;

                if (root.TryGetProperty("detail", out var d))
                    detail = d.GetString() ?? body;
                else if (root.TryGetProperty("error", out var e))
                    detail = e.GetString() ?? body;
                else
                    detail = body;
            }
            catch
            {
                detail = resp.ReasonPhrase ?? "Bilinmeyen hata";
            }

            throw new InvalidOperationException(
                $"[{(int)resp.StatusCode}] {detail}");
        }
    }

    public async Task StopAsync(string edgeApiUrl, Guid structureId, CancellationToken ct = default)
    {
        using var http = CreateEdgeClient(edgeApiUrl);
        var resp = await http.PostAsync($"api/edge/lifecycle/stop/{structureId}", null, ct);

        if (!resp.IsSuccessStatusCode)
        {
            string detail;
            try
            {
                var body = await resp.Content.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                detail = root.TryGetProperty("error", out var e) ? e.GetString() ?? body : body;
            }
            catch { detail = resp.ReasonPhrase ?? "Bilinmeyen hata"; }

            throw new InvalidOperationException($"[{(int)resp.StatusCode}] {detail}");
        }
    }

    public async Task SetMonitoringAsync(string edgeApiUrl, Guid structureId, bool enabled, CancellationToken ct = default)
    {
        using var http = CreateEdgeClient(edgeApiUrl);
        using var response = await http.PutAsJsonAsync($"api/edge/lifecycle/monitoring/{structureId}", enabled, ct);
        response.EnsureSuccessStatusCode();
    }

    public async Task SetForwardingAsync(string edgeApiUrl, Guid structureId, bool enabled, CancellationToken ct = default)
    {
        using var http = CreateEdgeClient(edgeApiUrl);
        var action = enabled ? "start" : "stop";
        var resp = await http.PostAsync($"api/edge/lifecycle/forwarding/{action}/{structureId}", null, ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"[{(int)resp.StatusCode}] {await resp.Content.ReadAsStringAsync(ct)}");
    }

    public async Task UpdateConfigAsync(string edgeApiUrl, EdgeConfigUpdateRequest request, CancellationToken ct = default)
    {
        using var http = CreateEdgeClient(edgeApiUrl);
        var response = await http.PutAsJsonAsync("api/edge/config", request, ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"[{(int)response.StatusCode}] {await response.Content.ReadAsStringAsync(ct)}");
    }

    private HttpClient CreateEdgeClient(string edgeApiUrl)
    {
        if (!Uri.TryCreate(edgeApiUrl.TrimEnd('/') + "/", UriKind.Absolute, out var baseAddress)
            || (baseAddress.Scheme != Uri.UriSchemeHttp && baseAddress.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException("Yapının Edge URL değeri geçerli bir http/https adresi değil.");

        var http = _factory.CreateClient("field-lifecycle");
        http.BaseAddress = baseAddress;
        return http;
    }
}
