# PC-BlackBox

[한국어](README.md) | **English**

A portable Windows program that puts a PC under load for a few hours and records **whether it goes down, and when**. It was made for computer shops: checking new builds before delivery and confirming repairs.

![Test in progress](docs/images/running.png)

> The program's interface and reports are in Korean only. The [user guide](docs/user-guide.en.md) translates every label.

## Download

Get `PC-BlackBox.exe` from [Releases](https://github.com/appboykim/PC-BlackBox/releases/latest) and run it. There is nothing to install.

- Windows 10 version 1803 or later, or Windows 11 (needs .NET Framework 4.7.2 or later, which Windows includes)
- The file is not code-signed, so SmartScreen may warn you the first time. You can check the file against the SHA-256 value in the release notes.

> **Caution:** A load test works the CPU, RAM and graphics card hard for a long time, and an unstable PC may shut down during the test. Save your work and back up important data first.

## Features

- Four load levels (watch only, low, medium, high) and four durations (1, 2, 4 or 8 hours)
- Detects CPU calculation errors, RAM errors, WHEA hardware errors and GPU timeouts
- Stops the load automatically if overheating continues
- If the PC goes down mid-test, the next launch builds a report from the last recorded time, the final 10 minutes of history and Windows events
- HTML and TXT reports with shop name, customer and ticket number
- Values that cannot be read are shown as `N/A`, never estimated

See the **[user guide](docs/user-guide.en.md)** for instructions, result definitions and troubleshooting.

## Privacy

The program sends nothing over the internet. Records and reports are saved only in `Documents\PC-BlackBox`. Reports contain the PC's specifications and any customer details you typed, so check them before sharing.

## Build and test

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
powershell -ExecutionPolicy Bypass -File .\tests\run.ps1
```

The build uses the `csc.exe` that ships with Windows, so no SDK is needed. The tests take about a minute and apply a short load. To test only the logic, run `tests\run.ps1 logic`.

| File (`src/PCBlackBox.Standalone`) | Purpose |
|---|---|
| `MainForm.cs`, `FlatControls.cs`, `Settings.cs` | Interface and test flow |
| `Recorder.cs` | Alternating heartbeat files and history |
| `LoadEngine.cs`, `GpuLoad.cs` | Load generation and error detection |
| `SystemMonitor.cs`, `Sensors.cs`, `SystemSpecs.cs` | Usage, temperatures, specifications |
| `CrashAnalysis.cs`, `Report.cs` | Crash analysis and reports |

`src/PCBlackBox.App`, `src/PCBlackBox.Core` and `preview` are early prototypes and are not part of the released EXE.

## Terms

Free for anyone to use. Commercial resale is prohibited. The source is public, but it is not released under an open-source license. Provided without warranty. The embedded open-source libraries keep their own licenses ([THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)).

Official blog (Korean): https://blog.naver.com/pcpara
