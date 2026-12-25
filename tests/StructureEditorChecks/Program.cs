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

var editor = new AlertRules();
var site = new Structure { Sensors = [
    new() { DeviceId = "x", SensorType = "Accelerometer" },
    new() { DeviceId = "z", SensorType = "Accelerometer" },
    new() { DeviceId = "t", SensorType = "Temperature" }
] };
typeof(AlertRules).GetField("_structures", Flags)!.SetValue(editor, new List<Structure> {
    site, new() { Sensors = [new() { DeviceId = "other" }] }
});
var scope = (AlertRuleDto)typeof(AlertRules).GetField("_form", Flags)!.GetValue(editor)!;
scope.StructureId = site.Id;
scope.SensorType = "Accelerometer";
var available = (IEnumerable<StructureSensor>)typeof(AlertRules).GetProperty("AvailableSensors", Flags)!.GetValue(editor)!;
Check(available.Select(s => s.DeviceId).SequenceEqual(["x", "z"]), "Devices filtered by site and type");
var selection = (Dictionary<string, AlarmThreshold>)typeof(AlertRules).GetField("_selected", Flags)!.GetValue(editor)!;
void Pick(string id) => typeof(AlertRules).GetMethod("SelectDevice", Flags)!.Invoke(editor, [id, true]);
Pick("*");
Pick("x");
Pick("z");
Check(selection.Count == 2 && selection["x"] != selection["z"], "Independent thresholds replace wildcard");
Pick("*");
Check(selection.Keys.Single() == "*", "Wildcard clears individual selection");
typeof(AlertRules).GetMethod("ResetScope", Flags)!.Invoke(editor, null);
Check(selection.Count == 0, "Scope change clears device selection");

var commonRule = new AlertRuleDto { StructureId = Guid.NewGuid(), Metric = "samples", Severity = "critical" };
foreach (var (device, baseline, low, high) in new[] { ("x", 0d, -0.01, 0.01), ("y", 0d, -0.01, 0.01), ("z", 1d, 0.99, 1.01) })
{
    var limit = new AlarmThreshold();
    limit.SetTrialRange(baseline);
    var pair = limit.Build(device, commonRule).ToList();
    bool Matches(double value) => pair.Any(r => DeYas.Contracts.MonitoringHealth.ThresholdMatches(
        value, r.Operator, r.Threshold, r.ThresholdLower, r.ThresholdUpper));
    Check(pair.Count == 2 && pair.All(r => r.StructureId == commonRule.StructureId &&
        r.DeviceId == device && r.Severity == "critical" && r.Metric == "samples"), $"Rule scope {device}");
    Check(!Matches(low) && !Matches(baseline) && !Matches(high), $"Normal range {device}");
    Check(Matches(low - 0.001) && Matches(high + 0.001), $"Outside range {device}");
}
var inclusive = new AlarmThreshold { Condition = "inside", Lower = -1, Upper = 1 }.Build("*", commonRule).Single();
Check(inclusive.DeviceId == "*" && AlarmThreshold.From(inclusive).Condition == "inside", "Existing inclusive range");
try
{
    new AlarmThreshold { Condition = "outside", Lower = 2, Upper = 1 }.Build("x", commonRule).ToList();
    throw new Exception("Reversed limits accepted");
}
catch (ArgumentException) { checks++; }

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
var testGroup = new DeYas.Contracts.SensorAlarmGroup(true, 1, [
    new("other", "outside", null, -0.01, 0.01),
    new(probe.DeviceId, "outside", null, 0.99, 1.01)
]);
var groupRule = new AlertRuleDto { DeviceId = "other", StructureId = structureId, Metric = "samples",
    SensorGroup = testGroup, Operator = "group", Severity = "critical" };
var groupedSnapshot = snapshot with { Rules = [groupRule] };
Check(groupedSnapshot.CurrentIssues(notifications, realtime, now, true).Single().Reason!.Contains("Hepsi"),
    "Member breach visible without group alarm");
Check(groupedSnapshot.CurrentIssues(notifications, realtime, now.AddSeconds(121), true).Count == 0,
    "Group reading expires");
typeof(AlertRules).GetMethod("OpenEdit", Flags)!.Invoke(editor, [groupRule]);
Check(selection.Count == 2 && selection[probe.DeviceId].Lower == 0.99 &&
    (string)typeof(AlertRules).GetField("_mode", Flags)!.GetValue(editor)! == "all", "Reopen grouped rule");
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
await DeploymentZipChecks.RunAsync();
Console.WriteLine($"{checks} structure editor checks passed.");
