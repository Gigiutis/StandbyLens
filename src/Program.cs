using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace StandbyLens;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--self-test"]) return Examples.Verify() ? 0 : 1;
        if (!OperatingSystem.IsWindows()) return 3;
        return Run(args, builder => builder.UseWin32().With(new Win32PlatformOptions
        {
            RenderingMode = [Win32RenderingMode.Software]
        }));
    }

    internal static AppBuilder Builder() => AppBuilder.Configure<App>().WithInterFont().UseSkia();

    internal static int Run(string[] args, Func<AppBuilder, AppBuilder> platform)
    {
        if (!Options.TryRead(args, out var options)) return 2;
        App.Options = options;
        return platform(Builder()).StartWithClassicDesktopLifetime(args);
    }
}

internal sealed record Options(Mode Mode, bool Smoke)
{
    internal static bool TryRead(string[] args, out Options options)
    {
        bool smoke = args.Length > 0 && args[0] == "--smoke";
        var rest = smoke ? args[1..] : args;
        var mode = rest switch
        {
            [] => smoke ? Mode.Standby : Mode.Laptop,
            ["--demo"] or ["--demo", "standby"] => Mode.Standby,
            ["--demo", "resume"] => Mode.Resume,
            ["--demo", "unavailable"] => Mode.Unavailable,
            _ => (Mode)(-1)
        };
        options = new(mode, smoke);
        return Enum.IsDefined(mode);
    }
}

public sealed partial class App : Application
{
    internal static Options Options { get; set; } = new(Mode.Laptop, false);

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow(Options.Mode);
            desktop.MainWindow = window;
            if (Options.Smoke)
            {
                // Check a real window after the dispatcher has processed layout.
                window.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
                {
                    bool ok = window.IsVisible && window.Bounds.Width > 0 && window.VerifyRenderedDemo(Options.Mode);
                    desktop.Shutdown(ok ? 0 : 10);
                }, DispatcherPriority.Background);
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
