# Third-Party Notices

`PC-BlackBox.exe` embeds the following unmodified third-party libraries (from `src/PCBlackBox.Standalone/lib`, obtained from nuget.org). Each remains under its own license; the PC-BlackBox license terms in README.md apply only to PC-BlackBox's own code.

| Library | Version | License | Source |
|---|---|---|---|
| LibreHardwareMonitorLib (x64 / x86 / arm64) | 0.9.6 | MPL-2.0 | https://github.com/LibreHardwareMonitor/LibreHardwareMonitor |
| DiskInfoToolkit | 1.1.2 | MPL-2.0 | https://github.com/Blacktempel/DiskInfoToolkit |
| RAMSPDToolkit-NDD | 1.4.2 | MPL-2.0 | https://github.com/Blacktempel/RAMSPDToolkit |
| BlackSharp.Core | 1.0.7 | MPL-2.0 | https://github.com/Blacktempel/BlackSharp |
| HidSharp | 2.6.4 | Apache-2.0 (see `lib/HidSharp.LICENSE.txt`) | https://software.seekye.com/hidsharp |
| System.Memory | 4.6.3 | MIT | https://github.com/dotnet/maintenance-packages |
| System.Buffers | 4.6.1 | MIT | https://github.com/dotnet/maintenance-packages |
| System.Numerics.Vectors | 4.6.1 | MIT | https://github.com/dotnet/maintenance-packages |
| System.Runtime.CompilerServices.Unsafe | 6.1.2 | MIT | https://github.com/dotnet/maintenance-packages |

The MPL-2.0 licensed libraries are used unmodified; their source code is available at the URLs above. MPL-2.0 text: https://www.mozilla.org/MPL/2.0/

The PawnIO driver used by LibreHardwareMonitor for CPU sensors is **not** included; it is installed separately by the user (https://pawnio.eu/).
