using System;
using System.Windows;
using PCBlackBox.App.Views;
using PCBlackBox.Core.Logging;
using PCBlackBox.Core.SystemEvents;

namespace PCBlackBox.App
{
    public partial class App : Application
    {
        private BlackBoxLogger? _logger;
        private CrashAnalyzer? _crashAnalyzer;

        private void Application_Startup(object sender, StartupEventArgs e)
        {
            // 1. 화면 꺼짐 및 절전 모드 방지
            PowerControl.PreventSleepAndMonitorOff();

            // 2. 블랙박스 로거 및 크래시 분석기 초기화
            _logger = new BlackBoxLogger();
            _crashAnalyzer = new CrashAnalyzer();

            // 3. 비정상 종료(크래시) 여부 확인
            if (_logger.DetectPreviousCrash(out var lastPulse) && lastPulse != null)
            {
                var report = _crashAnalyzer.AnalyzePostRebootCrash(
                    lastPulse.Timestamp,
                    lastPulse.Elapsed,
                    lastPulse.CpuTemp,
                    lastPulse.CpuLoad,
                    lastPulse.GpuTemp
                );

                // 크래시 리포트 팝업창을 모달로 표시
                var crashWindow = new CrashReportWindow(report);
                crashWindow.ShowDialog();
            }

            // 4. 메인 대시보드 윈도우 띄우기
            var mainWindow = new MainWindow(_logger, _crashAnalyzer);
            mainWindow.Show();
        }

        private void Application_Exit(object sender, ExitEventArgs e)
        {
            // 사용자가 정상 종료할 때만 CleanExit 플래그 기록
            _logger?.MarkCleanExit();
            _logger?.Dispose();
            _crashAnalyzer?.Dispose();

            // 절전 모드 설정 원상복구
            PowerControl.RestoreSleepSettings();
        }
    }
}
