using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace StandbyLens;

internal sealed record Check(string Title, string Args, string Help)
{
    public static readonly Check[] All =
    [
        new("Available sleep states", "/a",
            "Look in the available list for Standby (S0 Low Power Idle), also called Modern Standby. S3 is conventional sleep."),
        new("Sleep blockers", "/requests",
            "An app or driver can ask Windows to stay awake. A request now cannot explain an earlier incident."),
        new("Wake timers", "/waketimers",
            "A scheduled timer may wake a sleeping laptop. This list cannot tell you which timers fired earlier."),
        new("Wake-enabled devices", "/devicequery wake_armed",
            "These devices are currently allowed to wake the laptop. Permission does not mean a device caused a wake."),
        new("Last wake", "/lastwake",
            "The last transition Windows remembers may fall outside your window. A zero count does not rule out a resume.")
    ];
}

internal sealed record CheckResult(Check Check, ReadState State, string Output, DateTimeOffset At);
internal sealed record PowerSnapshot(DateTimeOffset At, string Battery, int? Percent, string Capability, CheckResult[] Checks)
{
    public static async Task<PowerSnapshot> Capture(CancellationToken token)
    {
        var at = DateTimeOffset.UtcNow;
        if (!OperatingSystem.IsWindows())
            return new(at, "Battery unavailable", null, "Requires Windows", Check.All.Select(c =>
                new CheckResult(c, ReadState.Unsupported, "powercfg requires Windows.", at)).ToArray());
        var battery = Native.Power();
        var capabilities = Native.Capability();
        var pending = new List<Task<CheckResult>>();
        foreach (var check in Check.All) pending.Add(PowerCfg.Read(check, token));
        var checks = await Task.WhenAll(pending);
        return new(at, battery.Label, battery.Percent, capabilities, checks);
    }
}

internal static class Native
{
    // Windows 10 winnt.h SYSTEM_POWER_CAPABILITIES. BOOLEAN is one byte.
    [StructLayout(LayoutKind.Explicit, Size = 76)]
    private struct Caps
    {
        [FieldOffset(5)] public byte SystemS3;
        [FieldOffset(20)] public byte AoAc;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte Ac, Flags, Percent, Saver;
        public uint SecondsLeft, FullLife;
    }
    [DllImport("powrprof.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern byte GetPwrCapabilities(out Caps capabilities);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    internal static extern uint GetOEMCP();

    internal static string Capability()
    {
        try
        {
            if (GetPwrCapabilities(out var caps) == 0) return "Sleep capability unavailable";
            return caps.AoAc != 0 ? "Modern Standby capable (S0)" :
                caps.SystemS3 != 0 ? "S3 capable · Modern Standby unsupported" : "No S0 or S3 capability reported";
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return "Sleep capability unavailable"; }
    }

    internal static (string Label, int? Percent) Power() => GetSystemPowerStatus(out var p)
        ? Describe(p.Ac, p.Flags, p.Percent, p.Saver) : ("Battery unavailable", null);

    internal static (string Label, int? Percent) Describe(byte ac, byte flags, byte percent, byte saver)
    {
        if (flags != 255 && (flags & 128) != 0) return ("No system battery detected", null);
        var parts = new List<string> { ac switch { 1 => "Plugged in", 0 => "On battery", _ => "Power source unknown" } };
        if (flags != 255 && (flags & 8) != 0) parts.Add("Charging");
        if (saver == 1) parts.Add("Battery saver on");
        if (percent > 100) parts.Add("Charge unknown");
        return (string.Join(" · ", parts), percent <= 100 ? percent : null);
    }
}

internal static class PowerCfg
{
    internal static ProcessStartInfo StartInfo(Check check, string directory)
    {
        if (!Check.All.Contains(check)) throw new ArgumentException("Unknown power check.");
        var start = new ProcessStartInfo(Path.Combine(directory, "powercfg.exe"))
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
            RedirectStandardError = true, WorkingDirectory = directory
        };
        foreach (string part in check.Args.Split(' ')) start.ArgumentList.Add(part);
        return start;
    }

    [SupportedOSPlatform("windows")]
    public static async Task<CheckResult> Read(Check check, CancellationToken token)
    {
        var at = DateTimeOffset.UtcNow;
        var start = StartInfo(check, Environment.SystemDirectory);
        using var process = new Process { StartInfo = start };
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            token.ThrowIfCancellationRequested();
            if (!process.Start()) return new(check, ReadState.Failed, "Windows could not start powercfg.", at);
            using var cancel = limit.Token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(); }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
            });
            var stdout = Drain(process.StandardOutput.BaseStream, limit.Token);
            var stderr = Drain(process.StandardError.BaseStream, limit.Token);
            await process.WaitForExitAsync(limit.Token);
            await Task.WhenAll(stdout, stderr);
            limit.Token.ThrowIfCancellationRequested();
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var encoding = Encoding.GetEncoding((int)Native.GetOEMCP());
            var output = string.Join(Environment.NewLine, new[] { Decode(await stdout, encoding), Decode(await stderr, encoding) }
                .Where(s => !string.IsNullOrWhiteSpace(s)));
            return Interpret(check, process.ExitCode, output, at);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new(check, ReadState.Timeout, "No reply within eight seconds. You can refresh this snapshot.", at);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 5 or 740)
        {
            return new(check, ReadState.Denied, "Windows denied this check. No elevation was requested.", at);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 2 or 3)
        {
            return new(check, ReadState.Unsupported, "powercfg.exe was not found in the Windows system folder.", at);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new(check, ReadState.Failed, $"Power check failed (0x{ex.HResult:X8}).", at);
        }
    }

    internal static CheckResult Interpret(Check check, int code, string output, DateTimeOffset at)
    {
        if (code != 0)
        {
            var state = code switch { 5 or 740 => ReadState.Denied, 50 => ReadState.Unsupported, _ => ReadState.Failed };
            return new(check, state, $"Windows returned exit code {code}. Access or hardware support may be limited.\n{output}".Trim(), at);
        }
        return new(check, ReadState.Ready, string.IsNullOrWhiteSpace(output)
            ? "Windows returned no text. This is not proof of an empty list." : output, at);
    }

    private const int Limit = 65536;
    internal static async Task<byte[]> Drain(Stream input, CancellationToken token)
    {
        using var data = new MemoryStream();
        var buffer = new byte[4096];
        int read;
        while ((read = await input.ReadAsync(buffer, token)) > 0)
        {
            // Keep draining both pipes even at the limit so powercfg cannot block on a full pipe.
            data.Write(buffer, 0, Math.Min(read, Limit + 1 - (int)data.Length));
        }
        return data.ToArray();
    }

    internal static string Decode(byte[] data, Encoding oem)
    {
        var bytes = data.AsSpan(0, Math.Min(data.Length, Limit));
        string text;
        if (bytes.StartsWith(Encoding.Unicode.Preamble)) text = Encoding.Unicode.GetString(bytes[2..]);
        else if (bytes.StartsWith(Encoding.UTF8.Preamble)) text = Encoding.UTF8.GetString(bytes[3..]);
        else if (bytes.Length >= 6 && bytes[1] == 0 && bytes[3] == 0 && bytes[5] == 0) text = Encoding.Unicode.GetString(bytes);
        else text = oem.GetString(bytes);
        return text.Trim().Replace("\0", "") + (data.Length > Limit ? "\n[Output shortened at 64 KiB]" : "");
    }
}
