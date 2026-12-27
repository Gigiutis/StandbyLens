using StandbyLens;
using System.Globalization;
using System.Text;
using XmlException = System.Xml.XmlException;
using System.Xml.Linq;

internal static partial class Tests
{
    private static void RunCore()
    {
        var resume = Examples.Load(Mode.Resume);
        CheckThat(resume.Key?.Kind == Kind.Wake && resume.Key.At < resume.Key.Logged, "embedded wake time precedes logging");
        var standby = Examples.Load(Mode.Standby);
        CheckThat(standby.Key?.Kind == Kind.Update && standby.Sessions.Length == 1, "bracketed standby activity");
        CheckThat(Examples.Load(Mode.Unavailable).Finding == Finding.Inconclusive, "denied event log");
        CheckThat(standby.Sessions[0].Start.Charge == 81 && standby.Sessions[0].End.Charge == 79, "paired charge readings");
        CheckThat(standby.Sessions[0].ActiveTime == "83.42 s", "counter is scoped to full standby session");
        CheckThat(standby.Timeline.Count(e => !standby.Window.Contains(e.At)) == 2, "context labelled separately");
        var range = standby.Window;
        var start = standby.Sessions[0].Start;
        var end = standby.Sessions[0].End;
        var work = standby.Key!;
        var wake = resume.Key!;
        var logged = resume.Timeline.Single(e => e.Kind == Kind.Resume);
        var request = resume.Timeline.First(e => e.Kind == Kind.Sleep);
        var power = standby.Timeline.Single(e => e.Kind == Kind.PowerChange);
        Finding Find(params Evidence[] items) => Incident.Analyze(range, new(items, ReadState.Ready, "")).Finding;

        CheckThat(Find() == Finding.Inconclusive, "empty query cannot prove sleep");
        CheckThat(Find(request with { At = range.Start }) == Finding.Inconclusive, "sleep request does not prove sleep");
        CheckThat(Find(logged with { At = range.Start }) == Finding.Resume, "107 at inclusive start");
        CheckThat(Find(logged with { At = range.End }) == Finding.Inconclusive, "exclude exact end");
        CheckThat(Find(wake with { At = range.Start.AddTicks(-1), Logged = range.Start }) == Finding.Inconclusive,
            "late log does not move earlier wake into incident");
        CheckThat(Find(wake with { At = range.End.AddTicks(-1), Logged = range.End.AddSeconds(25) }) == Finding.Resume,
            "delayed report places wake just inside window");
        CheckThat(Find(work) == Finding.Inconclusive, "work outside a known session is inconclusive");
        CheckThat(Find(start, work) == Finding.Inconclusive, "unmatched entry");
        CheckThat(Find(end, work) == Finding.Inconclusive, "unmatched exit");
        CheckThat(Find(start, end, power) == Finding.Inconclusive, "aggregate time and power changes cannot locate activity");
        CheckThat(Find(end with { At = range.End.AddSeconds(-1) }) == Finding.StandbyExit, "507 is a distinct exit");
        CheckThat(Find(end, work, start) == Finding.StandbyActivity, "sort reverse log order");
        CheckThat(Find(start, work, end with { Session = 999 }) == Finding.Inconclusive, "reject mismatched session keys");
        CheckThat(Find(start, work, end with { Boot = 999 }) == Finding.Inconclusive, "reject boot mismatch");
        CheckThat(Find(start, work, end with { DurationUs = 42 }) == Finding.Inconclusive, "reject conflicting counter duration");
        CheckThat(Find(start, work, end with { DurationUs = null, Session = null }) == Finding.Inconclusive, "require affirmative pairing evidence");
        CheckThat(Find(start, work, end with { DurationUs = null }) == Finding.StandbyActivity, "matching V2 key without optional duration");
        CheckThat(Find(start, work, end with { Session = null }) == Finding.StandbyActivity, "validated duration fallback");
        CheckThat(Find(start, work, end, logged with { At = work.At }) == Finding.Resume, "direct resume takes priority");
        foreach (var boundary in new[] { Kind.Restart, Kind.Boot, Kind.Shutdown, Kind.ClockChange, Kind.Sleep })
        {
            var e = work with { Info = Signature.All.Single(s => s.Kind == boundary), At = work.At.AddMinutes(-1) };
            CheckThat(Find(start, e, work, end) == Finding.Inconclusive, "do not pair across " + boundary);
        }
        CheckThat(Incident.Analyze(range, standby.Log with { State = ReadState.Partial }).Finding == Finding.Inconclusive,
            "partial reads do not support an inferred standby session verdict");
        CheckThat(Incident.Analyze(resume.Window, resume.Log with { State = ReadState.Partial }).Finding == Finding.Resume,
            "a direct resume survives a partial read");
        foreach (var state in new[] { ReadState.Denied, ReadState.Timeout, ReadState.Failed, ReadState.Unsupported })
            CheckThat(Incident.Analyze(resume.Window, resume.Log with { State = state }).Finding == Finding.Inconclusive,
                "inconclusive when source is " + state);
        var duplicate = Incident.Analyze(resume.Window, new([wake, wake], ReadState.Ready, ""));
        CheckThat(duplicate.Timeline.Length == 1, "duplicate records do not inflate timeline");

        ValidateParsing();
        ValidateTime(range);
        ValidatePrivacy(standby);
        ValidateReports();
        ValidatePower();
        ValidateIntegration();
    }

    private static void ValidateParsing()
    {
        string Event(string provider = Signature.Troubleshooter, string channel = "System", string id = "1",
            string wake = "2026-01-01T00:04:00.000000000Z") =>
            $"""
            <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
             <System><Provider Name="{provider}"/><EventID>{id}</EventID>
             <TimeCreated SystemTime="2026-01-01T00:05:00Z"/><Channel>{channel}</Channel><Computer>CANARY</Computer></System>
             <EventData><Data Name="WakeTime">{wake}</Data><Data Name="WakeSourceText">CANARY</Data></EventData>
            </Event>
            """;
        CheckThat(EventParser.Parse(Event())?.At.Minute == 4, "parse 9 fractional digits from provider XML");
        CheckThat(EventParser.Parse(Event(channel:"Security")) == null, "ignore other logs");
        CheckThat(EventParser.Parse(Event(provider:"Other")) == null, "provider identity required");
        CheckThat(EventParser.Parse(Event(id:"107")) == null, "provider and ID must both match");
        CheckThat(EventParser.Parse(Event(wake:"bad"))?.Kind == Kind.UnplacedWake, "reject bad wake time");
        CheckThat(EventParser.Parse(Event(wake:"2026-01-01T00:07:00Z"))?.Kind == Kind.UnplacedWake, "reject future wake");
        CheckThat(EventParser.Parse(Event().Replace("WakeTime", "NoSuchField"))?.Kind == Kind.UnplacedWake, "no fallback for missing WakeTime");
        CheckThat(EventParser.Parse(Event().Replace("</EventData>", "<Data Name='WakeTime'>bad</Data></EventData>"))?.Kind == Kind.UnplacedWake,
            "duplicate timing fields cannot vote");
        CheckThat(EventParser.Parse(Event().Replace("00:05:00Z", "bad")) == null, "invalid record time");
        CheckThat(!EventParser.Parse(Event())!.ToString().Contains("CANARY"), "drop computer and raw wake text at ingestion");
        Reject<XmlException>(() => EventParser.Parse("<!DOCTYPE Event SYSTEM 'file:///never-read'>" + Event()), "event DTD prohibited");
        var query = XElement.Parse(SystemLog.Query(Examples.Load(Mode.Standby).Window));
        var selects = query.Descendants("Select").ToArray();
        CheckThat(selects.Length == 4 && selects.All(x => (string?)x.Attribute("Path") == "System" &&
            x.Value.Contains("TimeCreated") && x.Value.Contains("Provider[@Name='Microsoft-Windows-")), "bounded local provider queries");
    }

    private static void ValidateTime(TimeWindow range)
    {
        var now = range.End;
        var utc = TimeZoneInfo.Utc;
        CheckThat(TimeWindow.Parse("2026-05-12 21:00", "2026-05-12 21:45", utc, now).Range == range, "UTC window round trip");
        CheckThat(TimeWindow.Parse("2026-05-12 21:44", "2026-05-12 21:00", utc, now).Error != null, "reject reversed window");
        CheckThat(TimeWindow.Parse("2026-05-12 21:00", "2026-05-12 21:46", utc, now).Error != null, "reject future end");
        CheckThat(TimeWindow.Parse("2026-05-02 21:00", "2026-05-12 21:45", utc, now).Error != null, "bound span");
        CheckThat(TimeWindow.Parse("2025-05-12 21:00", "2025-05-12 21:45", utc, now).Error != null, "bound lookback");
        var eastern = TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "Eastern Standard Time" : "America/New_York");
        var spring = DateTimeOffset.Parse("2026-03-09T00:00Z", CultureInfo.InvariantCulture);
        CheckThat(TimeWindow.Parse("2026-03-08 02:15", "2026-03-08 03:15", eastern, spring).Error != null, "reject nonexistent local time");
        CheckThat(TimeWindow.Parse("2026-03-08 01:15", "2026-03-08 03:15", eastern, spring).Range.Length == TimeSpan.FromHours(1), "DST elapsed time");
        CheckThat(TimeWindow.Parse("2026-11-01 01:15", "2026-11-01 02:15", eastern, spring.AddDays(238)).Error != null, "reject ambiguous local time");
    }

    private static void ValidatePrivacy(Incident source)
    {
        var sealedReport = source with { Log = source.Log with { Note = @"C:\Users\CANARY\details.txt PRIVATE-MACHINE" } };
        var text = ShareText.Preview(sealedReport, false);
        CheckThat(!new[] { "CANARY", "PRIVATE-MACHINE", "21:18", "2026-", "81%", "37920", "BootId", "ScenarioInstance", "<Event" }
            .Any(text.Contains), "summary omits paths, device data, wall times and raw records");
        CheckThat(text.Contains("+18 min") && text.Contains("WindowsUpdateClient") && text.Contains("19"), "share preserves relative evidence");
        CheckThat(ShareText.Preview(source, true).Contains("Synthetic example"), "label shared examples");
        var many = source with { Timeline = Enumerable.Repeat(source.Key!, 45).ToArray() };
        CheckThat(ShareText.Preview(many, false).Contains("5 more records omitted"), "summary is bounded");
    }

    private static void ValidateReports()
    {
        static BatteryPack[] Parse(string xml) => BatteryReport.Read(new MemoryStream(Encoding.UTF8.GetBytes(xml)));
        const string pack = "<Battery><Serial>secret</Serial><FullChargeCapacity>51000</FullChargeCapacity><DesignCapacity>50000</DesignCapacity></Battery>";
        const string xml = "<BatteryReport><Batteries>" + pack + "</Batteries></BatteryReport>";
        CheckThat(Parse(xml)[0].Ratio == 102, "leave over-design capacity intact");
        CheckThat(Parse(xml.Replace(pack, pack + pack)).Length == 2, "keep batteries separate");
        CheckThat(!Parse(xml)[0].ToString().Contains("secret"), "ignore serial numbers");
        Reject<InvalidDataException>(() => Parse("<html/>"), "HTML is not a battery report");
        Reject<InvalidDataException>(() => Parse("<SleepStudy/>"), "unsupported XML report");
        Reject<InvalidDataException>(() => Parse(xml.Replace("50000", "0")), "reject zero design capacity");
        Reject<InvalidDataException>(() => Parse(xml.Replace("</Battery>", "<DesignCapacity>1</DesignCapacity></Battery>")), "reject ambiguous capacities");
        Reject<XmlException>(() => Parse("<!DOCTYPE BatteryReport SYSTEM 'https://example.invalid/no'>" + xml), "report DTD prohibited");
        Reject<InvalidDataException>(() => BatteryReport.Read(new MemoryStream(new byte[BatteryReport.MaxBytes + 1])), "report size limit");
        CheckThat(!MainWindow.IsLocalXml(@"\\server\share\private.xml"), "refuse network path before file access");
    }

    private static void ValidatePower()
    {
        var args = new[] { "/a", "/requests", "/waketimers", "/devicequery wake_armed", "/lastwake" };
        CheckThat(Check.All.Select(c => c.Args).SequenceEqual(args), "only five read-only powercfg commands");
        foreach (var item in Check.All)
        {
            var p = PowerCfg.StartInfo(item, "System32");
            CheckThat(!p.UseShellExecute && p.CreateNoWindow && p.RedirectStandardOutput && p.RedirectStandardError &&
                p.FileName == Path.Combine("System32", "powercfg.exe") && string.Join(' ', p.ArgumentList) == item.Args,
                "direct launch without a shell " + item.Args);
        }
        Reject<ArgumentException>(() => PowerCfg.StartInfo(new("bad", "/invalid", ""), "System32"), "reject non-allowlisted input");
        var now = DateTimeOffset.UtcNow;
        CheckThat(PowerCfg.Interpret(Check.All[0], 5, "", now).State == ReadState.Denied, "powercfg access denied");
        CheckThat(PowerCfg.Interpret(Check.All[0], 50, "", now).State == ReadState.Unsupported, "powercfg unsupported");
        CheckThat(PowerCfg.Interpret(Check.All[0], 0, "", now).Output.Contains("no text"), "empty output is not absence");
        CheckThat(PowerCfg.Decode(Encoding.Unicode.GetBytes("DISPLAY: ü"), Encoding.ASCII) == "DISPLAY: ü", "UTF-16 console output");
        var stream = new MemoryStream(new byte[100000]);
        var drained = PowerCfg.Drain(stream, default).GetAwaiter().GetResult();
        CheckThat(drained.Length == 65537 && stream.Position == stream.Length, "bounded capture with complete drain");
        CheckThat(Native.Describe(1, 128, 255, 0).Percent == null, "no battery");
        CheckThat(Native.Describe(255, 255, 255, 0).Label.Contains("unknown"), "unknown battery flags");
        CheckThat(Native.Describe(1, 8, 74, 0).Percent == 74, "battery percentage");
    }

    private static void ValidateIntegration()
    {
        var read = SystemLog.ReadAsync(TimeWindow.Recent(2, DateTimeOffset.UtcNow), default).GetAwaiter().GetResult();
        var snapshot = PowerSnapshot.Capture(default).GetAwaiter().GetResult();
        if (!OperatingSystem.IsWindows())
        {
            CheckThat(read.State == ReadState.Unsupported && snapshot.Checks.All(c => c.State == ReadState.Unsupported),
                "other OS never substitutes live Windows data");
            return;
        }
        // No raw events, device names, command output or wall-clock readings in CI logs.
        Console.WriteLine($"Windows System reader: {read.State}. Command states: " +
            string.Join(", ", snapshot.Checks.Select(c => c.State.ToString())));
        CheckThat(read.State is ReadState.Ready or ReadState.Partial or ReadState.Denied, "real Windows EventLogReader call");
        CheckThat(snapshot.Checks.Length == 5 && snapshot.Checks[0].State == ReadState.Ready,
            "Windows powercfg /a execution and independent status for five commands");
    }
}
