# 📦 PC-BlackBox (PC 블랙박스 & 모니터링)
> **"PC가 다운되는 최후의 1초까지 기록한다."**  
컴퓨터 매장 작업대(벤치) 및 에이징 테스트를 위한 설치가 필요 없는 초경량 1-파일(.exe) 하드웨어 진단 및 크래시 추적 유틸리티.

![PC-BlackBox Preview](docs/Gemini_Generated_Image_rsvesrrsvesrrsve.png)

---

## 🚀 주요 기능 (Key Features)

- **초대형 무흔들림 가시성 타이머**: 3m 거리에서도 확인 가능한 스톱워치 기반 누적 테스트 시간 표시 (너비 410px 고정 박스 격리 및 시:분:초 고정폭 렌더링으로 텍스트 지터링 100% 방지).
- **실시간 하드웨어 관제 (실측값만 표시)**: CPU 사용률, RAM 사용/가용 용량, 물리 디스크 활성 시간/평균 응답 시간, GPU 사용률(작업 관리자와 동일한 GPU Engine 카운터), 그리고 LibreHardwareMonitor 기반 CPU 온도·전력, GPU 코어/핫스팟 온도·전력·팬, 디스크 S.M.A.R.T 온도·수명과 세션 최고 온도를 표시. 난수 보정이나 추정값은 쓰지 않으며, 측정할 수 없는 값은 `N/A`로 표기합니다 (아래 [측정 범위와 한계](#-측정-범위와-한계) 참고).
- **부품별 하단 정밀 제원(Hardware Specs) 분산 표시**:
  - **CPU**: 제품 모델명, 코어/스레드 구성, 기본 클럭, 소켓 규격(AM4/LGA1700 등), L3 캐시 용량 표시.
  - **RAM**: 총 장착 용량과 모듈 수, 슬롯별 모듈 정보(제조사, 용량, 정격/동작 클럭 MT/s), ECC 지원 여부 표시.
  - **디스크 (스토리지)**: 장착된 모든 물리 드라이브(NVMe M.2 SSD, SATA SSD, HDD, USB 외장)의 디스크 번호, 실제 버스 종류(Windows 저장소 관리자 기준), 용량, Windows 건강 상태 판정을 나열하고, 관리자 권한으로 실행하면 S.M.A.R.T 고장 예측 플래그도 조회.
  - **그래픽카드 (GPU)**: 칩셋 모델명, 제조사/벤더, 전용 VRAM 용량(드라이버 레지스트리 기준, 4GB 초과도 정확), 설치된 그래픽 드라이버 버전 표시.
- **상단 플랫폼 & 메인보드 정보 요약**: 마더보드 제조사/모델명, BIOS 펌웨어 버전, 윈도우 OS 버전 및 아키텍처(64비트)를 상단 중앙에 분리 배치하여 최적의 정보 계층 구조 제공.
- **블랙박스형 초고속 로깅 (Write-Through)**: 윈도우 OS 디스크 캐시를 우회하고 0.5초 주기로 상태를 디스크에 즉시 물리적 저장(`내 문서\PC-BlackBox\LastPulse.txt`)하여, 프리징 및 강제 종료 직전의 마지막 상태를 남김.
- **사후 크래시 분석기 (Crash Analyzer)**: 재부팅 후 다시 실행하면 이전 비정상 종료를 감지하고, 실제 PC 재부팅 여부(부팅 시각 vs 마지막 하트비트)를 확인한 뒤, 마지막 하트비트 5분 전부터의 시스템 이벤트(Kernel-Power 41·6008, WHEA-Logger, BugCheck 1001, Display 4101)를 **이벤트 공급자까지 확인**하여 근거와 함께 원인을 추정합니다. 근거가 없으면 "원인 판단 불가"로 표기합니다.
- **세션 중 오류 실시간 감시**: 테스트 도중 WHEA 하드웨어 오류와 GPU 드라이버 TDR(4101)을 이벤트 로그에서 실시간 감지해 상단 상태줄에 건수 표시.
- **매장 규격 공식 점검 결과서 다중 서식 자동 발급**:
  1. `CrashReport_날짜_시간.txt`: 카카오톡/문자 전송 및 클립보드 원클릭 복사용 ASCII 박스 테이블 점검표.
  2. `CrashReport_날짜_시간.html`: 고객 교부용 A4 1장 출력/PDF 저장 웹 진단서 (`@media print` 서식 내장).
- **절전 모드 강제 차단**: 장시간 테스트 도중 PC가 수면 상태나 화면 꺼짐으로 들어가지 않도록 `SetThreadExecutionState` 적용.
- **화면 고정 (TopMost) 지원**: 3DMark, OCCT, 게임 등 부하 테스트 창 위에 항상 떠 있도록 원클릭 고정 가능.
- **공식 지원 블로그 연동**: 상단 원클릭 `[🌐 공식 블로그]` 버튼을 통해 공식 배포처 및 기술 지원 사이트([https://blog.naver.com/pcpara](https://blog.naver.com/pcpara))로 즉시 이동.

---

## 🛠️ 단일 무설치 실행 파일(`.exe`) 사용법

본 프로젝트는 설치나 외부 런타임 의존성 없이 **Windows 10 / 11의 모든 PC에서 USB로 더블클릭 즉시 실행되는 단일 포터블 실행 파일(약 2MB, LibreHardwareMonitor 내장)**을 제공합니다. 실행 환경: Windows 10 1803+ / 11 (.NET Framework 4.7.2 이상 기본 포함).

- **실행 파일 위치**: [`c:\dev\PC-BlackBox\PC-BlackBox.exe`](file:///c:/dev/PC-BlackBox/PC-BlackBox.exe)
- **보고서 기본 저장소**: `내 문서\PC-BlackBox\` (상단 `[📂 보고서 폴더]` 클릭 시 즉시 탐색기 열림)
- **공식 배포처 / 기술 지원**: [https://blog.naver.com/pcpara](https://blog.naver.com/pcpara)
- **사용 방법**:
  1. USB나 임의의 경로에 `PC-BlackBox.exe` 파일 하나만 담아 점검 대상 PC에서 더블클릭합니다 (0.05초 만에 즉시 실행).
  2. 상단에 마더보드/BIOS/OS 정보와 거대 타이머, 4개 부품 카드(CPU/RAM/Disk/GPU) 하단에 정밀 WMI 제원과 실시간 심전도형 롤링 파형이 시작됩니다.
  3. 테스트 도중 화면 꺼짐 및 윈도우 절전(Sleep) 모드가 자동으로 방지됩니다.
  4. 0.5초마다 OS 캐시를 우회하여 `내 문서\PC-BlackBox\LastPulse.txt`에 물리 디스크 쓰기(Write-Through)가 수행됩니다.
  5. PC가 멈추거나 꺼진 뒤 다시 켜면 이전 비정상 종료를 자동 감지하여 **[🚨 사후 크래시 진단 보고서 팝업]**을 띄우며, `내 문서\PC-BlackBox\` 폴더에 정돈된 `.txt` 점검표와 A4 인쇄용 `.html` 진단서가 자동 보관되고 탐색기가 자동으로 열립니다.
  6. 정상적으로 테스트를 마칠 때는 상단의 **[마감 및 종료]** 버튼을 누르면 정상 마감 플래그(`CleanExit.flag`)가 생성됩니다.

---

## 📏 측정 범위와 한계

측정하지 못한 값은 추정값으로 채우지 않고 `N/A`와 그 이유(권한/드라이버/미지원)를 표시합니다. 실행 시 UAC로 **관리자 권한**을 요청하며, 거부하면 일반 권한으로 계속 동작합니다.

| 항목 | 일반 권한 | 관리자 권한 | 관리자 + PawnIO | 데이터 출처 |
|---|:-:|:-:|:-:|---|
| CPU/RAM/디스크 사용률·응답 시간 | ✅ | ✅ | ✅ | Windows 성능 카운터, `GlobalMemoryStatusEx` |
| GPU 사용률 | ✅ | ✅ | ✅ | `\GPU Engine(*)\Utilization Percentage` |
| GPU 코어/핫스팟 온도, 전력, 팬 | ✅ | ✅ | ✅ | LibreHardwareMonitor (NVIDIA NVAPI / AMD ADL) |
| 디스크 온도·남은 수명 (S.M.A.R.T) | ❌ | ✅ | ✅ | LibreHardwareMonitor |
| S.M.A.R.T 고장 예측 플래그 | ❌ | ✅ | ✅ | `MSStorageDriver_FailurePredictStatus` |
| 디스크 건강 상태 (Windows 판정) | ✅ | ✅ | ✅ | `MSFT_PhysicalDisk.HealthStatus` |
| **CPU 온도·패키지 전력** | ❌ | ❌ | ✅ | LibreHardwareMonitor + PawnIO 드라이버 |
| RAM ECC | 지원 여부만 | 〃 | 〃 | `Win32_PhysicalMemoryArray` (오류는 WHEA 이벤트로 감시) |

### CPU 온도와 PawnIO
CPU 다이 온도는 커널 드라이버로만 읽을 수 있습니다. LibreHardwareMonitor 0.9.6부터는 Defender가 취약 드라이버로 차단하는 WinRing0 대신 **PawnIO 드라이버**를 사용하며, PawnIO는 **점검 PC에 별도로 설치**해야 합니다 ([pawnio.eu](https://pawnio.eu/)). PawnIO가 없으면 LHM은 CPU 온도 0°C, 고정 전압 같은 무의미한 값을 돌려주므로, PC-BlackBox는 이 경우 CPU 센서를 아예 사용하지 않고 `N/A (PawnIO 드라이버 미설치)`로 표시합니다.

---

## 🔨 빌드

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```
.NET Framework 4.x 내장 `csc.exe`로 `src\PCBlackBox.Standalone\PCBlackBoxProgram.cs`를 컴파일하고, `src\PCBlackBox.Standalone\lib`의 DLL을 gzip 리소스로 내장해 `PC-BlackBox.exe` 한 파일을 만듭니다. 내장 라이브러리의 라이선스는 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)를 참고하세요.

---

## 🏗️ 프로젝트 아키텍처

```text
PC-BlackBox/
├── PC-BlackBox.exe                  # 🚀 [단일 실행 파일] 무설치 포터블 바이너리 (LHM 내장, build.ps1 로 생성)
├── PC-BlackBox.sln                  # 전체 솔루션 파일
├── README.md                        # 프로젝트 메인 안내서
├── %USERPROFILE%\Documents\PC-BlackBox\ # [공식 보고서 저장 폴더 - 내 문서]
│   ├── LastPulse.txt                # 0.5초 주기 Write-Through 물리 하트비트 스냅샷
│   ├── CrashReport_날짜_시간.txt     # 카톡/문자용 공식 ASCII 박스 점검표
│   └── CrashReport_날짜_시간.html    # A4 인쇄용 공식 하드웨어 점검 결과서
├── docs/                            # 기획 및 가이드 문서
│   ├── 제품 요구사항 정의서PRD.md     # 요구사항 명세 (FR/NFR/구현현황)
│   ├── 개발백로그.md                 # 마일스톤별 진행 및 완료 현황
│   ├── 프로젝트 소개서.md             # 프로젝트 개요 및 아키텍처
│   └── Gemini_Generated_Image_rsvesrrsvesrrsve.png
├── preview/                         # 인터랙티브 웹 대시보드 프로토타입
│   └── index.html
└── src/
    ├── PCBlackBox.Standalone/       # [포터블 단일 실행 파일 소스]
    │   └── PCBlackBoxProgram.cs     # GDI+ 고속 렌더링 & 하트비트 & 크래시 분석 통합 코드
    ├── PCBlackBox.Core/             # [엔진 라이브러리]
    │   ├── Monitors/                # WMI 사양 & 하드웨어 센서 수집기
    │   ├── Logging/                 # Write-Through 블랙박스 링버퍼 로거
    │   └── SystemEvents/            # EventLogWatcher 및 화면꺼짐 방지
    └── PCBlackBox.App/              # [WPF UI 프로젝트]
        ├── Views/MainWindow.xaml    # WPF 네온 대시보드 화면
        ├── Views/CrashReportWindow  # 크래시 사후 분석 팝업
        └── ViewModels/              # MVVM 패턴 뷰모델
```

---

## 🔒 저작권 및 배포 라이선스 (Copyright & License)

- **무료 소프트웨어 (Freeware)**: 본 프로그램은 누구나 자유롭게 무료로 다운로드하여 컴퓨터 점검 및 수리, 에이징 테스트 목적으로 사용할 수 있습니다.
- **상업적 재판매 금지 (Commercial Resale Prohibited)**: 본 프로그램을 상업적 목적으로 판매하거나, 유료 패키지에 포함하여 영리 목적으로 재판매·유통하는 행위는 엄격히 금지됩니다.
- **공식 배포처 및 기술 블로그**: [https://blog.naver.com/pcpara](https://blog.naver.com/pcpara)  
  최신 업데이트, 사용 가이드 및 기능 건의는 공식 블로그를 통해 제공됩니다.
