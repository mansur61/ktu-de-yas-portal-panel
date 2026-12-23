using KtuDeYasPortal.Panel.Infrastructure.Persistence;

namespace KtuDeYasPortal.Panel.Application.Services;

public sealed class AlarmThreshold
{
    public string Condition { get; set; } = ">";
    public double? Value { get; set; }
    public double? Lower { get; set; }
    public double? Upper { get; set; }

    public static AlarmThreshold From(AlertRuleDto rule) => new()
    {
        Condition = rule.ThresholdLower.HasValue ? "inside" : rule.Operator,
        Value = rule.Threshold, Lower = rule.ThresholdLower, Upper = rule.ThresholdUpper
    };

    public void SetTrialRange(double baseline)
    {
        Condition = "outside";
        Lower = baseline - 0.01;
        Upper = baseline + 0.01;
    }

    public IEnumerable<AlertRuleDto> Build(string device, AlertRuleDto common)
    {
        AlertRuleDto Rule(string op, double value) => new()
        {
            DeviceId = device, StructureId = common.StructureId, SensorType = common.SensorType,
            Metric = common.Metric.Trim(), Severity = common.Severity, IsActive = common.IsActive,
            DataSource = common.DataSource, StartTime = common.StartTime, EndTime = common.EndTime,
            TimeZoneId = common.TimeZoneId, Operator = op, Threshold = value
        };

        if (Condition is "inside" or "outside")
        {
            if (Lower is not double lo || Upper is not double hi || !double.IsFinite(lo) ||
                !double.IsFinite(hi) || lo > hi || (Condition == "outside" && lo == hi))
                throw new ArgumentException($"{device} için alt ve üst sınırları kontrol edin.");
            if (Condition == "outside")
            {
                // The field evaluator treats paired bounds as an inclusive in-range alarm.
                yield return Rule("<", lo);
                yield return Rule(">", hi);
            }
            else
            {
                var rule = Rule(common.Operator == "group" ? ">" : common.Operator, common.Threshold);
                rule.ThresholdLower = lo;
                rule.ThresholdUpper = hi;
                yield return rule;
            }
        }
        else
        {
            if (Value is not double value || !double.IsFinite(value))
                throw new ArgumentException($"{device} için eşik değeri girin.");
            yield return Rule(Condition, value);
        }
    }
}
