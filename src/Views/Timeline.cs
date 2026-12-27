using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using static StandbyLens.Kit;

namespace StandbyLens;

internal sealed partial class MainWindow
{
    private Control Timeline(Incident result)
    {
        var window = result.Window;
        var (color, background, outline, icon) = result.Finding switch
        {
            Finding.Inconclusive => (Amber, "#FFF8E8", "#E8D9B6", "M10 8C10 4 17 4 17 8C17 11 12 11 12 14 M12 17V18 M12 2A10 10 0 1 1 11.999 2"),
            Finding.StandbyActivity or Finding.StandbyExit =>
                (Blue, "#EDF3FF", "#C7D9F5", "M20 14A9 9 0 0 1 10 3A9 9 0 1 0 20 14 M15 8H21 M18 5V11"),
            _ => (Teal, "#E2F4EC", "#B8DDCF", "M12 2V11 M6 5A9 9 0 1 0 18 5")
        };
        var title = Named(Heading(result.Title, 26), result.Title, "finding");
        AutomationProperties.SetLiveSetting(title, AutomationLiveSetting.Polite);
        var finding = Surface(Columns("Auto,*,Auto", 16, Symbol(icon, color, 36),
            Stack(4, title, Text(result.Explain(Zone), 15, "#30465A")),
            Stack(3, Label("Window", color), Heading(Clock.Duration(window.Length), 19, color))), 20, background, outline);

        var records = result.Timeline;
        int count = records.Count(e => window.Contains(e.At));
        var description = $"{count} in window";
        if (records.Length > count) description += $"  ·  {records.Length - count} nearby";
        var list = Stack(12, Columns("*,Auto", 8, Heading("Incident timeline"), Text(description, 13, Muted)));
        var dateFormat = window.Start.Show(Zone, "yyyyMMdd") == window.End.Show(Zone, "yyyyMMdd") ?
            "dd MMM  HH:mm:ss" : "dd MMM yyyy  HH:mm:ss";
        var axis = Columns("*,Auto,*", 8, Text(window.Start.Show(Zone, dateFormat), 12.5, Muted),
            Heading(ZoneLabel, 12.5, Muted), Text(window.End.Show(Zone, dateFormat), 12.5, Muted));
        axis.Children[2].HorizontalAlignment = HorizontalAlignment.Right;
        list.Children.Add(Stack(2, new EvidenceScale(result, color), axis));
        list.Children.Add(Rule());

        var details = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        void SetDetail(Evidence e)
        {
            _selected = e;
            details.Content = Details(result, e);
        }

        if (records.Length == 0)
        {
            list.Children.Add(Stack(8, Heading(result.Log.State == ReadState.Ready ?
                "No matching events" : "No usable timeline records", 16),
                Text("Check the date and time zone first. Widen the window to include the last time you closed the lid and the next time you used the laptop.", 14, Muted)));
            list.Children.Add(ActionButton(Demo ? "See a resume example" : "Try a synthetic example", "tryDemo",
                () => _modes.SelectedIndex = (int)Mode.Resume));
            details.Content = Note("What would count?",
                "Windows can log a resume directly. A Modern Standby entry and exit need a separate activity record between them to place work inside the window.");
        }
        else
        {
            int page = Math.Max(0, Array.IndexOf(records, _selected)) / _rowLimit;
            int first = page * _rowLimit;
            var rowButtons = new List<(Button Button, Evidence Item)>();
            var rows = Stack(3);
            void Select(Evidence e)
            {
                SetDetail(e);
                foreach (var row in rowButtons)
                {
                    row.Button.Classes.Set("selected", row.Item == e);
                    var text = $"{row.Item.At.Input(Zone)} {ZoneLabel}, {row.Item.Info.Title}, {row.Item.Info.Source}";
                    if (!window.Contains(row.Item.At)) text += ", outside the window";
                    if (result.Key == row.Item) text += ", key evidence";
                    AutomationProperties.SetName(row.Button, text + (row.Item == e ? ", selected" : ""));
                }
            }

            foreach (var item in records.Skip(first).Take(_rowLimit))
            {
                var e = item;
                int index = first + rowButtons.Count;
                var button = ActionButton(e.Info.Title, "event" + index, () =>
                {
                    Select(e);
                    if (_compact) details.BringIntoView();
                });
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                button.Padding = new Thickness(10, 8);
                button.MinHeight = 60;
                bool outside = !window.Contains(e.At);
                bool key = result.Key == e;
                var dot = new Border
                {
                    Background = Paint(outside ? White : key ? color : "#637D92"),
                    BorderBrush = Paint(key ? color : "#637D92"), BorderThickness = new Thickness(2),
                    Width = 11, Height = 11, CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Center
                };
                var when = Stack(0, Heading(e.At.Short(Zone), 14, outside ? Muted : Ink));
                if (e.At.Show(Zone, "yyyyMMdd") != window.Start.Show(Zone, "yyyyMMdd") || window.Length >= TimeSpan.FromDays(1))
                    when.Children.Add(Text(e.At.Show(Zone, "dd MMM"), 12, Muted));
                var marker = outside ? Token(e.At < window.Start ? "Before" : "After", Muted, "#EDF1F5") :
                    key ? Token("Key record", color, background) : new Border();
                button.Content = Columns("76,16,*,Auto", 7, when, dot, Stack(1,
                    Heading(e.Info.Title, 14.5, outside ? Muted : Ink), Text(e.Info.Source, 12.5, Muted)), marker);
                rowButtons.Add((button, e));
                rows.Children.Add(button);
            }
            list.Children.Add(rows);
            Select(_selected ?? records[0]);

            if (records.Length > _rowLimit)
            {
                var prev = ActionButton("Previous", "previous", () => { _selected = records[first - _rowLimit]; Render(); });
                var next = ActionButton("Next", "next", () => { _selected = records[first + _rowLimit]; Render(); });
                prev.IsEnabled = first > 0;
                next.IsEnabled = first + _rowLimit < records.Length;
                list.Children.Add(Columns("Auto,*,Auto", 12, prev,
                    Text($"{first + 1}–{first + rowButtons.Count} of {records.Length}", 13, Muted), next));
            }
            list.Children.Add(Rule());
            list.Children.Add(Text(records.Length > count ?
                "Before and After provide context only. Select any record for its exact time and source." :
                "Select a record to inspect its time and source. Two records may describe one transition.", 13, Muted));
        }

        var sourceInfo = Stack(8, Columns("*,Auto", 8, Heading("System log", 15), StateToken(result.Log.State)),
            Text(result.Gap, 13.5, Muted));
        if (result.Log.Oldest is { } oldest)
            sourceInfo.Children.Add(Text("Oldest retained record  ·  " + oldest.Show(Zone, "dd MMM yyyy  HH:mm") + " " + ZoneLabel, 12.5, Muted));
        var right = Stack(14, details, Surface(sourceInfo, 16));
        Control evidence = _compact ? Stack(14, Surface(list), right) : Columns("1.58*,1*", 16, Surface(list), right);
        return Stack(16, finding, evidence);
    }

    private Control Details(Incident result, Evidence e)
    {
        string placement = result.Window.Contains(e.At) ? "Inside window" : "Outside window";
        var content = Stack(11,
            Columns("*,Auto", 8, Label("Record details"), Token(placement, Muted, Grey)),
            Heading(e.Info.Title, 18), Text(e.Info.Meaning, 14, Muted), Rule(),
            Stack(2, Label("System  /  Event " + e.Info.Id), Text(e.Info.Provider, 13.5)),
            Stack(2, Label(e.Kind == Kind.Wake ? "Reported wake time" : "Logged at"), Text(e.At.Exact(), 13.5)));
        if (e.Logged != e.At) content.Children.Add(Stack(2, Label("Logged at"), Text(e.Logged.Exact(), 13.5)));
        if (Zone != TimeZoneInfo.Utc)
            content.Children.Add(Text(e.At.Show(Zone, "dd MMM yyyy  HH:mm:ss  'UTC'zzz"), 13, Muted));
        if (e.Charge.HasValue) content.Children.Add(Text($"Reported charge  ·  {e.Charge:0.#}%", 13, Muted));
        var pair = result.Sessions.FirstOrDefault(p => p.Start == e || p.End == e || p.Contains(e));
        if (pair != null)
        {
            string time = pair.Start.At.Short(Zone) + " – " + pair.End.At.Short(Zone) + " " + ZoneLabel;
            content.Children.Add(Stack(3, Label("Matching standby session"), Text(time, 14),
                Text("Kernel-Power events 506 and 507", 13, Muted)));
        }
        var section = Surface(content);
        AutomationProperties.SetLiveSetting(section, AutomationLiveSetting.Polite);
        return section;
    }
}

// The axis plots only in-window timestamps. Context records are deliberately outside this scale.
internal sealed class EvidenceScale : Control
{
    private readonly Incident _incident;
    private readonly IBrush _accent;
    internal EvidenceScale(Incident incident, string color)
    {
        _incident = incident;
        _accent = Paint(color);
        Height = 23;
        Named(this, "Event positions on a linear time scale. Detailed times follow below.");
    }

    public override void Render(DrawingContext context)
    {
        double width = Bounds.Width - 16;
        if (width <= 0) return;
        double X(DateTimeOffset t) => 8 + width * Math.Clamp((t - _incident.Window.Start).TotalMilliseconds /
            _incident.Window.Length.TotalMilliseconds, 0, 1);
        var line = new Pen(Paint("#BBCAD6"), 1.5);
        context.DrawLine(line, new Point(8, 11), new Point(width + 8, 11));
        for (int i = 0; i <= 8; i++)
        {
            var x = 8 + i * width / 8;
            context.DrawLine(line, new Point(x, 7), new Point(x, 15));
        }
        foreach (var e in _incident.Timeline.Where(e => _incident.Window.Contains(e.At)))
            context.DrawEllipse(Paint(Muted), null, new Point(X(e.At), 11), 4, 4);
        if (_incident.Key is { } key)
        {
            var point = new Point(X(key.At), 11);
            context.DrawEllipse(Paint(White), new Pen(_accent, 2), point, 7, 7);
            context.DrawEllipse(_accent, null, point, 4, 4);
        }
    }
}
