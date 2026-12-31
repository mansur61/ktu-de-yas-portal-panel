using Microsoft.AspNetCore.Components;
using DeYas.Contracts.Authorization;
using System.Text.Json;
using KtuDeYasPortal.Panel.Application.Settings;
using KtuDeYasPortal.Panel.Domain.Entities;

namespace KtuDeYasPortal.Panel.Components.Pages;

public partial class Structures
{
    private bool _sourceUdp, _sourceMqtt, _sourceTcp, _packageBusy, _packageDownloaded;
    private string? _setupNotice;
    private sealed class FriendlyUdpSource
    {
        public string Name { get; set; } = "";
        public string SensorType { get; set; } = "Generic";
        public string Host { get; set; } = "";
        public int Port { get; set; } = 1572;
    }
    private readonly Dictionary<string, JsonElement> _resumedTcpSettings = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Guid> _removedWizardSensorIds = [];
    private List<FriendlyUdpSource> _friendlyUdpSources = [];

    private void UpdateSourceSelection()
    {
        SetEnv("DEYAS_BRIDGE_SOURCE_MODE", _sourceTcp && (_sourceUdp || _sourceMqtt) ? "all"
            : _sourceTcp ? "tcp" : _sourceUdp && _sourceMqtt ? "both" : _sourceUdp ? "udp" : _sourceMqtt ? "mqtt" : "both");
        if (_sourceUdp && _friendlyUdpSources.Count == 0) AddFriendlySource();
        // Unchecking a source disables its input; the dictionary retains other saved settings.
        if (!_sourceUdp) { SetEnv("DEYAS_BRIDGE_UDP_SOURCES", "[]"); SetEnv("DEYAS_BRIDGE_SENSOR_HOST", ""); }
        else SyncFriendlySources();
        if (!_sourceMqtt) { SetEnv("DEYAS_BRIDGE_SOURCE_MQTT_HOST", ""); SetEnv("DEYAS_BRIDGE_SOURCE_MQTT_TOPIC", ""); }
    }
    private void AddFriendlySource() { _friendlyUdpSources.Add(new()); SyncFriendlySources(); }
    private void RemoveFriendlySource(FriendlyUdpSource source) { if(ReadSensorBindings().Values.Any(b=>b.Kind=="udp"&&b.Host==source.Host&&b.Port==source.Port)){_saveError="Önce bu kaynağa bağlı sensörleri barajdan kaldırın.";return;} _friendlyUdpSources.Remove(source); SyncFriendlySources(); }
    private void SyncFriendlySources() => SetEnv("DEYAS_BRIDGE_UDP_SOURCES", JsonSerializer.Serialize(
        _friendlyUdpSources.Where(s => !string.IsNullOrWhiteSpace(s.Host)).Select(s => new { host = s.Host.Trim(), port = s.Port })));

    private void OpenWizardSensorEditor()
    {
        if (!CanManageCurrentSetup) return;
        _registerSourceSensor=true; _bindingDeviceId=""; _bindingStreamKey=""; _editingMqttConnectionId=null;
        _sensorSourceKind = "";
        _selectedSourceKinds.Clear();
        _pendingSourceKinds.Clear();
        _sourceHost = _sourceTopic = _sourceMetric = "";
        _sourcePayloadMode = "scalar";
        _sourceUsername = _deploymentSecrets["DEYAS_BRIDGE_SOURCE_MQTT_USERNAME"];
        _sourcePassword = _deploymentSecrets["DEYAS_BRIDGE_SOURCE_MQTT_PASSWORD"];
        _editingCameraId = null;
        _isWizardSensorMode = true;
        _pendingPos = null;
        _addSensorTab = "tcp";
        ResetTcpSensorForm();
        _saveError = null;
        _showSensorPopup = true;
    }

    private async Task EditSavedSourcesAsync(Guid id)
    {
        if (!CanManageStructure(id))
        {
            _simulationErrorMessage = "Bu yapıyı düzenlemek için yönetim yetkisi gerekir.";
            return;
        }

        _editingStructure = null;
        await ResumeSetupAsync(id);
    }

    private async Task DownloadSavedPackageAsync(Guid id)
    {
        if (_packageBusy) return;
        _packageBusy = true;
        try
        {
            var access = await SetupAccess.GetAsync(BarajPermissions.Manage, PortalMenuPermissions.Structures);
            if (!access.IsAdmin && !access.StructureIds.Contains(id))
            {
                _simulationErrorMessage = "Saha ZIP’ini indirmek için bu barajın yönetim yetkisi gerekir.";
                return;
            }
            if (!await ResumeSetupAsync(id, showWizard: false)) return;
            _deploymentSecrets["DEYAS_JWT_SIGNING_KEY"] = access.IsAdmin ? Configuration["Jwt:SigningKey"] ?? "" : "";
            if (!ValidatePackageInputs()) { _simulationErrorMessage = _saveError; return; }
            await DownloadDeploymentPackageCoreAsync();
            if (!string.IsNullOrEmpty(_saveError)) _simulationErrorMessage = _saveError;
        }
        catch (Exception ex) { _simulationErrorMessage = $"ZIP indirilemedi: {ex.Message}"; }
        finally { _packageBusy = false; }
    }

    private async Task<bool> ResumeSetupAsync(Guid id, bool showWizard = true)
    {
        try
        {
            var structure = await StructureUC.GetByIdAsync(id);
            if (structure is null) { _simulationErrorMessage = "Baraj kaydı bulunamadı. Listeyi yenileyin."; return false; }
            InitializeSetupWizard(showWizard);
            _createdStructureId = structure.Id;
            _wizardModelUrl = structure.ModelUrl;
            _wizardControlsJson = structure.ModelControlsJson;
            _wizardImageUrl = structure.ImageUrl;
            _isEditingExistingStructure = true;
            _newName = _setupName = structure.Name;
            _newType = structure.StructureType;
            _setupStructureType = structure.StructureType.ToString();
            _newDescription = structure.Description ?? "";
            _newProvince = structure.Province;
            _newDistrict = structure.District ?? "";
            _newDistricts = _districtMap.TryGetValue(_newProvince, out var districts) ? districts.ToList() : [];
            _newAddress = structure.Address ?? "";
            _newLat = structure.Latitude ?? 40.5;
            _newLng = structure.Longitude ?? 40.0;
            _newIsActive = structure.IsActive;
            _newNodeRedUrl = structure.NodeRedUrl ?? "";
            _newEdgeApiUrl = structure.EdgeApiUrl ?? "";
            _newEdgeConfigJson = structure.EdgeConfigJson ?? EdgeConfigTemplate;
            RestoreSiteEnvironment(structure.SiteEnvironmentJson);
            _cameraSettings = CameraDeploymentSettings.FromJson(GetEnv(CameraDeploymentSettings.StorageKey));
            var mode = GetEnv("DEYAS_BRIDGE_SOURCE_MODE");
            _sourceMqtt = (mode is "mqtt" or "both" or "all") &&
                (MqttConnections().Count > 0 || !string.IsNullOrWhiteSpace(GetEnv("DEYAS_BRIDGE_SOURCE_MQTT_HOST")));
            _sourceTcp = mode is "tcp" or "all";
            using (var sources = JsonDocument.Parse(string.IsNullOrWhiteSpace(GetEnv("DEYAS_BRIDGE_UDP_SOURCES")) ? "[]" : GetEnv("DEYAS_BRIDGE_UDP_SOURCES")))
            {
                foreach (var source in sources.RootElement.EnumerateArray())
                    _friendlyUdpSources.Add(new() { Host = source.GetProperty("host").GetString() ?? "", Port = source.TryGetProperty("port", out var port) ? port.GetInt32() : 1572 });
            }
            _sourceUdp = _friendlyUdpSources.Count > 0 && mode is "udp" or "both" or "all";
            if (!_sourceUdp && !string.IsNullOrWhiteSpace(GetEnv("DEYAS_BRIDGE_SENSOR_HOST")))
            {
                _friendlyUdpSources.Add(new() { Host = GetEnv("DEYAS_BRIDGE_SENSOR_HOST"), Port = int.TryParse(GetEnv("DEYAS_BRIDGE_SENSOR_PORT"), out var port) ? port : 1572 });
                _sourceUdp = true;
            }
            var tcpJson = GetEnv("DEYAS_BRIDGE_TCP_SOURCES");
            if (!string.IsNullOrWhiteSpace(tcpJson)) {
                using var tcp = JsonDocument.Parse(tcpJson);
                foreach (var source in tcp.RootElement.EnumerateArray())
                    if (source.TryGetProperty("deviceId", out var device) && device.GetString() is string deviceId)
                        _resumedTcpSettings[deviceId] = source.Clone();
            }
            _newStructureSensors = structure.Sensors.Where(s => s.IsActive).Select(s => new Sensor
            {
                Id = s.SensorId, Name = s.Name, DisplayName = s.DisplayName, DeviceId = s.DeviceId, ProtocolType = s.ProtocolType,
                IpAddress = s.IpAddress, Port = s.Port, TimeoutMs = s.TimeoutMs, Unit = s.Unit,
                Metrics = s.Metrics, Topic = s.Topic, Description = s.Description,
                SensorType = Enum.TryParse<DeYas.Contracts.Sensors.SensorType>(s.SensorType, out var type) ? type : DeYas.Contracts.Sensors.SensorType.Generic,
                PositionX = s.PositionX, PositionY = s.PositionY, PositionZ = s.PositionZ,
                RotationX = s.RotationX, RotationY = s.RotationY, RotationZ = s.RotationZ,
                ImagePositionX = s.ImagePositionX, ImagePositionY = s.ImagePositionY
            }).ToList();
            _sourceTcp |= HasTcpSensor;
            RestoreDeployment();
            var sourceLabels = GetEnv("DEYAS_SETUP_UDP_LABELS");
            if (!string.IsNullOrWhiteSpace(sourceLabels)) {
                var labels = JsonSerializer.Deserialize<List<FriendlyUdpSource>>(sourceLabels) ?? [];
                foreach (var source in _friendlyUdpSources) {
                    var label = labels.FirstOrDefault(x => x.Host == source.Host && x.Port == source.Port);
                    if (label is not null) { source.Name = label.Name; source.SensorType = label.SensorType; }
                }
            }
            await RefreshDiscoveredSensorsAsync();
            _wizardStep = 4;
            _setupNotice = "Kayıtlı kurulum açıldı. Baraj kimliği ve sensör ilişkileri korunur. Şifreleri gerektiğinde paket adımında yeniden girin.";
            return true;
        }
        catch (Exception ex) { _saveError = $"Kurulum açılamadı. Kayıtlarınız korunuyor. {ex.Message}"; _simulationErrorMessage = _saveError; return false; }
    }


    private object BuildTcpSource(Sensor sensor)
    {
        if (_resumedTcpSettings.TryGetValue(sensor.DeviceId, out var source)) {
            var values = source.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone());
            values["host"] = sensor.IpAddress;
            values["port"] = sensor.Port;
            values["deviceId"] = sensor.DeviceId;
            return values;
        }
        return new { host = sensor.IpAddress, port = sensor.Port, deviceId = sensor.DeviceId,
            profile = string.IsNullOrWhiteSpace(sensor.ProtocolType) ? "GenericTcp" : sensor.ProtocolType,
            timeoutMs = sensor.TimeoutMs ?? 5000, pollingIntervalMs = sensor.PollingIntervalMs, encoding = _tcpEncoding };
    }

    private async Task SaveBasicInfoAndContinueAsync()
    {
        if (!CanManageCurrentSetup) return;
        if (_isSaving) return;
        if (string.IsNullOrWhiteSpace(_newName) || string.IsNullOrWhiteSpace(_newProvince) || !_newType.HasValue) { _saveError = "Baraj adını, ili ve ilçeyi doldurun."; return; }
        if (string.IsNullOrWhiteSpace(_newDistrict)) { _saveError = "İlçe seçimi zorunludur."; return; }

        // Daha önce kaydedilmiş yapıyı güncelle — yeni yapı oluşturma
        if (_createdStructureId == Guid.Empty) { await SaveStructureAndOpenSetupAsync(); return; }

        _isSaving = true; _saveError = null;
        try {
            var structure = await StructureUC.GetByIdAsync(_createdStructureId);
            if (structure is null) { _saveError = "Baraj kaydı bulunamadı. Listeden yeniden açın."; return; }
            structure.Name           = _setupName = _newName.Trim();
            structure.Description    = _newDescription.Trim();
            structure.Province       = _newProvince;
            structure.District       = _newDistrict;
            structure.Address        = _newAddress;
            structure.Latitude       = _newLat;
            structure.Longitude      = _newLng;
            structure.StructureType  = _newType.Value;
            _setupStructureType      = _newType.Value.ToString();
            structure.IsActive       = _newIsActive;
            structure.NodeRedUrl     = _newNodeRedUrl;
            await StructureUC.UpdateMetadataAsync(structure.Id, structure);
            OpenSetupStep();
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Conflict) {
            _saveError = $"Güncelleme kaydedilemedi: {ex.Message}";
        }
        catch (Exception ex) { _saveError = $"Baraj bilgileri kaydedilemedi. {ex.Message}"; }
        finally { _isSaving = false; }
    }

    private int _packageSection = 1;
    private bool ValidatePackageInputs()
    {
        if (!ValidateDeployment()) { _packageSection = 1; return false; }
        foreach (var key in new[] { "FIELD_AUTH_API_BASE_URL", "FIELD_PORTAL_TIMESERIES_API_BASE_URL" })
        {
            var value = GetEnv(key);
            if (string.IsNullOrWhiteSpace(value)) continue;
            if (!Uri.TryCreate(value, UriKind.Absolute, out var endpoint) || endpoint.Scheme is not ("http" or "https") ||
                endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0 || value.Any(char.IsControl))
            {
                _packageSection = 2; _saveError = "Portal için geçerli bir HTTP veya HTTPS adresi girin ya da merkez için boş bırakın."; return false;
            }
        }
        foreach (var key in new[] { "CENTRAL_AUTH_API_BASE_URL", "CENTRAL_TIMESERIES_API_BASE_URL" })
            if (!Uri.TryCreate(GetEnv(key), UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https")) {
                _packageSection = 2; _saveError = "Merkez hizmet adresini http:// veya https:// ile başlayacak şekilde yazın."; return false;
            }
        if (!TryBuildDeploymentPublicUrl(_newEdgeApiUrl, _samePcEdgePort, out _)) {
            _packageSection = 2;
            _saveError = "Saha kontrol adresini http:// veya https:// ile yazın (örnek: http://100.116.167.67). ZIP'teki edgeApiUrl bu adresten oluşturulur.";
            return false;
        }
        if (!string.IsNullOrWhiteSpace(_newNodeRedUrl)
            && !TryBuildDeploymentPublicUrl(_newNodeRedUrl, _samePcNodeRedPort, out _)) {
            _packageSection = 2;
            _saveError = "Node-RED adresini http:// veya https:// ile yazın; boş bırakırsanız saha kontrol adresinin hostu kullanılır.";
            return false;
        }
        var signingKey = _deploymentSecrets["DEYAS_JWT_SIGNING_KEY"];
        if (!string.IsNullOrWhiteSpace(signingKey) && signingKey.Length < 32) {
            _packageSection = 3; _saveError = "Merkez erişim anahtarı en az 32 karakter olmalı. Bilmiyorsanız boş bırakın; kurulum sorumlusu sahada tamamlasın."; return false;
        }
        return true;
    }
    private string _sensorSourceKind = "", _sourceHost = "", _sourceTopic = "", _sourceMetric = "";
    private int _sourcePort = 1572;
    private string _sourceUsername = "", _sourcePassword = "", _sourcePayloadMode = "scalar";
    private void SourceMeasurementChanged()
    {
        if (_sensorSourceKind != "mqtt") return;
        _sourcePayloadMode = _tcpSensorType is "Vibration" or "Accelerometer" ? "waveform" : "scalar";
        if (Enum.TryParse<DeYas.Contracts.Sensors.SensorType>(_tcpSensorType, out var type))
            _sourceMetric = DeYas.Contracts.Sensors.SensorMetricsConfiguration.GetMetrics(type).Split(',')[0];
    }
    private string? _editingCameraId;
    private CameraDeploymentSettings _setupCameraDraft = new();
    private bool HasSetupSources => SourceCount > 0 || _newStructureSensors.Count > 0;
    private int SourceCount => _newStructureSensors.Count(IsTcpSensor) + _friendlyUdpSources.Count + MqttConnections().Count + _cameraSettings.Cameras.Count;
    private bool CanSaveConfiguredSource => _sensorSourceKind == "camera" ? _setupCameraDraft.Cameras.Count == 1
        : !string.IsNullOrWhiteSpace(_tcpSensorName) && !string.IsNullOrWhiteSpace(_tcpSensorType)
            && !string.IsNullOrWhiteSpace(_sourceHost) && _sourcePort is > 0 and <= 65535
            && (_sensorSourceKind != "mqtt" || !string.IsNullOrWhiteSpace(_sourceTopic))
            && (!_registerSourceSensor || !HasManualSensorBinding || ValidSensorBinding);
    private static bool IsGeneratedSourceField(string key) => key is "SAHA_ENABLED_PIPELINES" or "DEYAS_BRIDGE_SOURCE_MODE" or "DEYAS_BRIDGE_UDP_SOURCES" or "DEYAS_BRIDGE_TCP_SOURCES" or "DEYAS_BRIDGE_SOURCE_MQTT_HOST" or "DEYAS_BRIDGE_SOURCE_MQTT_PORT" or "DEYAS_BRIDGE_SOURCE_MQTT_TOPIC";
    private static readonly (string Kind, string Label)[] SourceChoices = [
        ("udp", "UDP — Bilgisayarın portundan ölçüm al"),
        ("mqtt", "MQTT — Yayın sunucusundan ölçüm al"),
        ("camera", "Kamera — USB veya ağ kamerası ekle"),
        ("tcp", "TCP / Modbus — Cihaza bağlanarak ölçüm oku")];
    private readonly HashSet<string> _selectedSourceKinds = [];
    private readonly Queue<string> _pendingSourceKinds = new();
    private void ToggleSourceKind(string kind, ChangeEventArgs args)
    { if(args.Value is true) _selectedSourceKinds.Add(kind); else _selectedSourceKinds.Remove(kind); }
    private void StartSourceBatch()
    {
        _pendingSourceKinds.Clear();
        foreach(var choice in SourceChoices.Where(c=>_selectedSourceKinds.Contains(c.Kind))) _pendingSourceKinds.Enqueue(choice.Kind);
        AdvanceSourceBatch();
    }
    private void AdvanceSourceBatch()
    {
        if(_pendingSourceKinds.Count==0) { CloseSensorPopup(); return; }
        ResetTcpSensorForm();
        _bindingDeviceId=""; _bindingStreamKey="";
        _sourceHost=_sourceTopic=_sourceMetric="";
        _editingCameraId=null; _editingMqttConnectionId=null;
        _sensorSourceKind=_pendingSourceKinds.Dequeue();
        SourceKindChanged();
    }
    private string SourceSaveLabel => _pendingSourceKinds.Count>0 ? "Kaydet ve sonraki bağlantıya geç" : ShouldRegisterSourceSensor ? "Sensörü kaydet" : "Bağlantıyı kaydet";
    private string SourceDefault(string envKey,string configKey) =>
        !string.IsNullOrWhiteSpace(GetEnv(envKey)) ? GetEnv(envKey) : Configuration["FieldSourceDefaults:"+configKey] ?? "";
    private void SourceKindChanged()
    {
        _saveError = null;
        _sourcePort = _sensorSourceKind == "mqtt" ? 1883 : 1572;
        if (_sensorSourceKind == "mqtt") LoadMqttForm();
        if (_sensorSourceKind == "udp") {
            _sourceHost=SourceDefault("DEYAS_BRIDGE_SENSOR_HOST","UdpHost");
            _sourcePort=int.TryParse(SourceDefault("DEYAS_BRIDGE_SENSOR_PORT","UdpPort"),out var port)?port:1572;
            // Reuse this site's source computer before proposing installation defaults.
            var saved=_friendlyUdpSources.FirstOrDefault();
            if(saved is not null) { _sourceHost=saved.Host; _sourcePort=saved.Port; }
            _tcpSensorName="UDP ölçüm kaynağı";
            _tcpSensorType="Accelerometer";
        }
        if (_sensorSourceKind == "camera") {
            var index = 1;
            while (_cameraSettings.Cameras.Any(c => c.Id == $"kamera-{index}")) index++;
            _setupCameraDraft = new() { Cameras = [new() { Id = $"kamera-{index}", Mode = "remote", SourceType = "", CaptureMode = "manual", ClipSeconds = 10 }] };
        }
    }
    private void LoadMqttForm()
    {
        _tcpSensorName = GetEnv("DEYAS_SETUP_MQTT_NAME");
        if (string.IsNullOrWhiteSpace(_tcpSensorName)) _tcpSensorName = "Mevcut ölçüm sunucusu";
        _tcpSensorType = string.IsNullOrWhiteSpace(GetEnv("DEYAS_SETUP_MQTT_TYPE")) ? "Generic" : GetEnv("DEYAS_SETUP_MQTT_TYPE");
        _sourceHost = SourceDefault("DEYAS_BRIDGE_SOURCE_MQTT_HOST", "MqttHost");
        _sourcePort = int.TryParse(SourceDefault("DEYAS_BRIDGE_SOURCE_MQTT_PORT", "MqttPort"), out var port) ? port : 1883;
        _sourceTopic = SourceDefault("DEYAS_BRIDGE_SOURCE_MQTT_TOPIC", "MqttTopic");
        _sourceMetric = GetEnv("DEYAS_BRIDGE_SOURCE_MQTT_SCALAR_METRIC");
        _sourcePayloadMode = GetEnv("DEYAS_BRIDGE_SOURCE_MQTT_PAYLOAD_MODE") == "waveform" ? "waveform" : "scalar";
    }
    private void EditMqttSource() { OpenConnectionEditor(); _sensorSourceKind = "mqtt"; LoadMqttForm(); }
    private void RemoveMqttSource() { _sourceMqtt = false; UpdateSourceSelection(); }
    private void EditSetupCamera(CameraDeploymentEntry camera)
    {
        OpenConnectionEditor(); _sensorSourceKind = "camera"; _editingCameraId = camera.Id;
        _setupCameraDraft = CameraDeploymentSettings.FromJson(new CameraDeploymentSettings { Cameras = [camera] }.ToJson(structureId: _createdStructureId));
        _setupCameraDraft.Cameras[0].SourceValue = camera.SourceValue;
    }
    private void RemoveSetupCamera(CameraDeploymentEntry camera) => _cameraSettings.Cameras.Remove(camera);
    private async Task SaveConfiguredSourceAsync()
    {
        if (!CanSaveConfiguredSource || _setupSaving) return;
        var oldSecrets = new Dictionary<string, string>(_deploymentSecrets);
        var oldEnvironment = new Dictionary<string, string?>(_siteEnvironment);
        var oldUdp = _friendlyUdpSources.ToList();
        var oldCameras = _cameraSettings.Cameras.ToList();
        var oldMqtt = _sourceMqtt; var oldUdpEnabled = _sourceUdp;
        try {
            if (_sensorSourceKind == "camera") {
                _setupCameraDraft.ToJson(structureId: _createdStructureId);
                var combined = new CameraDeploymentSettings { Cameras = _cameraSettings.Cameras.Where(c => c.Id != _editingCameraId).Concat(_setupCameraDraft.Cameras).ToList() };
                combined.ToJson(structureId: _createdStructureId);
                _cameraSettings.Cameras = combined.Cameras;
                if (!IsPipelineSelected("kamera")) TogglePipeline("kamera");
            } else {
                if (_sensorSourceKind == "udp") {
                    if (!_friendlyUdpSources.Any(s => s.Host == _sourceHost.Trim() && s.Port == _sourcePort)) _friendlyUdpSources.Add(new() { Name = _tcpSensorName.Trim(), SensorType = _tcpSensorType, Host = _sourceHost.Trim(), Port = _sourcePort });
                    _sourceUdp = true;
                    SetEnv("DEYAS_SETUP_UDP_LABELS", JsonSerializer.Serialize(_friendlyUdpSources));
                } else {
                    AddMqttConnection();
                    _sourceMqtt = true;
                    _deploymentSecrets["DEYAS_BRIDGE_SOURCE_MQTT_USERNAME"] = _sourceUsername;
                    _deploymentSecrets["DEYAS_BRIDGE_SOURCE_MQTT_PASSWORD"] = _sourcePassword;
                    SetEnv("DEYAS_SETUP_MQTT_NAME", _tcpSensorName.Trim()); SetEnv("DEYAS_SETUP_MQTT_TYPE", _tcpSensorType);
                    SetEnv("DEYAS_BRIDGE_SOURCE_MQTT_HOST", _sourceHost.Trim()); SetEnv("DEYAS_BRIDGE_SOURCE_MQTT_PORT", _sourcePort.ToString());
                    SetEnv("DEYAS_BRIDGE_SOURCE_MQTT_PAYLOAD_MODE", _sourcePayloadMode);
                    SetEnv("DEYAS_BRIDGE_SOURCE_MQTT_TOPIC", _sourceTopic.Trim()); SetEnv("DEYAS_BRIDGE_SOURCE_MQTT_SCALAR_METRIC", _sourceMetric.Trim());
                }
                var pipeline = _tcpSensorType == "Lidar" ? "lidar" : "ivmeolcer";
                if (!IsPipelineSelected(pipeline)) TogglePipeline(pipeline);
                UpdateSourceSelection();
            }
            if(ShouldRegisterSourceSensor) await RegisterSourceSensorAsync();
            await SaveFieldSetupAsync();
            if (!string.IsNullOrEmpty(_saveError)) throw new InvalidOperationException(_saveError);
            _setupNotice = ShouldRegisterSourceSensor ? "Sensör kaydı hazır. Veri gelişi izleme ekranında kontrol edilir; konumu şimdi veya daha sonra seçebilirsiniz." : "Veri bağlantısı kaydedildi. Bu bağlantı tek bir sensör değildir; sahadan gelen cihazlar/kanallar ayrı ayrı bulunup listelenecek. Daha sonra her sensörü görselde yerleştirebilirsiniz.";
            _pendingPos=null;
            AdvanceSourceBatch();
        } catch (Exception ex) {
            foreach (var secret in oldSecrets) _deploymentSecrets[secret.Key] = secret.Value;
            _siteEnvironment.Clear(); foreach (var value in oldEnvironment) _siteEnvironment[value.Key] = value.Value;
            _friendlyUdpSources = oldUdp; _cameraSettings.Cameras = oldCameras;
            _sourceMqtt = oldMqtt; _sourceUdp = oldUdpEnabled;
            _saveError = $"Kaynak kaydedilemedi. Bilgilerinizi kontrol edip yeniden deneyin. {ex.Message}";
        }
    }

    private void RestoreSiteEnvironment(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return;
        var values = JsonSerializer.Deserialize<Dictionary<string, string?>>(StripDeploymentSecrets(json));
        foreach (var entry in values ?? []) _siteEnvironment[entry.Key] = entry.Value;
    }

    private bool HasMixedPortalEndpoints =>
        string.IsNullOrWhiteSpace(GetEnv("FIELD_AUTH_API_BASE_URL")) !=
        string.IsNullOrWhiteSpace(GetEnv("FIELD_PORTAL_TIMESERIES_API_BASE_URL"));

    private string BuildFriendlyInstallGuide()
    {
        const string command = "docker compose -f docker-compose.structure.yml";
        return $"""
# Önce bu dosyayı okuyun

Baraj: {_setupName}
Baraj kimliği: {_createdStructureId}
Compose projesi: {ProjectName}
Edge portu: {_samePcEdgePort}
Node-RED portu: {_samePcNodeRedPort}

## 1. Dosyaları saha bilgisayarına götürün

ZIP'i yeni bir klasöre açın. Bu paket kurulum dosyasıdır; indirilmesi cihazların çalıştığı anlamına gelmez.
Mevcut kurulum güncelleniyorsa mevcut .env, kamera dosyası, veri klasörleri ve proje adını koruyun. Yeni paketle mevcut erişim bilgilerini değiştirmeyin.

## 2. Kurulum sorumlusu bağlantıyı kontrol etsin

Merkez ve cihaz adresleri bu bilgisayardan erişilebilir olmalıdır. Docker ile tam saha kurulumu yapılacaksa Docker çalışır durumda olmalıdır. Docker desteklenmeyen Linux cihazda yalnız kamera köprüsü çalıştırılacaksa systemd kılavuzunu kullanın; bu yöntem saha Compose servislerini veya ivmeölçer pipeline'ını başlatmaz. .env dosyasında DEYAS_JWT_SIGNING_KEY merkezle aynı olmalı; boşsa kurulum sorumlusu doldurmalıdır.
Bu dosya parola içermez; .env erişim bilgileri içerir, paketi yalnız kurulum sorumlusuyla paylaşın.

### Bu yapının saha portalı

- Portal portu `{_samePcPortalPort}`
- Auth kaynağı `{(string.IsNullOrWhiteSpace(GetEnv("FIELD_AUTH_API_BASE_URL")) ? "CENTRAL_AUTH_API_BASE_URL" : "FIELD_AUTH_API_BASE_URL")}`
- Ölçüm kaynağı `{(string.IsNullOrWhiteSpace(GetEnv("FIELD_PORTAL_TIMESERIES_API_BASE_URL")) ? "CENTRAL_TIMESERIES_API_BASE_URL" : "FIELD_PORTAL_TIMESERIES_API_BASE_URL")}`

{(HasMixedPortalEndpoints ? "Yalnız bir saha adresi girildi. Ölçüm servisi aynı kullanıcı ve yapı yetkilerini doğrulayamıyorsa HTTP 403 dönebilir." : "")}
İki saha adresi boşsa portal merkeze bağlanır. Dolu adresler kendi merkez adreslerinden önce kullanılır. Bağlantı kesilince otomatik geçiş yapılmaz.
Ortak Auth ve Timeseries ilk ZIP ile bir kez kurulur. Yerel hesap ve izinler merkezden otomatik aktarılmaz. Yerel Timeseries kullanıyorsanız ortak kurulumdaki Auth adresi ve JWT ayarlarıyla uyumu kontrol edin.
Ek yapı paketi ortak servislerin ayarlarını değiştirmez. ZIP, veritabanı yedeği veya merkez veritabanına uygulanacak migration komutları içermez.

## 3. Docker ile kurulumu başlatın

Docker ile tam saha kurulumu yapıyorsanız paket klasöründe terminal açın. Yeni kurulumda:

```sh
{(!_samePcDeployment ? "# Bu bilgisayarda ortak altyapı ilk kez kuruluyor:\ndocker compose -f docker-compose.shared-services.yml config --quiet\ndocker compose -f docker-compose.shared-services.yml pull\ndocker compose -f docker-compose.shared-services.yml up -d\n\n# Bu yapı için:\n" : "")}{command} config --quiet
{command} pull
{command} up -d
{command} ps
```

Seçenek kapalıyken ZIP ortak altyapı ile bu yapının dosyasını içerir; ortak hizmetler ilk kurulumda başlatılır. Seçenek açıkken ortak hizmetlerin zaten çalıştığı kabul edilir ve ZIP yalnız bu yapının <code>docker-compose.structure.yml</code> dosyasını içerir. Saha portalı yapı dosyasındadır; sonraki yapıların proje adı ile Edge, Node-RED ve saha portalı portları farklı olmalıdır.

Docker kullanmayan kamera bilgisayarında ZIP içindeki dockerless-camera/ klasörünü kullanın. Bridge kodu, gereksinimleri, kamera ayarları ve işletim sistemi kılavuzları bu klasördedir. Python ve FFmpeg kamera bilgisayarında çalışır.

## 4. Veri geldiğini doğrulayın

Panelde Bağlantı ve kurulum kontrolü ekranını açın. Barajı seçin; cihaz bağlantısını ve örnek veriyi kontrol edin. Baraj kartında veri toplamayı başlatın. Yalnız canlı izleme için Merkezden izle seçeneğini açın ve Merkezde tut seçeneğini kapalı bırakın.
Portalda Ölçümler ve grafikler / Kameralar ve kayıtlar ekranlarında gerçek ölçüm ve çekim zamanını kontrol edin. Veri yoksa barajın uygun durumda olduğu varsayılmaz.

Kamera varsa KAMERA_KURULUM.txt dosyasını da okuyun. Docker kullanılamayan sahalarda dockerless-camera/DOCKER_DISI_KAMERA_KURULUMU.md kılavuzundaki işletim sisteminize uygun adımı izleyin. Canlı izleme için merkezde MediaMTX, HTTPS ve WebRTC ICE erişimi ayrıca hazırlanmalıdır; infra/compose/center-deployment/LIVE_CAMERA.md dosyasına bakın.
Sorun halinde mevcut verileri veya Docker volume'larını silmeyin; teknik sorumluya bağlantı hatasını iletin.
""";
    }

    private void EnsureCameraPipelineEnabled()
    {
        var pipelines = GetEnv("SAHA_ENABLED_PIPELINES")
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(value => value.Equals("camera", StringComparison.OrdinalIgnoreCase) ? "kamera" : value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var hasEnabledCamera = _cameraSettings.Cameras.Any(camera => camera.Enabled);
        if (hasEnabledCamera && !pipelines.Contains("kamera", StringComparer.OrdinalIgnoreCase))
            pipelines.Add("kamera");
        if (pipelines.Count > 0)
            SetEnv("SAHA_ENABLED_PIPELINES", string.Join(',', pipelines.OrderBy(value => value, StringComparer.OrdinalIgnoreCase)));
        if (hasEnabledCamera)
            SetEnv("SAHA_MEDIA_ENABLED", "true");
    }
}
