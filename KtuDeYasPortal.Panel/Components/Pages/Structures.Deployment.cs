using System.Text.Json;
using System.Text.RegularExpressions;

namespace KtuDeYasPortal.Panel.Components.Pages;

public partial class Structures
{
    private string CentralHost => Uri.TryCreate(GetEnv("CENTRAL_TIMESERIES_API_BASE_URL"), UriKind.Absolute, out var url)
        ? url.Host : "";

    private void SetCentralHost(string? input)
    {
        var host = input?.Trim() ?? "";
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown)
        {
            _saveError = "Merkez için port veya protokol eklemeden IP ya da DNS adı girin.";
            return;
        }
        _saveError = null;
        var old = CentralHost;
        foreach (var key in _siteEnvironment.Keys.Where(k => k.StartsWith("CENTRAL_") && k.EndsWith("_BASE_URL")).ToArray())
        {
            if (Uri.TryCreate(GetEnv(key), UriKind.Absolute, out var url) && url.Host.Equals(old, StringComparison.OrdinalIgnoreCase))
                SetEnv(key, new UriBuilder(url) { Host = host }.Uri.AbsoluteUri.TrimEnd('/'));
        }
        if (GetEnv("CENTRAL_MQTT_HOST").Equals(old, StringComparison.OrdinalIgnoreCase))
            SetEnv("CENTRAL_MQTT_HOST", host);
    }

    private string DefaultProjectName => $"{ToStructureSlug(_setupName)}-{_createdStructureId.ToString("N")[..6]}";
    private string ProjectName => string.IsNullOrWhiteSpace(_samePcProjectName) ? DefaultProjectName : _samePcProjectName.Trim();

    private static int SavedPort(string value, string? url, int fallback)
    {
        if (int.TryParse(value, out var port)) return port;
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && !uri.IsDefaultPort ? uri.Port : fallback;
    }

    private void RestoreDeployment()
    {
        _samePcDeployment = string.Equals(GetEnv("DEYAS_SETUP_SHARED_INFRA_READY"), "true", StringComparison.OrdinalIgnoreCase);
        _samePcProjectName = GetEnv("DEYAS_SETUP_PROJECT_NAME");
        _samePcEdgePort = SavedPort(GetEnv("EDGE_API_HOST_PORT"), _newEdgeApiUrl, 5080);
        _samePcNodeRedPort = SavedPort(GetEnv("NODERED_HOST_PORT"), _newNodeRedUrl, 1880);
        _samePcPortalPort = SavedPort(GetEnv("PORTAL_HOST_PORT"), null, 5050);
    }

    private IEnumerable<(string Name, string Project, int[] Ports)> OtherDeployments()
    {
        if (!Uri.TryCreate(_newEdgeApiUrl, UriKind.Absolute, out var host)) yield break;
        foreach (var site in _structures ?? [])
        {
            if (site.Id == _createdStructureId || !Uri.TryCreate(site.EdgeApiUrl, UriKind.Absolute, out var edge)
                || !edge.Host.Equals(host.Host, StringComparison.OrdinalIgnoreCase)) continue;
            Dictionary<string, JsonElement>? saved;
            try { saved = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(site.SiteEnvironmentJson ?? "{}"); }
            catch (JsonException) { saved = null; }
            string Read(string key) => saved?.GetValueOrDefault(key).ToString() ?? "";
            yield return (site.Name, Read("DEYAS_SETUP_PROJECT_NAME"), [
                SavedPort(Read("EDGE_API_HOST_PORT"), site.EdgeApiUrl, 5080),
                SavedPort(Read("NODERED_HOST_PORT"), site.NodeRedUrl, 1880),
                SavedPort(Read("PORTAL_HOST_PORT"), null, 5050)]);
        }
    }

    private void SuggestAdditionalPorts()
    {
        if (!_samePcDeployment) return;
        var used = OtherDeployments().SelectMany(site => site.Ports).ToHashSet();
        used.UnionWith([5080, 1880, 5050, _samePcEdgePort, _samePcNodeRedPort, _samePcPortalPort]);
        int Next(int port)
        {
            while (port < 65535 && !used.Add(port)) port++;
            return port;
        }
        if (_samePcEdgePort == 5080) _samePcEdgePort = Next(5081);
        if (_samePcNodeRedPort == 1880) _samePcNodeRedPort = Next(1881);
        if (_samePcPortalPort == 5050) _samePcPortalPort = Next(5051);
    }

    private bool ValidateDeployment()
    {
        var ports = new[] { _samePcEdgePort, _samePcNodeRedPort, _samePcPortalPort };
        if (!Regex.IsMatch(ProjectName, @"\A[a-z0-9][a-z0-9_-]*\z") || ProjectName == "deyas-shared")
            _saveError = "Yapıya özel bir proje adı seçin. Küçük harf, sayı, tire ve alt çizgi kullanabilirsiniz.";
        else if (ports.Any(p => p is < 1024 or > 65535) || ports.Distinct().Count() != ports.Length)
            _saveError = "Edge, Node-RED ve portal portları 1024–65535 arasında ve birbirinden farklı olmalı.";
        else if (ports.Intersect([_samePcMqttPort, _samePcEmqxDashboardPort, _samePcTimescaleDbPort, _samePcTimeseriesPort]).Any())
            _saveError = "Seçilen portlardan biri ortak servisler için ayrılmış.";
        else
        {
            foreach (var site in OtherDeployments())
            {
                var collision = ports.Intersect(site.Ports).FirstOrDefault();
                if (site.Project == ProjectName) _saveError = $"{site.Name} aynı bilgisayarda bu proje adını kullanıyor.";
                else if (collision != 0) _saveError = $"{site.Name} aynı bilgisayarda {collision} portunu kullanıyor.";
                else continue;
                return false;
            }
            return true;
        }
        return false;
    }

    private string BuildStructureCompose(string template)
    {
        const string marker = "      # PANEL_RTSP_SOURCES";
        var sources = _cameraSettings.Cameras.Where(camera => camera.SourceType == "rtsp")
            .Select(camera => camera.SourceEnvironment).Distinct()
            .Where(key => key is not ("CAMERA_NORTH_RTSP_URL" or "CAMERA_ENTRY_RTSP_URL"))
            .Select(key => $"      {key}: " + "${" + key + ":-}");
        return $"name: '{ProjectName}'\n\n" + template.Replace(marker, string.Join("\n", sources));
    }

    private string BuildSiteEnvironmentEnv(string sensorIdMap, IReadOnlyDictionary<string, string>? deploymentImages = null)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["STRUCTURE_ID"] = _createdStructureId.ToString(),
            ["STRUCTURE_TYPE"] = _setupStructureType.ToLowerInvariant(),
            ["STRUCTURE_SLUG"] = ToStructureSlug(_setupName),
            ["STRUCTURE_NAME"] = _setupName.Trim(),
            ["DEYAS_BRIDGE_MQTT_CLIENT_ID"] = string.IsNullOrWhiteSpace(GetEnv("DEYAS_BRIDGE_MQTT_CLIENT_ID"))
                ? $"deyas-{_createdStructureId:N}" : GetEnv("DEYAS_BRIDGE_MQTT_CLIENT_ID"),
            ["DEYAS_BRIDGE_SENSOR_ID_MAP"] = sensorIdMap
        };

        foreach (var field in SiteEnvironmentFields)
            values[field.Key] = field.Key == "DEYAS_BRIDGE_TCP_SOURCES" ? BuildTcpSourcesJson() : GetEnv(field.Key);

        if (_forwardingStates.TryGetValue(_createdStructureId, out var forwarding))
            values["EDGE_FORWARDING_ENABLED"] = forwarding ? "true" : "false";
        foreach (var key in new[] { "Issuer", "Audience" })
        {
            var envKey = "DEYAS_JWT_" + key.ToUpperInvariant();
            var savedValue = GetEnv(envKey);
            var configured = string.IsNullOrWhiteSpace(savedValue) ? Configuration["Jwt:" + key] : savedValue;
            if (!string.IsNullOrWhiteSpace(configured)) values[envKey] = configured;
        }

        if (deploymentImages is not null)
        {
            foreach (var (key, image) in deploymentImages)
                values[key] = image;
        }

        foreach (var (key, basis, port) in new[] {
            ("CENTRAL_VIDEO_API_BASE_URL", "CENTRAL_TIMESERIES_API_BASE_URL", 5010),
            ("CENTRAL_ALERT_CONFIG_API_BASE_URL", "CENTRAL_AUTH_API_BASE_URL", 5020),
            ("CENTRAL_PANEL_BASE_URL", "CENTRAL_AUTH_API_BASE_URL", 5056),
            ("CENTRAL_GRAFANA_BASE_URL", "CENTRAL_TIMESERIES_API_BASE_URL", 3000) })
        {
            if (string.IsNullOrWhiteSpace(values.GetValueOrDefault(key)))
                values[key] = new UriBuilder(GetEnv(basis)) { Port = port, Path = "", Query = "", Fragment = "" }.Uri.GetLeftPart(UriPartial.Authority);
        }

        var credentials = MqttConnections().ToDictionary(source => source.Id, source => new
        {
            username = _deploymentSecrets.GetValueOrDefault(source.UsernameEnv, ""),
            password = _deploymentSecrets.GetValueOrDefault(source.PasswordEnv, "")
        });
        values["DEYAS_BRIDGE_MQTT_CREDENTIALS"] = JsonSerializer.Serialize(credentials, SourceJson);
        values["DEYAS_BRIDGE_MQTT_CREDENTIALS"] = "'" + values["DEYAS_BRIDGE_MQTT_CREDENTIALS"] + "'";
        foreach (var camera in _cameraSettings.Cameras.Where(camera => camera.SourceType == "rtsp"))
            values[camera.SourceEnvironment] = "'" + camera.SourceValue.Replace("'", "\\'") + "'";
        foreach (var (key, value) in _deploymentSecrets)
            values[key] = value;
        foreach (var (key, value) in _localDeploymentSecrets)
            values[key] = value;

        if (!_samePcDeployment)
        {
            values["FIELD_HOST_NAME"] = GetEnv("FIELD_HOST_NAME");
            if (string.IsNullOrWhiteSpace(values["FIELD_HOST_NAME"]) && Uri.TryCreate(_newEdgeApiUrl, UriKind.Absolute, out var edge))
                values["FIELD_HOST_NAME"] = edge.Host;
            values["EMQX_MQTT_HOST_PORT"] = _samePcMqttPort.ToString();
            values["EMQX_DASHBOARD_HOST_PORT"] = _samePcEmqxDashboardPort.ToString();
            values["TIMESCALEDB_HOST_PORT"] = _samePcTimescaleDbPort.ToString();
            values["TIMESERIES_HOST_PORT"] = _samePcTimeseriesPort.ToString();
        }
        values["NODERED_HOST_PORT"] = _samePcNodeRedPort.ToString();
        values["EDGE_API_HOST_PORT"] = _samePcEdgePort.ToString();
        values["PORTAL_HOST_PORT"] = _samePcPortalPort.ToString();

        var deploymentRoot = Path.Combine(AppContext.BaseDirectory, "DeploymentTemplates", "saha-deployment");
        var composeFiles = _samePcDeployment
            ? new[] { "docker-compose.structure.yml" }
            : new[] { "docker-compose.structure.yml", "docker-compose.shared-services.yml" };
        var requiredKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var composeFile in composeFiles)
        {
            var composePath = Path.Combine(deploymentRoot, composeFile);
            foreach (System.Text.RegularExpressions.Match match in
                     System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(composePath), @"\$\{([A-Z][A-Z0-9_]*)"))
                requiredKeys.Add(match.Groups[1].Value);
        }
        // Yalnız tanımlı RTSP kaynaklarını medya servisine aktar.
        foreach (var camera in _cameraSettings.Cameras.Where(camera => camera.SourceType == "rtsp"))
        {
            if (requiredKeys.Contains(camera.SourceEnvironment) &&
                camera.SourceEnvironment is not ("CAMERA_NORTH_RTSP_URL" or "CAMERA_ENTRY_RTSP_URL"))
                throw new InvalidDataException("Kamera adresi için başka bir ortam değişkeni adı seçin.");
        }
        requiredKeys.UnionWith(_cameraSettings.Cameras.Where(camera => camera.SourceType == "rtsp")
            .Select(camera => camera.SourceEnvironment));

        foreach (var key in requiredKeys)
            if (_siteEnvironment.TryGetValue(key, out var saved) && saved is not null)
                values.TryAdd(key, saved);

        var templatePath = Path.Combine(deploymentRoot, ".env.template");
        var host = CentralHost;

        var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in File.ReadLines(templatePath))
        {
            var separator = line.IndexOf('=');
            if (separator <= 0) continue;
            var key = line[..separator].Trim();
            if (requiredKeys.Contains(key)) entries[key] = line[(separator + 1)..];
        }
        foreach (var (key, value) in values)
            if (requiredKeys.Contains(key)) entries[key] = value ?? "";

        foreach (var key in new[] { "NODE_RED_BASEURL", "CAMERA_NORTH_RTSP_URL", "CAMERA_ENTRY_RTSP_URL" })
            if (string.IsNullOrWhiteSpace(entries.GetValueOrDefault(key))) entries.Remove(key);
        var mode = entries.GetValueOrDefault("DEYAS_BRIDGE_SOURCE_MODE", "both");
        var udp = mode is "udp" or "both" or "all";
        var mqtt = mode is "mqtt" or "both" or "all";
        if (mode is not ("tcp" or "all")) entries.Remove("DEYAS_BRIDGE_TCP_SOURCES");
        if (!udp || string.IsNullOrWhiteSpace(entries.GetValueOrDefault("DEYAS_BRIDGE_SENSOR_HOST")) || entries.GetValueOrDefault("DEYAS_BRIDGE_UDP_SOURCES") is not (null or "" or "[]"))
        {
            entries.Remove("DEYAS_BRIDGE_SENSOR_HOST");
            entries.Remove("DEYAS_BRIDGE_SENSOR_PORT");
        }
        if (!udp)
        {
            entries.Remove("DEYAS_BRIDGE_UDP_SOURCES");
            entries.Remove("DEYAS_BRIDGE_UDP_LOCAL_PORT");
            entries.Remove("DEYAS_BRIDGE_KEEPALIVE_SECONDS");
        }
        if (!mqtt)
        {
            foreach (var key in entries.Keys.Where(k => k.StartsWith("DEYAS_BRIDGE_SOURCE_MQTT_")).ToArray())
                entries.Remove(key);
            entries.Remove("DEYAS_BRIDGE_MQTT_SOURCES");
            entries.Remove("DEYAS_BRIDGE_MQTT_CREDENTIALS");
        }
        else if (entries.GetValueOrDefault("DEYAS_BRIDGE_MQTT_SOURCES") is not (null or "" or "[]"))
        {
            foreach (var suffix in new[] { "HOST", "PORT", "TOPIC", "USERNAME", "PASSWORD", "PAYLOAD_MODE", "SCALAR_METRIC", "SCALAR_METRICS" })
                entries.Remove("DEYAS_BRIDGE_SOURCE_MQTT_" + suffix);
        }

        return FormatEnvironment(entries, host);
    }

    private static int Section(string key) => key switch
    {
        "STRUCTURE_ID" or "STRUCTURE_TYPE" or "STRUCTURE_SLUG" or "STRUCTURE_NAME" or "FIELD_HOST_NAME" => 0,
        _ when key.StartsWith("CENTRAL_") => 1,
        "LOCAL_TIMESERIES_API_BASE_URL" => 2,
        "FIELD_AUTH_API_BASE_URL" or "FIELD_PORTAL_TIMESERIES_API_BASE_URL" => 3,
        _ when key.EndsWith("_HOST_PORT") => 4,
        _ when key.EndsWith("_IMAGE") || key == "NODERED_FLOW_ARTIFACT" => 5,
        _ when key.StartsWith("DEYAS_BRIDGE_") => 7,
        _ when key.StartsWith("DEYAS_JWT_") || key.StartsWith("POSTGRES_") || key.StartsWith("EMQX_DASHBOARD_") || key.EndsWith("_API_KEY") => 8,
        _ => 6
    };

    private static string FormatEnvironment(Dictionary<string, string> entries, string host)
    {
        string[] titles = ["Yapı", "Merkez sunucusu (IP veya DNS adı)", "Saha geçmişi ve yerel kayıt",
            "Saha bağlantıları (boş değer merkezi seçer)", "Saha bilgisayarında yayınlanan portlar",
            "İmajlar", "Saha işleyişi", "Sensör kaynakları", "Erişim bilgileri"];
        var lines = new List<string>();
        var previous = -1;
        foreach (var (key, value) in entries.OrderBy(pair => Section(pair.Key)))
        {
            var section = Section(key);
            if (section != previous)
            {
                if (previous >= 0) lines.Add("");
                lines.Add("# " + titles[section]);
                if (section == 1) lines.Add($"CENTRAL_HOST={host}");
                if (section == 3) lines.Add("# Yerel Auth için http://auth-service:5100 ve ölçüm için http://timeseries-service:5000 kullanın.");
                previous = section;
            }
            if (key.EndsWith("_IMAGE") && !Regex.IsMatch(value, @":[a-zA-Z0-9_][a-zA-Z0-9_.-]*\z"))
                throw new InvalidDataException($"{key} için sürüm etiketi gerekli.");
            var output = value;
            if (key == "CENTRAL_MQTT_HOST" && value.Equals(host, StringComparison.OrdinalIgnoreCase))
                output = "${CENTRAL_HOST}";
            else if (key.StartsWith("CENTRAL_") && key.EndsWith("_BASE_URL") &&
                     Uri.TryCreate(value, UriKind.Absolute, out var url) &&
                     url.Host.Equals(host, StringComparison.OrdinalIgnoreCase) && url.UserInfo.Length == 0)
            {
                // Özel port, yol ve sorgu parametrelerini olduğu gibi bırak.
                var start = value.IndexOf("://", StringComparison.Ordinal) + 3;
                if (start >= 3 && value[start..].StartsWith(host, StringComparison.OrdinalIgnoreCase))
                    output = value[..start] + "${CENTRAL_HOST}" + value[(start + host.Length)..];
            }
            if (key.EndsWith("_SOURCES") || key.EndsWith("_MAP") || key == "STRUCTURE_NAME" && value.IndexOfAny(['$', '#', '\'']) >= 0)
                output = "'" + output.Replace("'", "\\'") + "'";
            lines.Add($"{key}={output}");
        }

        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

}
