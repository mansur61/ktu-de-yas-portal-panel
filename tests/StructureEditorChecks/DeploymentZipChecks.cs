using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using KtuDeYasPortal.Panel.Application.Services;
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
        foreach (var shared in new[] { true, false })
        {
            var page = new Structures();
            type.GetProperty("Configuration", flags)!.SetValue(page, new ConfigurationBuilder().Build());
            type.GetMethod("InitializeSetupWizard", flags)!.Invoke(page, [false]);
            var site = new Structure { Id = Guid.NewGuid(), Name = "Test", Sensors = [] };
            type.GetField("_createdStructureId", flags)!.SetValue(page, site.Id);
            type.GetField("_setupName", flags)!.SetValue(page, site.Name);
            type.GetField("_samePcDeployment", flags)!.SetValue(page, !shared);
            var secrets = (Dictionary<string,string>)type.GetField("_deploymentSecrets", flags)!.GetValue(page)!;
            secrets["DEYAS_JWT_SIGNING_KEY"] = Guid.NewGuid().ToString("N");
            var resolver = new DockerHubDeploymentImageResolver(new HubClients(online));
            var result = await resolver.ResolveLatestAsync(shared);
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
            if (!env.Contains($"STRUCTURE_ID={site.Id}") || result.Images.Any(x => !env.Contains($"{x.Key}={x.Value}")))
                throw new Exception("ZIP missing structure or resolved image");
            if (Read("docker-compose.structure.yml").Contains("Services__ChartSettingsApi") ||
                shared && Read("docker-compose.shared-services.yml").Contains("Database__ApplyMigrations"))
                throw new Exception("Unexpected deployment overrides");
            foreach (var file in new[] { "edge-config.json", "media-config.json" })
                using (JsonDocument.Parse(Read(file))) { }
            if (export != null)
                zip.ExtractToDirectory(Path.Combine(export, shared ? "first" : "additional"));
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
