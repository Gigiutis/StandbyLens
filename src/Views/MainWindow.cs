using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using static StandbyLens.Kit;

namespace StandbyLens;

internal sealed partial class MainWindow : Window
{
    internal enum Page { Timeline, Checks, Battery, Share }

    private readonly ComboBox _modes;
    private readonly Button[] _tabs;
    private readonly Button _share;
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    private readonly StackPanel _body = Stack(18);
    private readonly ComboBox _zone = Choices("Time zone for the incident", "zone", ["Local", "UTC"], 0);
    private readonly ComboBox _preset = Choices("Window length", "preset", ["Last 2 hours", "Last 8 hours", "Last 24 hours", "Last 3 days", "Custom"], 1);
    private readonly TextBox _start = Named(new TextBox(), "Start, inclusive, year-month-day hour:minute:second", "start");
    private readonly TextBox _end = Named(new TextBox(), "End, exclusive, year-month-day hour:minute:second", "end");
    private readonly TextBlock _error = Text("", 13, Amber, FontWeight.Medium);
    private readonly Button _analyze;
    private readonly StackPanel _controls;
    private readonly ContentControl _page = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly ContentControl _header = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Image _mark;
    private CancellationTokenSource _modeLife = new();
    private CancellationTokenSource? _reading;
    private bool _editing, _dirty, _readingChecks, _closed, _compact;
    private Mode _mode;
    private Page _tab;
    private int _checkIndex, _rowLimit = 40;
    private BatteryPack[]? _imported;
    private string? _importError;
    private Evidence? _selected;
    private PowerSnapshot? _power;
    private Incident? _incident;

    private bool Demo => _mode != Mode.Laptop;
    private TimeZoneInfo Zone => Demo || _zone.SelectedIndex == 1 ? TimeZoneInfo.Utc : TimeZoneInfo.Local;
    private string ZoneLabel => Zone.Equals(TimeZoneInfo.Utc) ? "UTC" : "local time";

    public MainWindow(Mode mode)
    {
        Title = "StandbyLens";
        Width = 1140;
        Height = 820;
        MinWidth = 720;
        MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        using var icon = AssetLoader.Open(new Uri("avares://StandbyLens/Views/logo.png"));
        var logo = new Bitmap(icon);
        _mark = new Image { Width = 34, Height = 34, Source = logo };
        Icon = new WindowIcon(logo);

        _tabs = [
            ActionButton("Timeline", "timeline", () => Go(Page.Timeline)),
            ActionButton("Current checks", "checks", () => Go(Page.Checks)),
            ActionButton("Battery", "battery", () => Go(Page.Battery))
        ];
        foreach (var button in _tabs) button.Classes.Add("nav");
        _modes = Choices("Data source. Demos use synthetic records.", "mode", Examples.Choices, (int)mode);
        _modes.Width = 185;
        _share = ActionButton("Share preview", "share", () => Go(Page.Share));
        _share.Content = Row(8, Symbol("M8 8H5V21H19V8H16 M12 14V2 M7 7L12 2 17 7", Ink, 17), Heading("Share preview", 13.5));
        _analyze = ActionButton("Check window", "analyze", () => _ = AnalyzeAsync(), true);

        _start.Watermark = _end.Watermark = "YYYY-MM-DD HH:MM";
        _start.MaxLength = _end.MaxLength = 19;
        _error.IsVisible = false;
        AutomationProperties.SetLiveSetting(_error, AutomationLiveSetting.Polite);
        _controls = Stack(8, new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch }, _error);
        _body.Children.Add(_controls);
        _body.Children.Add(_page);
        _body.Margin = new Thickness(28, 20, 28, 26);
        _body.MaxWidth = 1340;
        _scroll.Content = _body;
        var outer = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(_scroll, 1);
        outer.Children.Add(_header);
        outer.Children.Add(_scroll);
        Content = outer;
        BuildChrome();

        _modes.SelectionChanged += (_, _) => { if (_modes.SelectedIndex >= 0) Switch((Mode)_modes.SelectedIndex); };
        _preset.SelectionChanged += (_, _) =>
        {
            if (_editing || Demo || _preset.SelectedIndex < 0) return;
            if (_preset.SelectedIndex == 4) { _start.Focus(); return; }
            _ = AnalyzeAsync();
        };
        _zone.SelectionChanged += (_, _) =>
        {
            if (Demo || _editing || _incident == null) return;
            if (!_dirty) Fill(_incident.Window);
            Render();
        };
        void Edited(object? sender, TextChangingEventArgs e)
        {
            if (_editing || Demo) return;
            _editing = true;
            _preset.SelectedIndex = 4;
            _editing = false;
            _dirty = true;
            _share.IsEnabled = false;
            Warning("Times changed. Check the window to update the result below.");
        }
        _start.TextChanging += Edited;
        _end.TextChanging += Edited;
        SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Width < 990;
            if (_compact == compact || e.NewSize.Width <= 0) return;
            _compact = compact;
            BuildChrome();
            Render();
        };
        Opened += (_, _) =>
        {
            if (Screens.ScreenFromWindow(this) is { } screen)
            {
                double maxWidth = screen.WorkingArea.Width / screen.Scaling - 24;
                double maxHeight = screen.WorkingArea.Height / screen.Scaling - 54;
                if (Width > maxWidth || Height > maxHeight) WindowState = WindowState.Maximized;
            }
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _reading?.Cancel();
            _modeLife.Cancel();
            _modeLife.Dispose();
            logo.Dispose();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && _tab == Page.Share) { Go(Page.Timeline); e.Handled = true; return; }
            if (e.KeyModifiers != KeyModifiers.Control) return;
            switch (e.Key)
            {
                case Key.D1: Go(Page.Timeline); break;
                case Key.D2: Go(Page.Checks); break;
                case Key.D3: Go(Page.Battery); break;
                case Key.P when _share.IsEnabled: Go(Page.Share); break;
                case Key.Enter when !Demo && _tab == Page.Timeline && _analyze.IsEnabled: _ = AnalyzeAsync(); break;
                default: return;
            }
            e.Handled = true;
        };
        Switch(mode);
    }

    private void BuildChrome()
    {
        // Detach controls before reflow so keyboard and automation identities survive a resize.
        foreach (Control c in new Control[] { _mark, _modes, _share, _start, _end, _zone, _preset, _analyze }.Concat(_tabs))
        {
            if (c.Parent is Panel parent) parent.Children.Remove(c);
            Grid.SetColumn(c, 0);
        }
        var brand = Row(10, _mark, Heading("StandbyLens", 19));
        var nav = Row(2, _tabs);
        nav.Height = _compact ? 42 : 68;
        var right = Row(12, _modes, _share);
        Control top = _compact ? Stack(4, Columns("*,Auto", 10, brand, right), nav) :
            Columns("Auto,*,Auto", 30, brand, nav, right);
        _header.Content = new Border
        {
            Background = Paint(White), BorderBrush = Paint(Line), BorderThickness = new Thickness(0, 0, 0, 1),
            Child = top, Padding = new Thickness(28, _compact ? 12 : 0, 28, 0)
        };
        var controls = (ContentControl)_controls.Children[0];
        var start = Stack(5, Heading("From", 13, Muted), _start);
        var end = Stack(5, Heading("Until", 13, Muted), _end);
        var preset = Stack(5, Heading("Incident window", 13, Muted), _preset);
        var zone = Stack(5, Heading("Time zone", 13, Muted), _zone);
        _analyze.VerticalAlignment = VerticalAlignment.Bottom;
        controls.Content = _compact ?
            Stack(10, Columns("*,*,Auto", 12, preset, zone, _analyze), Columns("*,*", 12, start, end)) :
            Columns("1.05*,1.5*,1.5*,0.75*,Auto", 13, preset, start, end, zone, _analyze);
    }

    private void Warning(string? message)
    {
        _error.Text = message;
        _error.IsVisible = !string.IsNullOrEmpty(message);
    }

    private void Switch(Mode mode)
    {
        _reading?.Cancel();
        _modeLife.Cancel();
        _modeLife.Dispose();
        _modeLife = new();
        _mode = mode;
        _checkIndex = 0;
        _rowLimit = 40;
        _power = null;
        _incident = null;
        _selected = null;
        _imported = null;
        _importError = null;
        _dirty = _readingChecks = false;
        _tab = Page.Timeline;
        _scroll.ScrollToHome();
        Warning(null);
        if (Demo)
        {
            _incident = Examples.Load(mode);
            _selected = _incident.Key;
            _power = Examples.Snapshot(mode, _incident.Window);
            using var source = Examples.File("battery");
            _imported = BatteryReport.Read(source);
            Render();
        }
        else
        {
            _editing = true;
            _preset.SelectedIndex = 1;
            _editing = false;
            _ = AnalyzeAsync();
        }
    }

    private void Fill(TimeWindow range)
    {
        _editing = true;
        _start.Text = range.Start.Input(Zone);
        _end.Text = range.End.Input(Zone);
        _editing = false;
    }

    private async Task AnalyzeAsync()
    {
        if (Demo || _closed) return;
        var now = DateTimeOffset.UtcNow;
        TimeWindow window;
        if (_preset.SelectedIndex is >= 0 and < 4)
        {
            window = TimeWindow.Recent(new[] { 2, 8, 24, 72 }[_preset.SelectedIndex], now);
            Fill(window);
        }
        else
        {
            var result = TimeWindow.Parse(_start.Text, _end.Text, Zone, now);
            if (result.Error != null) { Warning(result.Error); return; }
            window = result.Range;
        }
        _reading?.Cancel();
        using var read = CancellationTokenSource.CreateLinkedTokenSource(_modeLife.Token);
        _reading = read;
        _incident = null;
        _selected = null;
        _rowLimit = 40;
        _dirty = false;
        _controls.IsEnabled = false;
        Warning(null);
        Render();
        try
        {
            var log = await SystemLog.ReadAsync(window, read.Token);
            if (read.IsCancellationRequested || _closed) return;
            _incident = Incident.Analyze(window, log);
            _selected = _incident.Key ?? _incident.Timeline.FirstOrDefault();
        }
        catch (OperationCanceledException) when (read.IsCancellationRequested) { }
        finally
        {
            if (_reading == read)
            {
                _reading = null;
                _controls.IsEnabled = true;
                if (!_closed) Render();
            }
        }
    }

    private void Go(Page page)
    {
        if (page == Page.Share && (_incident == null || _dirty)) return;
        _tab = page;
        _scroll.ScrollToHome();
        if (page is Page.Checks or Page.Battery && _power == null && !_readingChecks) _ = RefreshPower();
        else Render();
    }

    private async Task RefreshPower()
    {
        if (Demo || _readingChecks || _closed) return;
        var token = _modeLife.Token;
        _readingChecks = true;
        Render();
        try
        {
            var result = await Task.Run(() => PowerSnapshot.Capture(token), token);
            if (!token.IsCancellationRequested) _power = result;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (!token.IsCancellationRequested && !_closed)
            {
                _readingChecks = false;
                if (_tab is Page.Checks or Page.Battery) Render();
            }
        }
    }

    private void Render()
    {
        _controls.IsVisible = !Demo && _tab == Page.Timeline;
        _share.IsEnabled = _incident != null && !_dirty;
        _share.Classes.Set("selected", _tab == Page.Share);
        for (int i = 0; i < _tabs.Length; i++)
        {
            _tabs[i].Classes.Set("active", (Page)i == _tab);
            AutomationProperties.SetName(_tabs[i], _tabs[i].Content + ((Page)i == _tab ? ", selected" : ""));
        }
        Control content = _tab switch
        {
            Page.Timeline => _incident == null ? Loading("Reading Windows System events…") : Timeline(_incident),
            Page.Checks => _readingChecks || _power == null ? Loading("Checking power and battery status…") : Checks(_power),
            Page.Battery => _readingChecks || _power == null ? Loading("Reading local battery information…") : Battery(_power),
            _ => Share(_incident!)
        };
        if (Demo && _incident != null)
        {
            var r = _incident.Window;
            var banner = Columns("Auto,*,Auto", 12, Token("SYNTHETIC DEMO", Blue, "#E2EBFC"),
                Text("Only example data is shown.", 13, Muted),
                Heading($"{r.Start.Show(Zone, "dd MMM yyyy  ·  HH:mm")} – {r.End.Show(Zone, "HH:mm")} UTC", 13, Muted));
            content = Stack(16, banner, content);
        }
        _page.Content = content;
    }

    private static Control Loading(string title) => Surface(Stack(12, Heading(title, 16),
        new ProgressBar { IsIndeterminate = true, Height = 4 }));

    internal bool VerifyRenderedDemo(Mode mode)
    {
        var expected = mode switch
        {
            Mode.Resume => Finding.Resume, Mode.Standby => Finding.StandbyActivity,
            Mode.Unavailable => Finding.Inconclusive, _ => (Finding)(-1)
        };
        return Demo && _mode == mode && _incident?.Finding == expected && _share.IsEnabled &&
            this.GetVisualDescendants().OfType<TextBlock>().Any(t =>
                t.IsEffectivelyVisible && t.Bounds.Width > 0 && t.Text == _incident.Title);
    }
}
