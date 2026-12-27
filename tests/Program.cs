using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StandbyLens;

internal static partial class Tests
{
    private static int _count;
    private static void CheckThat(bool value, string name)
    {
        if (!value) throw new InvalidOperationException("FAILED: " + name);
        Console.WriteLine("PASS  " + name);
        _count++;
    }
    private static void Reject<T>(Action test, string name) where T : Exception
    {
        try { test(); }
        catch (T) { CheckThat(true, name); return; }
        throw new InvalidOperationException("Expected rejection: " + name);
    }

    private static AppBuilder Headless(AppBuilder builder) =>
        builder.UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--smoke", ..]) return Program.Run(args, Headless);
        CheckThat(Program.Main(["--self-test"]) == 0, "application self-test entry point");
        CheckThat(!Options.TryRead(["--demo", "unknown"], out _), "unknown demo cannot fall back to live mode");
        CheckThat(!Options.TryRead(["/requests"], out _), "no arbitrary CLI command forwarding");
        RunCore();
        Headless(Program.Builder()).SetupWithoutStarting();
        Exercises(args is ["--screenshots", var directory] ? directory : null);
        Console.WriteLine($"{_count} checks passed.");
        return 0;
    }

    private static void Pump()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Exercises(string? directory)
    {
        var window = new MainWindow(Mode.Standby);
        window.Show();
        window.Width = 1140;
        window.Height = 820;
        Pump();

        T Get<T>(string id) where T : Control => window.GetVisualDescendants().OfType<T>()
            .Single(c => AutomationProperties.GetAutomationId(c) == id);
        bool Contains(string text) => window.GetVisualDescendants().OfType<TextBlock>()
            .Any(c => c.IsEffectivelyVisible && c.Text?.Contains(text, StringComparison.Ordinal) == true);
        void Click(string id)
        {
            var button = Get<Button>(id);
            var location = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
            window.MouseMove(location);
            window.MouseDown(location, MouseButton.Left);
            window.MouseUp(location, MouseButton.Left);
            window.MouseMove(new Point(1, 1));
            Pump();
        }
        void Capture(string file)
        {
            Pump();
            using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No rendered desktop frame");
            CheckThat(frame.PixelSize.Width >= 700 && frame.PixelSize.Height >= 450, "Skia desktop frame " + file);
            if (directory == null) return;
            Directory.CreateDirectory(directory);
            frame.Save(Path.Combine(directory, file + ".png"));
        }
        CheckThat(window.VerifyRenderedDemo(Mode.Standby) && Contains("21:18:42.5180040 UTC"), "standby demo and exact event time");
        Capture("standby");
        Click("event0");
        CheckThat(Contains("Outside window") && Contains("20:54:00.1520000 UTC"), "select earlier context using a pointer");
        Click("checks");
        CheckThat(Contains("Current power checks") && Contains("powercfg /a"), "current checks tab");
        Click("check4");
        CheckThat(Contains("powercfg /lastwake") && Contains("outside your window"), "last wake has a historical caveat");
        Capture("current");
        Click("battery");
        CheckThat(Contains("percentage points") && Contains("of design"), "battery history and design comparison");
        Capture("battery");
        var clipboard = window.Clipboard!;
        clipboard.SetTextAsync("sentinel").GetAwaiter().GetResult();
        Click("share");
        var text = Get<TextBox>("preview").Text;
        CheckThat(text == ShareText.Preview(Examples.Load(Mode.Standby), true), "share page displays exact expected text");
        CheckThat(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == "sentinel", "preview did not touch the clipboard");
        Capture("share");
        Click("copy");
        CheckThat(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == text, "explicit copy exactly matches preview");
        Click("back");
        CheckThat(window.VerifyRenderedDemo(Mode.Standby), "return to incident");
        var modes = Get<ComboBox>("mode");
        modes.SelectedIndex = (int)Mode.Resume;
        Pump();
        CheckThat(window.VerifyRenderedDemo(Mode.Resume) && Contains("17:43:26.1301280 UTC"), "resume and delayed log time");
        Capture("resume");
        window.Width = 800;
        window.Height = 700;
        Pump();
        CheckThat(window.VerifyRenderedDemo(Mode.Resume), "compact layout keeps finding visible");
        Capture("compact");
        window.Width = 1140;
        window.Height = 820;
        Pump();
        modes.SelectedIndex = (int)Mode.Unavailable;
        Pump();
        CheckThat(window.VerifyRenderedDemo(Mode.Unavailable) && Contains("Access denied"), "unavailable log state");
        Capture("unavailable");
        window.KeyPressQwerty(PhysicalKey.Digit2, RawInputModifiers.Control);
        window.KeyReleaseQwerty(PhysicalKey.Digit2, RawInputModifiers.Control);
        Pump();
        CheckThat(Contains("Current power checks") && Contains("Access denied"), "keyboard navigation and independent command denials");
        if (!OperatingSystem.IsWindows())
        {
            modes.SelectedIndex = 0;
            Pump();
            Capture("unsupported");
            CheckThat(Contains("This system cannot supply") && !Contains("SYNTHETIC DEMO"), "no invented events on unsupported host");
            Get<TextBox>("start").Text = "invalid";
            Pump();
            CheckThat(!Get<Button>("share").IsEnabled, "editing prevents stale sharing");
            Click("analyze");
            CheckThat(Contains("needs a date"), "invalid local time feedback");
        }
        window.Close();
    }
}
