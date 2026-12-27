using System.Text;

namespace StandbyLens;

internal enum Finding { Resume, StandbyActivity, StandbyExit, Inconclusive }

internal sealed record StandbySession(Evidence Start, Evidence End)
{
    public bool Contains(Evidence item) => Start.At < item.At && item.At < End.At;
    public bool HasBattery => Start.Charge.HasValue && End.Charge.HasValue;
    public string? ActiveTime => End.ActiveUs is > 0 && End.ActiveUs <= End.DurationUs
        ? FormattableString.Invariant($"{End.ActiveUs.Value / 1_000_000.0:0.###} s") : null;
}

internal sealed record Incident(TimeWindow Window, LogRead Log, Finding Finding, Evidence? Key,
    Evidence[] Timeline, StandbySession[] Sessions, int Unpaired)
{
    public string Title => Finding switch
    {
        Finding.Resume => "Windows recorded a resume",
        Finding.StandbyActivity => "Activity during Modern Standby",
        Finding.StandbyExit => "Modern Standby ended",
        _ => "Insufficient evidence"
    };

    public string Explain(TimeZoneInfo zone)
    {
        var time = Key?.At.Short(zone);
        return Finding switch
        {
            Finding.Resume when Key?.Kind == Kind.Wake =>
                $"Windows reported a wake at {time}. The record cannot tell us whether the screen lit up or what made a sound.",
            Finding.Resume => $"Windows logged a return from sleep at {time}. A resume alone cannot tell us what made a sound.",
            Finding.StandbyActivity =>
                $"Windows logged update activity at {time} between matching standby markers. No resume or exit was recorded in this window.",
            Finding.StandbyExit =>
                $"Windows logged a Modern Standby exit at {time}. This shows a change out of standby, without establishing a conventional sleep resume.",
            _ when Log.State == ReadState.Denied => "Windows denied access to the System log. A sound alone cannot tell us whether the laptop resumed.",
            _ when Log.State == ReadState.Unsupported => "This system cannot supply Windows event history. Try a built-in example to see how the timeline works.",
            _ when Log.State is ReadState.Failed or ReadState.Timeout => "The System log could not be read reliably. Current power settings cannot reconstruct this incident.",
            _ when Sessions.Length > 0 => "A standby session overlaps the window. The available records cannot confirm activity or a resume inside it.",
            _ => "No reliable resume or in-session activity was found in this window. Gaps in the log can hide a transition."
        };
    }

    public string Gap => Log.State != ReadState.Ready ? Log.Note :
        Unpaired > 0 ? "Some standby markers lack a matching boundary. They cannot establish a complete session." :
        Timeline.Any(e => e.Kind == Kind.UnplacedWake) ? "A wake report lacks a usable WakeTime and was excluded from the verdict." :
        "Short activity may leave no record. None of these events identifies a sound.";

    // No live power data, command output or imported report is an input to this function.
    public static Incident Analyze(TimeWindow window, LogRead read)
    {
        if (window.End <= window.Start) throw new ArgumentException("The time window must be positive.");
        if (read.State is not (ReadState.Ready or ReadState.Partial))
            return new(window, read, Finding.Inconclusive, null, [], [], 0);

        var records = read.Events.Where(e => e.At >= window.Start - TimeWindow.Margin &&
            e.At < window.End + TimeWindow.Margin).Distinct().OrderBy(e => e.At).ToArray();
        var inside = records.Where(e => window.Contains(e.At)).ToArray();
        var pairs = new List<StandbySession>();
        Evidence? entry = null;
        foreach (var e in records)
        {
            switch (e.Kind)
            {
                case Kind.Enter:
                    entry = e;
                    break;
                case Kind.Exit:
                    if (entry != null && e.At >= window.Start && entry.At < window.End && Matches(entry, e))
                        pairs.Add(new(entry, e));
                    entry = null;
                    break;
                case Kind.Update:
                case Kind.PowerChange:
                    break;
                default: // Never pair across a restart, sleep, resume, unplaced wake or clock adjustment.
                    entry = null;
                    break;
            }
        }

        // Adjacent events can explain the incident. They never vote as in-window transitions.
        var before = records.LastOrDefault(e => e.At < window.Start && IsBoundary(e));
        var after = records.FirstOrDefault(e => e.At >= window.End && IsBoundary(e));
        var timeline = inside.Concat(pairs.SelectMany(p => new[] { p.Start, p.End })).ToList();
        if (before?.Kind is Kind.Enter or Kind.Sleep) timeline.Add(before);
        if (after?.Kind is Kind.Exit or Kind.Resume or Kind.Wake && timeline.Any(e => e.Kind is Kind.Enter or Kind.Sleep))
            timeline.Add(after);
        var rows = timeline.Distinct().OrderBy(e => e.At).ToArray();
        var unpaired = rows.Count(e => e.Kind is Kind.Enter or Kind.Exit &&
            !pairs.Any(p => p.Start == e || p.End == e));
        Incident Make(Finding finding, Evidence? key) => new(window, read, finding, key, rows, [.. pairs], unpaired);

        // Event 107 and a delayed event 1 can describe a single return. Never count them as separate wakes.
        var resume = inside.FirstOrDefault(e => e.Kind is Kind.Wake or Kind.Resume);
        if (resume != null) return Make(Finding.Resume, resume);
        var exit = inside.FirstOrDefault(e => e.Kind == Kind.Exit);
        if (exit != null) return Make(Finding.StandbyExit, exit);
        if (read.State == ReadState.Ready)
        {
            var work = inside.FirstOrDefault(e => e.Kind == Kind.Update && pairs.Any(p => p.Contains(e)));
            if (work != null) return Make(Finding.StandbyActivity, work);
        }
        return Make(Finding.Inconclusive, null);
    }

    private static bool IsBoundary(Evidence e) => e.Kind is not (Kind.Update or Kind.PowerChange);

    private static bool Matches(Evidence start, Evidence end)
    {
        if (end.At <= start.At || (start.Boot != null && end.Boot != null && start.Boot != end.Boot)) return false;
        if (start.Session != null && end.Session != null && start.Session != end.Session) return false;
        // Require a matching V2 session key or a consistent duration, and reject conflicting metadata.
        if (end.DurationUs is { } duration)
        {
            var elapsed = (end.At - start.At).Ticks / 10;
            return duration > 0 && duration <= long.MaxValue && Math.Abs(elapsed - (long)duration) <= 2_000_000;
        }
        return start.Session is > 0 && start.Session == end.Session;
    }
}

internal static class ShareText
{
    // Positive allowlist. Never use Log.Note, a file name, a local clock, a session key or process output here.
    public static string Preview(Incident incident, bool synthetic)
    {
        var b = new StringBuilder();
        b.AppendLine(synthetic ? "StandbyLens | Synthetic example" : "StandbyLens | Incident summary");
        b.AppendLine($"Window length     {Clock.Duration(incident.Window.Length)}");
        b.AppendLine($"Finding           {incident.Title}");
        b.AppendLine($"System log        {incident.Log.State}");
        b.AppendLine();
        b.AppendLine("Records relative to the start of the window");
        var events = incident.Timeline.Where(e => incident.Window.Contains(e.At)).ToArray();
        if (events.Length == 0) b.AppendLine("No matching in-window records available.");
        foreach (var item in events.Take(40))
        {
            var offset = (int)(item.At - incident.Window.Start).TotalMinutes;
            b.AppendLine($"+{offset} min   {item.Info.Source}   {item.Info.Title}");
        }
        if (events.Length > 40) b.AppendLine($"{events.Length - 40} more records omitted.");
        if (incident.Finding == Finding.StandbyActivity)
            b.AppendLine("System log events 506 and 507 bracket the activity. No in-window resume or exit was recorded.");
        if (incident.Unpaired > 0) b.AppendLine("Some standby boundaries could not be paired.");
        b.AppendLine();
        b.Append("Log gaps are possible. This cannot identify a sound or prove its cause.");
        return b.ToString();
    }
}
