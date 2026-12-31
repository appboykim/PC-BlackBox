# PC-BlackBox User Guide

[한국어](사용설명서.md) | **English**

The interface is in Korean. This guide gives each label with its translation.

## 1. Running a test

1. Run `PC-BlackBox.exe`. It asks for administrator rights so it can read temperatures. If you decline, it still runs, but CPU and disk temperatures are not shown.
2. Choose a load level (**부하**) and a duration (**시간**). For a first test, use 중 (medium) and 4시간 (4 hours).
3. If you like, enter a customer (**고객**) and ticket number (**접수번호**). They appear in the report.
4. Click **[검사 시작]** (Start test). Sleep and screen-off are blocked during the test.
5. When the time is up, the result is shown and a report is saved. To finish early, click **[검사 종료]** (End test).

Enter your shop name once in **[설정]** (Settings).

![Passed test](images/pass.png)

### Labels

| Korean | English |
|---|---|
| 항상 위 / 보고서 / 설정 | Always on top / Open reports folder / Settings |
| 진행 시간 / 목표 / 종료 예정 | Elapsed time / Target / Expected finish |
| 정상 작동 중 / 오류 감지 | Running normally / Error detected |
| CPU, GPU, RAM, 디스크 사용률 | CPU, GPU, RAM, disk usage |
| 온도 / 최고 | Temperature / Highest |
| 감시만 / 약 / 중 / 강 | Watch only / Low / Medium / High |
| 검사 시작 / 검사 종료 / 다시 검사 | Start test / End test / Test again |

## 2. Load levels

| Level | CPU | RAM (total usage) | GPU | Use it for |
|---|---|---|---|---|
| 감시만 (watch only) | None | None | None | Running alongside OCCT, 3DMark or similar |
| 약 (low) | 30% | 30% | None | Freezes during light use |
| 중 (medium) | 60% | 50% | 50% | Normal pre-delivery test |
| 강 (high) | 100% | 80% | 95% | Finding power and cooling limits |

- These are targets, so actual usage varies slightly between PCs.
- The RAM test leaves 1.5 GB for Windows.
- With several graphics cards, only the one with the most dedicated memory is loaded.
- Disks are not loaded.
- 강 (high) can be selected only when the CPU temperature can be read. See [CPU temperature](#4-cpu-temperature).

## 3. Reading the result

| Result | Meaning |
|---|---|
| 통과 (Passed) | The target time was reached with none of the errors below |
| 오류 발견 (Errors found) | At least one fatal WHEA error, GPU timeout, CPU calculation error or RAM error |
| 과열로 중단 (Stopped: overheating) | The limit (default CPU 98°C, GPU 90°C) was reached for 5 seconds or more. Change it in Settings |
| 검사 중단 (Stopped) | You ended the test, or Windows shut down |
| 검사 중 PC 다운 (PC went down) | The PC shut down abnormally during the test |
| 검사 프로그램만 중단됨 (Only the program stopped) | The program closed mid-test, but nothing shows that the PC went down |

A pass means no problem appeared at that load for that time. It does not guarantee that the PC has no faults.

### If the PC goes down

1. Turn the PC back on and run PC-BlackBox, before other work if possible.
2. It analyzes the records and creates a report automatically.
3. Click **[보고서]** to open the folder, then open `Report_date_time.html`.

The cause in the report is an **estimate** based on Windows events. Events alone cannot tell a power cut, a reset and a complete freeze apart.

## 4. CPU temperature

| Item | Standard user | Administrator | Administrator + PawnIO |
|---|:-:|:-:|:-:|
| Usage, GPU temperature | ✅ | ✅ | ✅ |
| Disk temperature | ❌ | ✅ | ✅ |
| CPU temperature | ❌ | ❌ | ✅ |

Reading the CPU temperature needs a kernel driver. Install [PawnIO](https://pawnio.eu/) on the PC being tested, then restart PC-BlackBox. Some CPUs and graphics cards may not be supported.

## 5. Saved files

Everything is in `Documents\PC-BlackBox`.

| File | Contents |
|---|---|
| `Report_date_time.html` | Report for printing or saving as PDF |
| `Report_date_time.txt` | Report for sending by messenger |
| `pulse_a.txt`, `pulse_b.txt` | Latest state, written in turn every 0.5 seconds |
| `history_a.csv`, `history_b.csv` | At least the last 10 minutes of history |
| `settings.txt` | Settings |
| `ErrorLog.txt`, `SensorError.txt` | Created only if the program has an error |

Do not delete the `pulse` or `history` files during a test, or the crash record will be lost.

## 6. Troubleshooting

- **SmartScreen shows a warning.** The file is not code-signed. In PowerShell, run `Get-FileHash .\PC-BlackBox.exe` and compare the result with the SHA-256 value in the release notes.
- **강 (high) cannot be selected.** Check that you are running as administrator and that PawnIO is installed.
- **"기록 저장 실패" (Could not save records) appears.** Check free disk space and write access to your Documents folder. If the PC goes down in this state, there will be no record.
- **The program does not open twice.** This is intended. Only one copy runs, so records cannot get mixed up.
- **The GPU is not loaded.** Install the graphics driver. The report gives the reason under "GPU 부하".

## 7. Removing it

Delete the program file and the `Documents\PC-BlackBox` folder. If you installed PawnIO, remove it separately from the Windows list of installed apps.
