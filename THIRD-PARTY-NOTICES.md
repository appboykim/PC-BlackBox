# Third-Party Notices

`PC-BlackBox.exe` embeds the following unmodified third-party libraries (from `src/PCBlackBox.Standalone/lib`, obtained from nuget.org). Each remains under its own license. The PC-BlackBox terms in the README apply only to PC-BlackBox's own code and do not limit any right granted by these licenses, including modification, reverse engineering for debugging such modifications, and commercial use of the libraries.

Full license texts are in the `licenses` folder and, inside the program, under 설정 (Settings) > 오픈소스 고지 (Open-source notices).

| Library | Version | License | Source |
|---|---|---|---|
| LibreHardwareMonitorLib (x64 / x86 / arm64) | 0.9.6 | MPL-2.0 | https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/v0.9.6 |
| DiskInfoToolkit | 1.1.2 | MPL-2.0 | https://github.com/Blacktempel/DiskInfoToolkit |
| RAMSPDToolkit-NDD | 1.4.2 | MPL-2.0 | https://github.com/Blacktempel/RAMSPDToolkit |
| BlackSharp.Core | 1.0.7 | MPL-2.0 | https://github.com/Blacktempel/BlackSharp |
| HidSharp | 2.6.4 | Apache-2.0 | https://software.seekye.com/hidsharp |
| System.Memory | 4.6.3 | MIT | https://github.com/dotnet/maintenance-packages |
| System.Buffers | 4.6.1 | MIT | https://github.com/dotnet/maintenance-packages |
| System.Numerics.Vectors | 4.6.1 | MIT | https://github.com/dotnet/maintenance-packages |
| System.Runtime.CompilerServices.Unsafe | 6.1.2 | MIT | https://github.com/dotnet/maintenance-packages |

Components contained inside those libraries:

| Component | Contained in | License | Source |
|---|---|---|---|
| PawnIO.Modules (`*.bin`) | LibreHardwareMonitorLib | LGPL-2.1 (text in `LibreHardwareMonitor-THIRD-PARTY-NOTICES.txt`) | https://github.com/namazso/PawnIO.Modules |
| PCI ID database (`pci.ids`) | DiskInfoToolkit | BSD-3-Clause (or GPL-2.0-or-later) | https://pci-ids.ucw.cz/ |
| USB ID database (`usb.ids`) | DiskInfoToolkit | BSD-3-Clause (or GPL-2.0-or-later) | http://www.linux-usb.org/usb-ids.html |

The PawnIO driver itself, which is needed to read CPU temperature, is **not** included. The user installs it separately from https://pawnio.eu/.
