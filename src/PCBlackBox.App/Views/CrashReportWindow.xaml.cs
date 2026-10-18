using System;
using System.Text;
using System.Windows;
using PCBlackBox.Core.SystemEvents;

namespace PCBlackBox.App.Views
{
    public partial class CrashReportWindow : Window
    {
        private readonly CrashAnalysisReport _report;

        public CrashReportWindow(CrashAnalysisReport report)
        {
            InitializeComponent();
            _report = report;
            LoadReportData();
        }

        private void LoadReportData()
        {
            TxtSuspectedCause.Text = _report.SuspectedCause;
            TxtLastHeartbeat.Text = _report.LastHeartbeatTime?.ToString("yyyy-MM-dd HH:mm:ss") ?? "기록 없음";
            
            if (_report.TotalElapsedBeforeDeath.HasValue)
            {
                var el = _report.TotalElapsedBeforeDeath.Value;
                TxtElapsedBeforeDeath.Text = $"{el.Hours:D2}:{el.Minutes:D2}:{el.Seconds:D2}";
            }
            else
            {
                TxtElapsedBeforeDeath.Text = "미상";
            }

            TxtLastCpuState.Text = $"{_report.LastCpuTemp:F0}°C / {_report.LastCpuLoad:F0}%";
            TxtLastGpuState.Text = $"{_report.LastGpuTemp:F0}°C";

            LstIncidents.ItemsSource = _report.MatchedEvents;
        }

        private void OnCopyReportClick(object sender, RoutedEventArgs e)
        {
            var sb = new StringBuilder();
            sb.AppendLine("📋 [PC-BlackBox 하드웨어 다운/크래시 진단 보고서]");
            sb.AppendLine("===========================================");
            sb.AppendLine($"• 다운 시점: {_report.LastHeartbeatTime:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"• 테스트 진행 시간: {_report.TotalElapsedBeforeDeath}");
            sb.AppendLine($"• 의심 원인: {_report.SuspectedCause}");
            sb.AppendLine($"• 사망 직전 CPU: {_report.LastCpuTemp:F0}°C (부하 {_report.LastCpuLoad:F0}%)");
            sb.AppendLine($"• 사망 직전 GPU: {_report.LastGpuTemp:F0}°C");
            sb.AppendLine("-------------------------------------------");
            sb.AppendLine("[관련 윈도우 이벤트 로그]");
            foreach (var evt in _report.MatchedEvents)
            {
                sb.AppendLine($"[{evt.TimeCreated:HH:mm:ss}] Event ID: {evt.EventId} ({evt.ProviderName}) - {evt.Description.Split('\n')[0]}");
            }
            sb.AppendLine("===========================================");

            Clipboard.SetText(sb.ToString());
            MessageBox.Show("고객 전송용 텍스트 리포트가 클립보드에 복사되었습니다!", "복사 완료", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void OnContinueClick(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
