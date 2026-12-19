using System.Net.Http.Json;

namespace KtuDeYasPortal.Panel.Application.Services;

/// <summary>
/// Resolves the newest published, versioned DE-YAS images immediately before a
/// field deployment package is generated.  The package stays reproducible:
/// the resolved tags are written into its .env file rather than relying on a
/// mutable Docker tag at the field site.
/// </summary>
public sealed class DockerHubDeploymentImageResolver(IHttpClientFactory clients)
{
    private const string Namespace = "mansur61";

    private static readonly IReadOnlyDictionary<string, string> ImageRepositories =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["SENSOR_INGESTION_IMAGE"] = "sensor-ingestion-service",
            ["NODERED_IMAGE"] = "ktu-nodered",
            ["EDGE_LAYER_IMAGE"] = "ktu-edge-layer",
            ["ALERT_EVALUATOR_IMAGE"] = "ktu-alert-evaluator-worker",
            ["TIMESERIES_IMAGE"] = "ktu-timeseries-service",
            ["FIELD_HEALTH_IMAGE"] = "ktu-field-health",
            ["SAHA_BRIDGE_IMAGE"] = "ktu-saha-bridge",
            ["SAHA_MEDIA_BRIDGE_IMAGE"] = "ktu-saha-media-bridge",
            ["PORTAL_IMAGE"] = "ktu-deyas-portal"
        };

    public async Task<IReadOnlyDictionary<string, string>> ResolveLatestAsync(bool includeSharedServices = true, CancellationToken cancellationToken = default)
    {
        var repositories = ImageRepositories.Where(image => includeSharedServices || image.Key is not ("SENSOR_INGESTION_IMAGE" or "TIMESERIES_IMAGE" or "ALERT_EVALUATOR_IMAGE"));
        var resolutions = await Task.WhenAll(repositories.Select(async image =>
            (EnvironmentKey: image.Key, Image: await ResolveImageAsync(image.Value, cancellationToken))));

        return resolutions.ToDictionary(
            resolution => resolution.EnvironmentKey,
            resolution => resolution.Image,
            StringComparer.Ordinal);
    }

    private async Task<string> ResolveImageAsync(string repository, CancellationToken cancellationToken)
    {
        var client = clients.CreateClient("docker-hub");
        const string prefix = "deyas-";
        for (var page = 1; ; page++)
        {
            using var response = await client.GetAsync(
                $"v2/repositories/{Namespace}/{repository}/tags?name={prefix}&page_size=100&ordering=last_updated&page={page}",
                cancellationToken);
            response.EnsureSuccessStatusCode();

            var payload = await response.Content.ReadFromJsonAsync<DockerHubTagsResponse>(cancellationToken);
            var tag = payload?.Results?.FirstOrDefault(candidate =>
                candidate.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                candidate.Name.Length > prefix.Length && char.IsAsciiDigit(candidate.Name[prefix.Length]));
            if (tag is not null)
                return $"{Namespace}/{repository}:{tag.Name}";

            if (string.IsNullOrEmpty(payload?.Next))
                throw new InvalidOperationException($"Docker Hub'da {Namespace}/{repository} için yayınlanmış sürümlü {prefix}* etiketi bulunamadı.");
        }
    }

    private sealed record DockerHubTagsResponse(string? Next, IReadOnlyList<DockerHubTag>? Results);
    private sealed record DockerHubTag(string Name);
}
