# StandbyLens

**Did the laptop wake up in your bag?** Choose when you heard a sound. StandbyLens lines up Windows power records from that window, shows what each one actually says, and separates earlier events from the laptop’s state right now.

A sound alone cannot establish a resume. StandbyLens can show a recorded return from sleep, a Modern Standby exit, timestamped work inside a standby session, or an inconclusive result. It cannot identify the sound, prove who used the computer or tell whether the screen lit up.

Portable Windows 10/11 x64 desktop app · MIT · runs as the current user · offline

## Download

Get the [portable Windows x64 release candidate](https://github.com/Gigiutis/StandbyLens/releases/tag/v1.0.0-rc.1) from Releases. Extract the ZIP into a new folder and open `StandbyLens.exe`. The release is unsigned; compare the ZIP's SHA-256 with `SHA256SUMS.txt` before extracting. A portable release candidate has been tested in hosted Windows, but physical sleep and battery behavior on real laptops has not been validated.

## Read one incident

1. Open StandbyLens. The initial view reads the last eight hours of selected events from the local **System** channel.
2. Pick a recent interval or enter local start and end times. Press **Check window**. Use UTC for an ambiguous time during a clock change. The start is inclusive and the end is exclusive.
3. Select a record for the provider, event ID, exact UTC time and what it means. **Before** and **After** give context outside your interval. A delayed wake report can show both the reported wake time and the log time.
4. Open **Current checks** separately for available sleep states, active requests, wake timers, wake-enabled devices and the last wake. These readings do not decide the incident. **Battery** shows current charge, available standby boundary readings and optional capacity comparison from a local battery report XML file.
5. **Share preview** shows the exact text before you choose **Copy summary**. Relative minutes and provider/event IDs survive. Wall-clock dates, names, raw records, device details, command output and battery information do not. Windows clipboard history or sync may keep copies.

Choose a **Demo** in the upper right for synthetic examples. Launch with `--demo standby`, `--demo resume` or `--demo unavailable` to start directly in a demo without querying the laptop.

## Build and exercise

Use the .NET 10 SDK pinned in [global.json](global.json). From the source root, run these commands in PowerShell.

```powershell
dotnet restore tests/StandbyLens.Tests.csproj --locked-mode
dotnet build tests/StandbyLens.Tests.csproj -c Release --no-restore
dotnet tests/bin/Release/net10.0/StandbyLens.Tests.dll
dotnet src/bin/Release/net10.0/StandbyLens.dll --self-test
dotnet publish src/StandbyLens.csproj -c Release -r win-x64 --self-contained true --no-restore -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o artifacts/portable
```

The restore step downloads build dependencies. The desktop application requires no network, account or separate .NET installation. The single-file .NET host can extract native libraries to its runtime cache. StandbyLens makes no changes to power plans, registry settings, devices or services. It never asks for elevation. A denied or unsupported source can leave the incident unresolved.

## References

- [Microsoft · Querying Windows events](https://learn.microsoft.com/en-us/windows/win32/wes/querying-for-events)
- [Microsoft · Powercfg command-line options](https://learn.microsoft.com/en-us/windows-hardware/design/device-experiences/powercfg-command-line-options)
- [Microsoft · Modern Standby SleepStudy](https://learn.microsoft.com/en-us/windows-hardware/design/device-experiences/modern-standby-sleepstudy)
- [Microsoft · Modern Standby states](https://learn.microsoft.com/en-us/windows-hardware/design/device-experiences/modern-standby-states)

For a different workflow focused on collecting and redacting diagnostic files, see [Windows 11 Sleep Diagnostics](https://github.com/heylaurens/windows-11-sleep-diagnostics). StandbyLens is an independent timeline viewer.

[MIT license](LICENSE)
