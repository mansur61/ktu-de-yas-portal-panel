using System.Reflection;
using KtuDeYasPortal.Panel.Components.Pages;
using KtuDeYasPortal.Panel.Domain.Entities;

internal static class LiveFlowChecks
{
    public static void Run(Action<bool, string> check)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var page = new DigitalTwin();
        var sensor = new Sensor();
        var now = DateTime.UtcNow;
        var states = (Dictionary<Guid, (string Status, DateTime? Seen)>)
            typeof(DigitalTwin).GetField("_health", flags)!.GetValue(page)!;
        bool Live() => (bool)typeof(DigitalTwin).GetMethod("HasLiveData", flags)!.Invoke(page, [sensor])!;
        void Observe(DateTime packet) =>
            typeof(DigitalTwin).GetMethod("ObserveLatest", flags)!.Invoke(page, [sensor.Id, packet]);
        states[sensor.Id] = ("critical", now);
        check(Live(), "A critical sensor can still be live");
        states[sensor.Id] = ("healthy", now.AddMinutes(-3));
        check(!Live(), "Old data is not live");
        Observe(now.AddMinutes(-3));
        Observe(now.AddMinutes(-3));
        check(!Live(), "Reading the same packet again does not advance the flow");
        Observe(now.AddMinutes(-3).AddSeconds(1));
        check(Live(), "An advancing stream is live despite clock skew");
    }
}
