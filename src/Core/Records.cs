using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace StandbyLens;

internal enum Kind
{
    Sleep, Resume, Wake, Enter, Exit, Update, PowerChange, Restart, Boot, Shutdown, ClockChange, UnplacedWake
}

internal sealed record Signature(string Provider, int Id, Kind Kind, string Title, string Meaning)
{
    public const string Kernel = "Microsoft-Windows-Kernel-Power";
    public const string Troubleshooter = "Microsoft-Windows-Power-Troubleshooter";
    public const string Update = "Microsoft-Windows-WindowsUpdateClient";
    public const string General = "Microsoft-Windows-Kernel-General";

    public static readonly Signature[] All =
    [
        new(Kernel, 42, Kind.Sleep, "Sleep requested",
            "Windows started entering a low-power state. This alone cannot show that sleep completed or lasted."),
        new(Kernel, 107, Kind.Resume, "Resume recorded",
            "Windows logged a return from sleep. The timestamp is the record time. A resume can happen without a user signing in."),
        new(Troubleshooter, 1, Kind.Wake, "Wake time reported",
            "Windows reported a return from a low-power state. WakeTime can precede the log entry. This can describe the same return as event 107."),
        new(Kernel, 506, Kind.Enter, "Modern Standby began",
            "Windows marked the start of a Modern Standby session. A screen-off session can include both work and idle time."),
        new(Kernel, 507, Kind.Exit, "Modern Standby ended",
            "Windows logged an exit from Modern Standby. This is a distinct transition from a conventional sleep resume. It does not say who was present."),
        new(Update, 19, Kind.Update, "Update completion logged",
            "Windows Update logged a successful installation. Its timestamp records activity. It cannot identify what caused a sound."),
        new(Kernel, 105, Kind.PowerChange, "Power source changed",
            "Windows reported a power-source change. This does not establish a wake."),
        new(Kernel, 41, Kind.Restart, "Unexpected restart logged",
            "Windows found that the previous shutdown was incomplete. This was logged after restarting."),
        new(General, 12, Kind.Boot, "Windows started", "A startup record alone cannot establish a sleep resume."),
        new(General, 13, Kind.Shutdown, "Windows shutting down", "Windows recorded a shutdown boundary."),
        new(General, 1, Kind.ClockChange, "System clock adjusted",
            "Clock adjustments can affect event ordering. Standby sessions are not paired across this marker.")
    ];
    public static readonly Signature Unplaced = new(Troubleshooter, 1, Kind.UnplacedWake, "Wake time unavailable",
        "The report lacks a usable WakeTime. Its log time cannot place the wake inside this window.");
    public string Source => Provider["Microsoft-Windows-".Length..] + "  ·  " + Id;
}

internal sealed record Evidence(Signature Info, DateTimeOffset At, DateTimeOffset Logged,
    ulong? Session = null, ulong? Boot = null, ulong? DurationUs = null, ulong? ActiveUs = null, double? Charge = null)
{
    public Kind Kind => Info.Kind;
}

internal enum ReadState { Ready, Partial, Denied, Unsupported, Failed, Timeout }
internal sealed record LogRead(IReadOnlyList<Evidence> Events, ReadState State, string Note, DateTimeOffset? Oldest = null)
{
    public static LogRead Empty(ReadState state, string note) => new([], state, note);
}

internal static class SafeXml
{
    public static XmlReaderSettings Settings(int limit) => new()
    {
        DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = limit,
        IgnoreComments = true, IgnoreProcessingInstructions = true, MaxCharactersFromEntities = 1024
    };
}

internal static class EventParser
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/win/2004/08/events/event";

    // Some Windows providers render 100 ns FILETIME values with nine fractional digits.
    internal static DateTimeOffset? Timestamp(string? text)
    {
        if (text is null || text.Length is < 20 or > 30 || !text.EndsWith('Z')) return null;
        if (text.Length > 28)
        {
            if (text[19] != '.' || text[27..^1].Any(c => c != '0')) return null;
            text = text[..27] + "Z";
        }
        return DateTimeOffset.TryParseExact(text, ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"],
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var instant) && instant.Year >= 2000 ? instant : null;
    }

    internal static Evidence? Parse(string xml)
    {
        using var reader = XmlReader.Create(new StringReader(xml), SafeXml.Settings(512 * 1024));
        return Parse(XElement.Load(reader));
    }

    internal static Evidence? Parse(XElement item)
    {
        if (item.Name != Ns + "Event") return null;
        var system = item.Element(Ns + "System");
        if (system?.Element(Ns + "Channel")?.Value != "System") return null;
        string? provider = (string?)system.Element(Ns + "Provider")?.Attribute("Name");
        if (!int.TryParse(system.Element(Ns + "EventID")?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            return null;
        var match = Signature.All.SingleOrDefault(s => s.Provider == provider && s.Id == id);
        if (match is null || Timestamp((string?)system.Element(Ns + "TimeCreated")?.Attribute("SystemTime")) is not { } logged)
            return null;
        var fields = item.Element(Ns + "EventData")?.Elements(Ns + "Data").ToArray() ?? [];
        string? Field(string name)
        {
            var values = fields.Where(f => (string?)f.Attribute("Name") == name).Take(2).ToArray();
            return values.Length == 1 ? values[0].Value : null;
        }
        ulong? Number(string name) =>
            ulong.TryParse(Field(name), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n < ulong.MaxValue ? n : null;
        if (match.Kind == Kind.Wake)
        {
            var wake = Timestamp(Field("WakeTime"));
            var sleep = Timestamp(Field("SleepTime"));
            if (wake is null || wake > logged || sleep >= wake) return new(Signature.Unplaced, logged, logged);
            return new(match, wake.Value, logged);
        }
        if (match.Kind is not (Kind.Enter or Kind.Exit)) return new(match, logged, logged);
        var side = match.Kind == Kind.Enter ? "Enter" : "Exit";
        var current = Number("BatteryRemainingCapacityOn" + side);
        var full = Number("BatteryFullChargeCapacityOn" + side);
        double? charge = full is > 0 and < uint.MaxValue && current <= full
            ? 100.0 * current.Value / full.Value : null;
        return new(match, logged, logged, Number("ScenarioInstanceIdV2"), Number("BootId"),
            Number("DurationInUs"), Number("ActiveResidencyInUs"), charge);
    }
}
