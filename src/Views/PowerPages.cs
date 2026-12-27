using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using System.Xml;
using static StandbyLens.Kit;

namespace StandbyLens;

internal sealed partial class MainWindow
{
    private Control SnapshotTitle(PowerSnapshot snapshot, string title, string description)
    {
        var refresh = Demo ? Token("Example snapshot", Blue, "#E2EBFC") :
            ActionButton("Refresh now", "refresh", () => _ = RefreshPower(), true);
        return Columns("*,Auto", 16, Stack(4, Heading(title, 25), Text(description, 14.5, Muted)),
            Stack(5, refresh, Text(snapshot.At.Show(Zone, "dd MMM  HH:mm:ss") + " " + ZoneLabel, 12.5, Muted)));
    }

    private Control Checks(PowerSnapshot snapshot)
    {
        var heading = SnapshotTitle(snapshot, "Current power checks",
            "These readings describe the laptop when checked. They cannot explain an earlier sound or change the timeline.");
        var list = Stack(6, Label("Read-only commands"));
        var detail = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var buttons = new List<Button>();

        void Select(int index)
        {
            _checkIndex = index;
            for (int i = 0; i < buttons.Count; i++)
            {
                buttons[i].Classes.Set("selected", i == index);
                AutomationProperties.SetName(buttons[i], snapshot.Checks[i].Check.Title + ", " +
                    Status(snapshot.Checks[i].State) + (i == index ? ", selected" : ""));
            }
            var item = snapshot.Checks[index];
            var raw = Named(new TextBox
            {
                Text = item.Output, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                MinHeight = 190, MaxHeight = 380, Background = Paint(Grey), Padding = new Thickness(14), FontSize = 14
            }, "Local powercfg output, excluded from sharing", "output");
            var panel = Stack(13, Columns("*,Auto", 10, Heading(item.Check.Title, 20), StateToken(item.State)),
                Text(item.Check.Help, 15, Muted),
                Stack(3, Label("Windows output"), Text("powercfg " + item.Check.Args + "  ·  " + item.At.Exact(), 13, Muted)),
                raw, Text("Kept on this screen only. Output may include program names, paths and devices. The share preview omits it.", 13, Muted));
            AutomationProperties.SetLiveSetting(panel, AutomationLiveSetting.Polite);
            detail.Content = Surface(panel);
        }

        for (int i = 0; i < snapshot.Checks.Length; i++)
        {
            int index = i;
            var item = snapshot.Checks[index];
            var button = ActionButton(item.Check.Title, "check" + i, () => Select(index));
            button.Content = Columns("*,Auto", 8,
                Stack(2, Heading(item.Check.Title, 14.5), Text(item.Check.Args, 13, Muted)), StateToken(item.State));
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.Padding = new Thickness(12, 10);
            buttons.Add(button);
            list.Children.Add(button);
        }
        Select(_checkIndex);
        list.Children.Add(Rule());
        list.Children.Add(Text(snapshot.Capability, 14, Ink, FontWeight.Medium));
        list.Children.Add(Text("GetPwrCapabilities  ·  hardware support", 12.5, Muted));
        return Stack(18, heading, _compact ? Stack(14, Surface(list), detail) : Columns("1*,1.7*", 16, Surface(list), detail));
    }

    private Control Battery(PowerSnapshot snapshot)
    {
        var live = Stack(10, Label("Current charge"), Heading(snapshot.Percent == null ? "Unknown" : $"{snapshot.Percent}%", 29),
            Text(snapshot.Battery, 15));
        if (snapshot.Percent is { } percent) live.Children.Add(CapacityBar(percent, Teal));
        live.Children.Add(Text("GetSystemPowerStatus  ·  " + snapshot.At.Exact(), 12.5, Muted));
        var history = Stack(10, Label("Standby sessions near the incident"));
        var sessions = _incident?.Sessions.Where(p => p.HasBattery).ToArray() ?? [];
        if (_incident?.Log.State != ReadState.Ready || sessions.Length == 0)
        {
            history.Children.Add(Heading("No comparable readings", 18));
            history.Children.Add(Text("A comparison needs a matched pair of events 506 and 507 with valid charge readings. The current percentage cannot fill a gap.", 14, Muted));
        }
        else
        {
            history.Children.Add(Text("Charge at session boundaries. A session can extend outside the selected window.", 14, Muted));
            foreach (var pair in sessions.Take(8))
            {
                double start = pair.Start.Charge!.Value, end = pair.End.Charge!.Value;
                history.Children.Add(Rule());
                history.Children.Add(Heading($"{start:0.#}%  →  {end:0.#}%     {end - start:+0.0;-0.0;0.0} percentage points", 17));
                history.Children.Add(Text($"Kernel-Power 506  ·  {pair.Start.At.Exact()}\nKernel-Power 507  ·  {pair.End.At.Exact()}", 13, Muted));
                if (pair.ActiveTime != null)
                    history.Children.Add(Text($"Event 507 reports {pair.ActiveTime} active over the whole session. It gives no precise activity time.", 13, Muted));
            }
            if (sessions.Length > 8) history.Children.Add(Text("Showing the first eight sessions. Narrow the window for later readings.", 13, Muted));
        }

        var report = Stack(10, Label(Demo ? "Example battery report" : "Optional battery report"),
            Heading("Full charge vs design capacity", 19));
        if (_imported == null)
        {
            report.Children.Add(Text("Open a local battery report XML file from powercfg. Only the two capacity readings per battery are used. HTML and SleepStudy reports are unsupported.", 14, Muted));
        }
        else
        {
            for (int i = 0; i < _imported.Length; i++)
            {
                var pack = _imported[i];
                var max = Math.Max(pack.Full, pack.Design);
                report.Children.Add(Heading($"Battery {i + 1}  ·  {pack.Ratio:0.#}% of design", 15));
                report.Children.Add(Stack(6, Text($"Full charge    {pack.Full:N0} mWh", 13.5), CapacityBar(100.0 * pack.Full / max, Teal),
                    Text($"Design    {pack.Design:N0} mWh", 13.5), CapacityBar(100.0 * pack.Design / max, "#7389A3")));
            }
            report.Children.Add(Text("A capacity ratio can exceed 100%. This describes a report you chose, without identifying the machine or dating the incident.", 13, Muted));
        }
        if (_importError != null) report.Children.Add(Text(_importError, 14, Amber));
        if (!Demo)
        {
            var choose = ActionButton(_imported == null ? "Open battery XML" : "Choose another XML", "openXml", () => _ = PickBattery());
            if (_imported == null) report.Children.Add(choose);
            else report.Children.Add(Row(8, choose, ActionButton("Clear", "clearXml", () => { _imported = null; _importError = null; Render(); })));
        }
        var left = Stack(14, Surface(live), Surface(history));
        return Stack(18, SnapshotTitle(snapshot, "Battery", "Compare reported charge and capacity separately from the wake evidence."),
            _compact ? Stack(14, left, Surface(report)) : Columns("*,*", 16, left, Surface(report)));
    }

    private async Task PickBattery()
    {
        if (Demo || _closed) return;
        var token = _modeLife.Token;
        try
        {
            var chosen = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose a local powercfg battery report",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Battery report XML") { Patterns = ["*.xml"] }]
            });
            if (chosen.Count == 0 || token.IsCancellationRequested) return;
            using var selected = chosen[0];
            var path = selected.TryGetLocalPath();
            if (path == null || !IsLocalXml(path)) throw new InvalidDataException("Choose a downloaded XML file on a local drive.");
            var packs = await Task.Run(() =>
            {
                using var source = File.OpenRead(path);
                return BatteryReport.Read(source);
            }, token);
            if (token.IsCancellationRequested) return;
            _imported = packs;
            _importError = null;
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            _imported = null;
            _importError = ex switch
            {
                InvalidDataException => ex.Message,
                XmlException => "Unreadable XML. External references, DTDs and malformed reports are rejected.",
                UnauthorizedAccessException => "Windows denied access to that file.",
                _ => "The report could not be opened. Choose a readable local battery XML file."
            };
        }
        if (_tab == Page.Battery && !_closed) Render();
    }

    internal static bool IsLocalXml(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            !path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) return false;
        string? root = Path.GetPathRoot(path);
        if (root == null || new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable)) return false;
        string cursor = root;
        foreach (string part in path[root.Length..].Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            cursor = Path.Combine(cursor, part);
            if ((File.GetAttributes(cursor) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0) return false;
        }
        return true;
    }

    private Control Share(Incident incident)
    {
        string summary = ShareText.Preview(incident, Demo);
        var preview = Named(new TextBox
        {
            Text = summary, AcceptsReturn = true, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            MinHeight = 255, MaxHeight = 415, Padding = new Thickness(16), FontSize = 15, Background = Paint(Grey)
        }, "Exact text that will be copied", "preview");
        var status = Text("Nothing copied yet.", 13, Muted);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        async Task Copy()
        {
            try
            {
                if (Clipboard == null) throw new InvalidOperationException();
                await Clipboard.SetTextAsync(summary);
                status.Text = "Preview copied. Nothing was sent.";
            }
            catch (Exception) { status.Text = "Clipboard unavailable. Select the preview and copy it manually."; }
        }
        return Surface(Stack(15, Label("Privacy"), Heading("Review before copying", 24),
            Text("Only the text below will be copied. Times are relative to the start of your window. Names, paths, devices, raw logs, exact dates and battery data are omitted.", 15, Muted),
            preview, Text("Your clipboard history or sync settings may keep a copy. StandbyLens does not send anything.", 13.5, Muted),
            Row(10, ActionButton("Copy summary", "copy", () => _ = Copy(), true), ActionButton("Back to timeline", "back", () => Go(Page.Timeline))),
            status), 24);
    }
}
