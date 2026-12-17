# Tahoe Bar

Tahoe Bar is a native WPF menu bar for Windows 10 and 11. Download **TahoeBar-Setup-x64.exe** from [GitHub Releases](https://github.com/devtanush/tahoe-bar/releases/latest), run Setup, and open **Tahoe Bar** from Start. The installer includes Veil and the .NET desktop runtime.

## Controls

- **Play/Pause** starts, pauses, and resumes the countdown with one button.
- **Restart** returns to the configured duration and leaves the countdown paused.
- Click the countdown to edit the minutes in place. Press **Enter** to save or **Esc** to cancel. You can enter whole minutes or a duration in `MM:SS` format.
- Right-click anywhere on the bar for **Edit timer duration**, **Start with Windows**, and **Exit Tahoe Bar**.

The initial duration is 25 minutes. Enter a value from `00:01` to `99:59` to change it. Saving a new duration resets the timer and leaves it paused. Every monitor shows the same countdown. The clock always uses 12-hour time with AM or PM. The time zone, weekday, and date follow Windows.

Startup is off by default. Move the executable to its permanent location before enabling startup because Windows records the full executable path. The bar reserves the top of each display through Windows AppBars. It yields when Windows announces an exclusive full-screen app.

## Veil annotations

Click the pen next to the timer to enter or leave Veil’s drawing mode. The pen lights up while drawing mode is active. Tahoe Bar uses your running Veil session when available. Keep the companion `Veil.exe` beside `TahoeBar.exe` so the bar can start Veil when it’s closed.

## Daily quotas

Hold **Maths** or **Science** for one second to record that subject’s quota as done. A tap leaves it unchanged. The button stays green until **5:00 AM local time**. Completions between midnight and 4:59 AM count toward the previous day. The dated records stay on this PC in `%LOCALAPPDATA%\TahoeBar\DailyQuotas`.

## Build

Use a Windows .NET SDK that supports .NET 8:

```powershell
dotnet publish MenuBar.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o release
```

For an interactive desktop smoke test, publish a separate output with `-p:DesktopSmokeTest=true` and run it after exiting any other instance of Tahoe Bar. It opens a temporary test window and writes `verification.txt` and a bar preview beside the test executable before exiting. The normal release excludes the test code.

To compile the installer, publish the companion from [Veil’s integration branch](https://github.com/devtanush/veil-on-screen-draw/tree/codex/tahoe-bar-integration) and place its self-contained `Veil.exe` next to `TahoeBar.exe` in `release`. Run Inno Setup's `ISCC.exe installer\TahoeBar.iss`. Supply `/DPackagesRoot=<path>` or `/DRuntimeVersion=<version>` if you published with a different NuGet cache or runtime patch.
