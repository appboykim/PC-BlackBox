# PC-BlackBox

컴퓨터 매장에서 PC에 부하를 걸어 몇 시간 틀어놓고, **다운되는지와 언제 다운됐는지**를 확인하는 무설치 프로그램입니다.

## 사용법

1. `PC-BlackBox.exe`를 실행합니다. 온도를 읽기 위해 관리자 권한을 요청하며, 거부해도 실행됩니다.
2. 부하 단계와 시간을 고르고, 필요하면 고객과 접수번호를 적은 뒤 **[검사 시작]**을 누릅니다.
3. 목표 시간이 지나면 **통과 / 오류 / 중단**이 표시되고 보고서가 저장됩니다.
4. 도중에 PC가 꺼졌다면 다시 켜서 프로그램을 실행합니다. 마지막 기록 시각, 직전 10분 이력, Windows 이벤트를 모아 보고서를 만듭니다.

보고서(`Report_날짜_시간.html`, `.txt`)와 기록은 `내 문서\PC-BlackBox`에 저장됩니다. 화면 위쪽 **[보고서]**로 폴더를 엽니다.

## 부하 단계

| 단계 | CPU | RAM (전체 사용률) | GPU | 용도 |
|---|---|---|---|---|
| 감시만 | 없음 | 없음 | 없음 | 다른 테스트 프로그램과 함께 사용 |
| 약 | 30% | 30% | 없음 | 간헐적 멈춤 확인 |
| 중 (기본) | 60% | 50% | 50% | 출고 검사 |
| 강 | 100% | 80% | 95% | 전원·발열 한계 확인 |

- 수치는 목표값이며 PC에 따라 실제 사용률은 다를 수 있습니다.
- CPU는 계산 결과를, RAM은 쓴 값을 다시 읽어 비교해 오류를 찾습니다. RAM은 Windows용 여유 1.5GB를 남깁니다.
- GPU는 전용 메모리가 가장 큰 그래픽카드 하나에 부하를 겁니다.
- CPU 98°C 또는 GPU 90°C가 5초 이상 이어지면 부하를 멈추고 "중단"으로 끝냅니다. 온도는 [설정]에서 바꿉니다.
- "강"은 CPU 온도를 읽을 수 있을 때만 고를 수 있습니다. 읽지 못하면 과열 중지가 동작하지 않기 때문입니다.

## 판정 기준

- **통과**: 목표 시간을 채웠고 WHEA 치명 오류, GPU 응답 중지(TDR), CPU 계산 오류, RAM 오류가 없음
- **오류**: 위 오류가 하나라도 있음 (검사는 계속 진행)
- **중단**: 사용자 종료, 과열, Windows 종료로 목표 시간을 채우지 못함
- **검사 중 PC 다운**: 검사 중 PC가 비정상 종료되어 재부팅됨. 원인은 이벤트 로그 기반 추정이며, 근거가 없으면 "판단 불가"로 표시

## 온도 측정 범위

| 항목 | 일반 권한 | 관리자 | 관리자 + PawnIO |
|---|:-:|:-:|:-:|
| 사용률, GPU 온도 | ✅ | ✅ | ✅ |
| 디스크 온도 | ❌ | ✅ | ✅ |
| CPU 온도 | ❌ | ❌ | ✅ |

CPU 온도는 커널 드라이버가 있어야 읽을 수 있어 [PawnIO](https://pawnio.eu/)를 검사 PC에 따로 설치해야 합니다. 못 읽은 값은 추정하지 않고 `N/A`로 표시합니다.

## 빌드와 시험

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
powershell -ExecutionPolicy Bypass -File .\tests\run.ps1
```

Windows 내장 `csc.exe`로 빌드하므로 SDK가 필요 없습니다. 실행 환경은 Windows 10 1803 이상(.NET Framework 4.7.2+)입니다. `tests\run.ps1 logic`은 기록·분석만, `load`는 실제 부하를 잠깐 걸어 시험합니다.

| 파일 (`src\PCBlackBox.Standalone`) | 역할 |
|---|---|
| `MainForm.cs`, `FlatControls.cs`, `Settings.cs` | 화면과 검사 진행 |
| `Recorder.cs` | 하트비트 2중 기록과 이력 |
| `LoadEngine.cs`, `GpuLoad.cs` | 부하 생성과 오류 검출 |
| `SystemMonitor.cs`, `Sensors.cs`, `SystemSpecs.cs` | 사용률, 온도, 사양 |
| `CrashAnalysis.cs`, `Report.cs` | 다운 분석과 보고서 |

`src\PCBlackBox.App`, `src\PCBlackBox.Core`는 초기 WPF 시제품으로, 배포하는 EXE에는 쓰이지 않습니다.

## 라이선스

무료로 사용할 수 있으며 상업적 재판매는 금지합니다. 내장 라이브러리의 라이선스는 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)와 프로그램의 [설정] > [오픈소스 고지]에 있습니다. 공식 배포처: https://blog.naver.com/pcpara
