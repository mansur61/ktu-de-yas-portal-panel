using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using KtuDeYasPortal.Panel.Application.Services;
using KtuDeYasPortal.Panel.Application.Settings;
using KtuDeYasPortal.Panel.Components.Pages;
using KtuDeYasPortal.Panel.Domain.Entities;
using Microsoft.Extensions.Configuration;

internal static class DeploymentZipChecks
{
    public static async Task RunAsync()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        var type = typeof(Structures);
        var export = Environment.GetEnvironmentVariable("CHECK_ZIP_OUTPUT");
        var online = Environment.GetEnvironmentVariable("CHECK_HUB") == "1";
        var resolver = new DockerHubDeploymentImageResolver(new HubClients(online));
        var releases = new Dictionary<bool, DockerHubDeploymentImageResolver.Result>
        {
            [true] = await resolver.ResolveLatestAsync(true),
            [false] = await resolver.ResolveLatestAsync(false)
        };
        foreach (var shared in new[] { true, false })
        foreach (var mode in new[] { "center", "field", "auth-only", "data-only" })
        {
            var page = new Structures();
            type.GetProperty("Configuration", flags)!.SetValue(page, new ConfigurationBuilder().Build());
            type.GetMethod("InitializeSetupWizard", flags)!.Invoke(page, [false]);
            var site = new Structure { Id = Guid.NewGuid(), Name = shared ? "Setam" : "Deyas", Sensors = [] };
            type.GetField("_createdStructureId", flags)!.SetValue(page, site.Id);
            type.GetField("_setupName", flags)!.SetValue(page, site.Name);
            type.GetField("_newEdgeApiUrl", flags)!.SetValue(page, "http://field.test");
            type.GetMethod("SetCentralHost", flags)!.Invoke(page, ["center.example.org"]);
            string Env(string key) => (string)type.GetMethod("GetEnv", flags)!.Invoke(page, [key])!;
            if (Env("CENTRAL_AUTH_API_BASE_URL") != "http://center.example.org:5100" ||
                Env("CENTRAL_MQTT_HOST") != "center.example.org") throw new Exception("Center host not applied");
            var cameraSettings = (CameraDeploymentSettings)type.GetField("_cameraSettings", flags)!.GetValue(page)!;
            cameraSettings.Cameras.Add(new() { Id = "gate", SourceType = "rtsp", SourceValue = "rtsp://camera.test/gate" });
            var secrets = (Dictionary<string,string>)type.GetField("_deploymentSecrets", flags)!.GetValue(page)!;
            secrets["DEYAS_JWT_SIGNING_KEY"] = Guid.NewGuid().ToString("N");
            secrets["GRAFANA_TIMESERIES_API_KEY"] = Guid.NewGuid().ToString("N");
            var auth = mode is "field" or "auth-only" ? "http://auth-service:5100" : "";
            var dataUrl = mode is "field" or "data-only" ? "http://timeseries-service:5000" : "";
            var project = shared ? $"setam-{site.Id.ToString("N")[..6]}" : "deyas-ktu-16de5";
            var sources = JsonSerializer.Serialize(new[] { new { id = "sensor1", host = "sensor.test",
                port = shared ? 1061 : 1883, topic = shared ? "harici/test/#" : "test/temperature",
                payloadMode = shared ? "waveform" : "scalar", scalarMetric = shared ? "acceleration" : "temperature" } });
            var settings = new Dictionary<string,string> {
                ["DEYAS_SETUP_SHARED_INFRA_READY"] = shared ? "false" : "true",
                ["DEYAS_SETUP_PROJECT_NAME"] = shared ? "" : project,
                ["EDGE_API_HOST_PORT"] = shared ? "5080" : "5081",
                ["NODERED_HOST_PORT"] = shared ? "1880" : "1861",
                ["PORTAL_HOST_PORT"] = shared ? "5050" : "5051",
                ["DEYAS_BRIDGE_SOURCE_MODE"] = shared ? "mqtt" : "both",
                ["DEYAS_BRIDGE_MQTT_SOURCES"] = sources,
                ["DEYAS_BRIDGE_UDP_SOURCES"] = shared ? "[]" : JsonSerializer.Serialize(new[] { new { host = "sensor.test", port = 1572 } }),
                ["CENTRAL_AUTH_API_BASE_URL"] = "https://center.example.org:5100",
                ["CENTRAL_TIMESERIES_API_BASE_URL"] = "https://center.example.org:5000",
                ["CENTRAL_MQTT_HOST"] = shared ? "center.example.org" : "mqtt.example.org",
                ["CENTRAL_VIDEO_API_BASE_URL"] = "https://video.example.org:5010",
                ["EDGE_FORWARDING_ENABLED"] = "true"
            };
            if (mode != "center")
            {
                settings["FIELD_AUTH_API_BASE_URL"] = auth;
                settings["FIELD_PORTAL_TIMESERIES_API_BASE_URL"] = dataUrl;
                settings["DEYAS_JWT_AUDIENCE"] = "custom-clients";
            }
            type.GetMethod("RestoreSiteEnvironment", flags)!.Invoke(page, [JsonSerializer.Serialize(settings)]);
            type.GetMethod("RestoreDeployment", flags)!.Invoke(page, null);
            if (!shared)
            {
                var other = new Structure { Id = Guid.NewGuid(), Name = "Setam", EdgeApiUrl = "http://field.test:5080",
                    NodeRedUrl = "http://field.test:1880", SiteEnvironmentJson = "{\"PORTAL_HOST_PORT\":\"5050\"}" };
                type.GetField("_structures", flags)!.SetValue(page, new List<Structure> { other });
                var portalPort = type.GetField("_samePcPortalPort", flags)!;
                portalPort.SetValue(page, 5050);
                if ((bool)type.GetMethod("ValidateDeployment", flags)!.Invoke(page, null)!)
                    throw new Exception("Same-host port collision accepted");
                type.GetMethod("SuggestAdditionalPorts", flags)!.Invoke(page, null);
            }
            if (!(bool)type.GetMethod("ValidateDeployment", flags)!.Invoke(page, null)!)
                throw new Exception("Valid deployment rejected");
            var forwarding = (Dictionary<Guid,bool>)type.GetField("_forwardingStates",flags)!.GetValue(page)!;
            forwarding[site.Id] = false;
            var result = releases[shared];
            if (result.UsedTemplate == online) throw new Exception("Unexpected image source");
            var data = (byte[])type.GetMethod("BuildDeploymentPackage", flags)!.Invoke(page, [site, result.Images])!;
            using var zip = new ZipArchive(new MemoryStream(data));
            string Read(string name)
            {
                using var reader = new StreamReader(zip.GetEntry(name)!.Open());
                return reader.ReadToEnd();
            }
            if ((zip.GetEntry("docker-compose.shared-services.yml") != null) != shared)
                throw new Exception("Unexpected shared deployment");
            var env = Read(".env").Split('\n').Select(x => x.TrimEnd('\r')).ToArray();
            if (!Read("docker-compose.structure.yml").StartsWith($"name: '{project}'") ||
                Read("docker-compose.structure.yml").Contains("env_file:") ||
                !Read("docker-compose.structure.yml").Contains("CAMERA_GATE_SOURCE: ${CAMERA_GATE_SOURCE:-}") ||
                !env.Contains("CAMERA_GATE_SOURCE='rtsp://camera.test/gate'") ||
                env.Contains("FIELD_HOST_NAME=field.test") != shared ||
                !Read("docker-compose.structure.yml").Contains("aliases: [\"edge-${STRUCTURE_ID}\"]") ||
                Read("ONCE_BUNU_OKUYUN.md").Contains("docker compose -p ") ||
                !env.Contains("EDGE_API_HOST_PORT=" + settings["EDGE_API_HOST_PORT"]) ||
                !env.Contains("NODERED_HOST_PORT=" + settings["NODERED_HOST_PORT"]) ||
                !env.Contains("PORTAL_HOST_PORT=" + settings["PORTAL_HOST_PORT"]) ||
                !env.Contains($"DEYAS_BRIDGE_MQTT_SOURCES='{sources}'") ||
                env.Any(x => x.StartsWith("DEYAS_BRIDGE_SOURCE_MQTT_HOST=")) ||
                env.Any(x => x.StartsWith("DEYAS_BRIDGE_UDP_SOURCES=")) == shared ||
                !env.Contains($"DEYAS_BRIDGE_MQTT_CLIENT_ID=deyas-{site.Id:N}") ||
                env.Any(x => x.StartsWith("POSTGRES_PASSWORD=")) != shared ||
                !env.Any(x => x.StartsWith("NODERED_IMAGE=mansur61/ktu-nodered:dsi-")))
                throw new Exception("Unexpected per-structure ZIP layout");
            if (!env.Contains($"STRUCTURE_ID={site.Id}") || result.Images.Any(x => !env.Contains($"{x.Key}={x.Value}")))
                throw new Exception("ZIP missing structure or resolved image");
            if (env.Where(x => x.Contains('=')).GroupBy(x => x.Split('=')[0]).Any(group => group.Count() > 1) ||
                !env.Contains("FIELD_AUTH_API_BASE_URL=" + auth) || !env.Contains("FIELD_PORTAL_TIMESERIES_API_BASE_URL=" + dataUrl) ||
                env.Contains("GRAFANA_TIMESERIES_API_KEY=" + secrets["GRAFANA_TIMESERIES_API_KEY"]) != shared ||
                !env.Contains("CENTRAL_HOST=center.example.org") ||
                !env.Contains("CENTRAL_MQTT_HOST=" + (shared ? "${CENTRAL_HOST}" : "mqtt.example.org")) ||
                !env.Contains("CENTRAL_VIDEO_API_BASE_URL=https://video.example.org:5010") ||
                env.Any(x => x.StartsWith("LOCAL_SAHA_") || x.StartsWith("DEYAS_BRIDGE_STRUCTURE_ID=")) ||
                !env.Contains("CENTRAL_AUTH_API_BASE_URL=https://${CENTRAL_HOST}:5100") ||
                !env.Contains("CENTRAL_TIMESERIES_API_BASE_URL=https://${CENTRAL_HOST}:5000") ||
                !env.Contains("EDGE_FORWARDING_ENABLED=false") ||
                env.Any(x => x.StartsWith("FIELD_API_JWT_AUDIENCE=") || x.StartsWith("FIELD_PORTAL_AUTH_API_BASE_URL=")) ||
                shared && !env.Contains("DEYAS_JWT_AUDIENCE=" + (mode == "center" ? "deyas-clients" : "custom-clients")) ||
                Read("ONCE_BUNU_OKUYUN.md").Contains("HTTP 403") != (mode is "auth-only" or "data-only") ||
                !Read("docker-compose.structure.yml").Contains("${FIELD_AUTH_API_BASE_URL:-${CENTRAL_AUTH_API_BASE_URL:?Auth adresi gerekli}}") ||
                !Read("docker-compose.structure.yml").Contains("FIELD_PORTAL_TIMESERIES_API_BASE_URL:-${CENTRAL_TIMESERIES_API_BASE_URL:?Timeseries adresi gerekli}") ||
                env.Any(x => x.StartsWith("AUTH_IMAGE=")) != shared ||
                shared && !Read("docker-compose.shared-services.yml").Contains("  auth-service:"))
                throw new Exception("Shared Auth service or local portal defaults missing");
            var edge = Read("docker-compose.structure.yml").Split("  edge-layer:")[1].Split("    volumes:")[0];
            if (!edge.Contains("Timeseries__ApiBaseUrl: ${FIELD_PORTAL_TIMESERIES_API_BASE_URL:-${CENTRAL_TIMESERIES_API_BASE_URL:?Timeseries adresi gerekli}}") ||
                edge.Contains("Edge__ApiBaseUrl:") || edge.Contains("EDGE_TIMESERIES_API_BASE_URL:") || edge.Contains("Services__TimeseriesApi:"))
                throw new Exception("Edge Timeseries address must have one source");
            if (Read("docker-compose.structure.yml").Contains("Services__ChartSettingsApi") ||
                shared && Read("docker-compose.shared-services.yml").Contains("Database__ApplyMigrations"))
                throw new Exception("Unexpected deployment overrides");
            foreach (var file in new[] { "edge-config.json", "media-config.json" })
                using (JsonDocument.Parse(Read(file))) { }
            if (export != null)
                zip.ExtractToDirectory(Path.Combine(export, (shared ? "first" : "additional") + (mode == "center" ? "" : "-" + mode)));
        }
    }

    private sealed class HubClients(bool online) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(online ? new HttpClientHandler() : new Offline())
            { BaseAddress = new Uri("https://hub.docker.com/"), Timeout = TimeSpan.FromSeconds(10) };
    }

    private sealed class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => throw new HttpRequestException("Simulated outage");
    }
}
