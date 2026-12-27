using System.Xml.Linq;

namespace StandbyLens;

internal enum Mode { Laptop, Resume, Standby, Unavailable }

internal static class Examples
{
    internal static readonly string[] Choices = ["This laptop", "Demo · Resume", "Demo · Standby", "Demo · Missing log"];

    internal static Stream File(string name) => typeof(Examples).Assembly.GetManifestResourceStream($"Demo.{name}.xml")
        ?? throw new InvalidOperationException("Missing example.");

    public static Incident Load(Mode mode)
    {
        if (mode == Mode.Laptop) throw new ArgumentException("Choose a synthetic example.");
        using var stream = File(mode.ToString().ToLowerInvariant());
        var root = XElement.Load(stream);
        var from = EventParser.Timestamp((string?)root.Attribute("From"))!.Value;
        var to = EventParser.Timestamp((string?)root.Attribute("Until"))!.Value;
        var state = Enum.Parse<ReadState>((string)root.Attribute("State")!);
        var events = root.Elements().Select(e => EventParser.Parse(e) ?? throw new InvalidDataException()).ToArray();
        return Incident.Analyze(new(from, to), new(events, state, state == ReadState.Ready ?
            "Selected System events are available in this example." :
            "Windows denied access to the System log. No elevation was requested."));
    }

    public static PowerSnapshot Snapshot(Mode mode, TimeWindow window)
    {
        var time = window.End.AddMinutes(12);
        string[] values = [
            "Available in this example\n    Standby (S0 Low Power Idle)\n    Hibernate",
            "DISPLAY:\n    None.\nSYSTEM:\n    None.",
            "No active wake timers in this example.",
            "HID Keyboard Device",
            "Wake History Count - 0"
        ];
        var checks = Check.All.Select((item, i) => new CheckResult(item,
            i is 1 or 2 && mode == Mode.Unavailable ? ReadState.Denied : ReadState.Ready,
            i is 1 or 2 && mode == Mode.Unavailable ? "Windows denied this check." : values[i], time)).ToArray();
        return new(time, "On battery", 78, "Modern Standby capable (S0)", checks);
    }

    internal static bool Verify()
    {
        using var battery = File("battery");
        return Load(Mode.Resume).Finding == Finding.Resume &&
            Load(Mode.Standby).Finding == Finding.StandbyActivity &&
            Load(Mode.Unavailable).Finding == Finding.Inconclusive &&
            BatteryReport.Read(battery).Single() == new BatteryPack(52000, 48000);
    }
}
