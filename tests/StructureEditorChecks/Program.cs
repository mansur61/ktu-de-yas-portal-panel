using KtuDeYasPortal.Panel.Application.Services;
using KtuDeYasPortal.Panel.Domain.Interfaces;
using System.Reflection;
using DeYas.DigitalTwin;
using KtuDeYasPortal.Panel.Components.Pages;
using KtuDeYasPortal.Panel.Domain.Entities;
using KtuDeYasPortal.Panel.Infrastructure.Persistence;

const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
var page = new Structures();
var pageType = typeof(Structures);
var checks = 0;
void Check(bool condition, string description)
{
    if (!condition) throw new Exception(description);
    checks++;
}

void SetField(string name, object value) =>
    pageType.GetField(name, Flags)!.SetValue(page, value);

var wizardSensorId = Guid.NewGuid();
SetField("_newStructureSensors", new List<Sensor>
{
    new()
    {
        Id = wizardSensorId,
        Name = "İvme sensörü",
        DeviceId = "device-wizard",
        Metrics = "x,y,z",
        LastUpdated = DateTime.UtcNow,
        LastValue = 2.5
    }
});
var wizardSensors = (IReadOnlyList<TwinModelSensor>)pageType.GetProperty("WizardModelSensors", Flags)!.GetValue(page)!;
Check(wizardSensors.Single().DeviceId == "device-wizard", "Wizard viewer keeps DeviceId");
Check(wizardSensors.Single().Metrics == "x,y,z" && wizardSensors.Single().LastValue == 2.5, "Wizard viewer carries available reading metadata");
Check(!wizardSensors.Single().HasModelPosition, "Unplaced zero XYZ remains an unplaced sensor");

var structureId = Guid.NewGuid();
var detailSensorId = Guid.NewGuid();
var structure = new Structure
{
    Id = structureId,
    ModelUrl = "https://example.test/structure.glb",
    Sensors =
    [
        new StructureSensor
        {
            SensorId = detailSensorId,
            Name = "Gövde sensörü",
            DeviceId = "device-detail",
            SensorType = "Accelerometer",
            Metrics = "x,y,z"
        }
    ]
};
SetField("_editingStructure", structure);
var detailSensors = (IReadOnlyList<TwinModelSensor>)pageType.GetProperty("DetailModelSensors", Flags)!.GetValue(page)!;
Check(detailSensors.Count == 1 && detailSensors.Single().Id == detailSensorId, "Editor options are scoped to the selected structure");
Check(detailSensors.Single().DeviceId == "device-detail" && detailSensors.Single().Metrics == "x,y,z", "Structure viewer keeps placement identity and metrics");

pageType.GetMethod("OnDetailModelSensorChanged", Flags)!.Invoke(page, [detailSensors.Single()]);
Check((Guid?)pageType.GetField("_detailSelectedSensorId", Flags)!.GetValue(page) == detailSensorId, "SearchableSelect callback drives viewer SelectedId");
Check((bool)pageType.GetProperty("CanManageSelectedStructure", Flags)!.GetValue(page)! == false, "Structure placement is locked without management access");
await (Task)pageType.GetMethod("SaveDetailModelPositionAsync", Flags)!.Invoke(
    page, [new ModelPositionSelection(detailSensorId, 1, 2, 3, 0, 0, 0)])!;
Check(pageType.GetField("_saveError", Flags)!.GetValue(page) is string message && message.Contains("yetkiniz"), "Unauthorized placement updates are rejected");
pageType.GetMethod("ConfirmDelete", Flags)!.Invoke(page, [structureId]);
Check(pageType.GetField("_deletingId", Flags)!.GetValue(page) is null, "Unauthorized structure deletion is rejected");

SetField("_manageAccess", new PanelAccessSnapshot(false, [structureId]));
Check((bool)pageType.GetProperty("CanManageSelectedStructure", Flags)!.GetValue(page)!, "Structure management access enables editor actions");

var now = DateTime.UtcNow;
var probe = new Sensor { DeviceId = "acc-1", LocationId = "site" };
var rule = new AlertRuleDto { DeviceId = "*", StructureId = structureId, Metric = "samples", Threshold = .7, Severity = "critical" };
var reading = new SensorDataPoint(probe.DeviceId, probe.LocationId, now, new(), [0.9, .. Enumerable.Repeat(0d, 300)]);
string Evaluate(SensorDataPoint? point, params FieldAlert[] alarms) =>
    PanelSensorHealth.Evaluate(probe, structureId, point, null, alarms, [rule], now).Status;
Check(Evaluate(reading) == "critical", "The raw waveform exceeds the threshold outside the displayed tail");
Check(Evaluate(reading with { Timestamp = now.AddMinutes(-3) }) == "no-data", "Stale waveform cannot trigger a threshold");
rule.StructureId = Guid.NewGuid();
Check(Evaluate(reading) == "healthy", "Rule from another structure is ignored");
var alarm = new FieldAlert("alarm", probe.DeviceId, probe.LocationId, "critical", "alarm", now, null, null, null, StructureId: structureId);
Check(Evaluate(null, alarm) == "critical", "Active field alarm takes precedence");
Check(Evaluate(null, alarm with { StructureId = Guid.NewGuid() }) == "no-data", "Foreign field alarm is ignored");
Check(Evaluate(null, alarm with { IsActive = false }) == "no-data", "Resolved alarm is ignored");

// A critical measurement must appear before any field notification arrives.
rule.StructureId = structureId;
var notifications = new AlertState();
var realtime = new SensorDataState();
var otherSite = Guid.NewGuid();
var snapshot = new PanelAlertSnapshot([
    new(structureId, "Setam", probe, reading),
    new(otherSite, "Other", probe, reading)
], [rule], false);
var issue = snapshot.CurrentIssues(notifications, realtime, now).Single();
Check(issue.SiteId == structureId && issue.Status == "critical", "Alarm feed counts the affected sensor in its own structure");
Check(notifications.FieldAlertCount == 0, "Calculated thresholds do not create field notifications");
notifications.UpsertFieldAlert(alarm);
Check(notifications.FieldAlertCount == 1, "Badge counts an active notification");
Check(snapshot.CurrentIssues(notifications, realtime, now.AddMinutes(3), thresholdsOnly: true).Count == 0,
    "An active notification does not turn a stale reading into a threshold breach");
Check(snapshot.CurrentIssues(notifications, realtime, now).Count == 1, "Alarm and threshold count the same sensor once");
notifications.UpsertFieldAlert(alarm with { IsActive = false });
Check(snapshot.CurrentIssues(notifications, realtime, now).Count == 1, "Resolving a notification does not clear a current threshold");
Check(snapshot.CurrentIssues(notifications, realtime, now.AddMinutes(3)).Count == 0, "Expired threshold and resolved alert clear from current issues");

Check(notifications.FieldAlertCount == 0, "Resolved notification leaves the badge");
Check(snapshot.CurrentIssues(notifications, realtime, now, thresholdsOnly: true).Count == 1,
    "Measurement remains independent of notification resolution");
notifications.UpsertFieldAlert(alarm);
var newer = alarm with { Timestamp = now.AddSeconds(1) };
notifications.UpsertFieldAlert(newer);
notifications.ResolveIfUnchanged(alarm);
Check(notifications.FieldAlertCount == 1, "Late closure cannot hide a newer alert");
notifications.ResolveIfUnchanged(newer);
Check(notifications.FieldAlertCount == 0, "Confirmed closure removes an active badge entry");
LiveFlowChecks.Run(Check);
Console.WriteLine($"{checks} structure editor checks passed.");
