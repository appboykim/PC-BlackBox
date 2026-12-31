# PC-BlackBox

**한국어** | [English](README.en.md)

PC에 부하를 걸어 몇 시간 틀어놓고, **다운되는지와 언제 다운됐는지**를 확인하는 무설치 Windows 프로그램입니다. 컴퓨터 매장의 출고 검사와 수리 후 확인용으로 만들었습니다.

![검사 진행 화면](docs/images/running.png)

## 내려받기

[Releases](https://github.com/appboykim/PC-BlackBox/releases/latest)에서 `PC-BlackBox.exe`를 받아 실행합니다. 설치 과정은 없습니다.

- Windows 10 1803 이상 또는 Windows 11 (.NET Framework 4.7.2 이상, Windows에 기본 포함)
- 디지털 서명이 없어 처음 실행할 때 SmartScreen 경고가 나올 수 있습니다. 릴리즈에 적힌 SHA-256 값으로 파일을 확인할 수 있습니다.

> **주의:** 부하 검사는 CPU, RAM, 그래픽카드를 오래 강하게 사용하고, 불안정한 PC는 검사 중 꺼질 수 있습니다. 작업 중인 파일을 저장하고 중요한 데이터는 백업한 뒤 사용하세요.

## 기능

- 부하 4단계(감시만, 약, 중, 강)와 검사 시간(1, 2, 4, 8시간) 선택
- CPU 계산 오류, RAM 오류, WHEA 하드웨어 오류, GPU 응답 중지 감지
- 과열이 이어지면 부하 자동 중지
- 검사 중 PC가 꺼지면 다음 실행 때 마지막 시각, 직전 10분 이력, Windows 이벤트로 보고서 작성
- 매장명, 고객, 접수번호가 들어가는 보고서(HTML, TXT)
- 못 읽은 값은 추정하지 않고 `N/A`로 표시

사용 방법, 판정 기준, 문제 해결은 **[사용 설명서](docs/사용설명서.md)**에 있습니다.

## 개인정보

프로그램은 인터넷으로 아무것도 보내지 않습니다. 기록과 보고서는 `내 문서\PC-BlackBox`에만 저장됩니다. 보고서에는 PC 사양과 직접 입력한 고객 정보가 들어가므로 공유할 때 확인하세요.

## 빌드와 시험

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
powershell -ExecutionPolicy Bypass -File .\tests\run.ps1
```

Windows 내장 `csc.exe`로 빌드하므로 SDK가 필요 없습니다. 시험은 약 1분 걸리고 부하를 잠깐 겁니다. 부하 없이 로직만 보려면 `tests\run.ps1 logic`을 실행합니다.

| 파일 (`src/PCBlackBox.Standalone`) | 역할 |
|---|---|
| `MainForm.cs`, `FlatControls.cs`, `Settings.cs` | 화면과 검사 진행 |
| `Recorder.cs` | 하트비트 2중 기록과 이력 |
| `LoadEngine.cs`, `GpuLoad.cs` | 부하 생성과 오류 검출 |
| `SystemMonitor.cs`, `Sensors.cs`, `SystemSpecs.cs` | 사용률, 온도, 사양 |
| `CrashAnalysis.cs`, `Report.cs` | 다운 분석과 보고서 |

`src/PCBlackBox.App`, `src/PCBlackBox.Core`, `preview`는 초기 시제품으로, 배포하는 EXE에는 쓰이지 않습니다.

## 이용 조건

누구나 무료로 사용할 수 있으며 상업적 재판매는 금지합니다. 소스는 공개되어 있지만 오픈소스 라이선스를 적용한 것은 아닙니다. 보증 없이 제공됩니다. 내장된 오픈소스 라이브러리는 각자의 라이선스를 따릅니다([THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)).

공식 블로그: https://blog.naver.com/pcpara
