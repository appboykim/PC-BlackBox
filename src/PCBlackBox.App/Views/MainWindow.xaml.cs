using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using PCBlackBox.App.ViewModels;
using PCBlackBox.Core.Logging;
using PCBlackBox.Core.SystemEvents;

namespace PCBlackBox.App.Views
{
    public partial class MainWindow : Window
    {
        private readonly MainViewModel _viewModel;
        private readonly DispatcherTimer _chartTimer;
        private readonly Queue<double> _cpuHistory = new();
        private readonly Queue<double> _ramHistory = new();
        private readonly Queue<double> _diskHistory = new();
        private readonly Queue<double> _gpuHistory = new();
        private const int MaxHistoryPoints = 60; // 60초 롤링

        public MainWindow(BlackBoxLogger logger, CrashAnalyzer crashAnalyzer)
        {
            InitializeComponent();
            _viewModel = new MainViewModel(logger, crashAnalyzer);
            DataContext = _viewModel;

            // 60초 롤링 버퍼 0으로 초기화
            for (int i = 0; i < MaxHistoryPoints; i++)
            {
                _cpuHistory.Enqueue(0);
                _ramHistory.Enqueue(0);
                _diskHistory.Enqueue(0);
                _gpuHistory.Enqueue(0);
            }

            // 1초 주기로 가벼운 차트 Polyline 갱신
            _chartTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _chartTimer.Tick += UpdateCharts;
            _chartTimer.Start();
        }

        private void UpdateCharts(object? sender, EventArgs e)
        {
            PushPoint(_cpuHistory, _viewModel.CpuLoad);
            PushPoint(_ramHistory, _viewModel.RamLoad);
            PushPoint(_diskHistory, _viewModel.DiskActive);
            PushPoint(_gpuHistory, _viewModel.GpuLoad);

            DrawMiniChart(CpuChartCanvas, _cpuHistory, Color.FromRgb(0, 210, 252));
            DrawMiniChart(RamChartCanvas, _ramHistory, Color.FromRgb(181, 23, 158));
            DrawMiniChart(DiskChartCanvas, _diskHistory, Color.FromRgb(255, 183, 3));
            DrawMiniChart(GpuChartCanvas, _gpuHistory, Color.FromRgb(32, 227, 178));
        }

        private void PushPoint(Queue<double> q, double val)
        {
            q.Enqueue(Math.Clamp(val, 0, 100));
            if (q.Count > MaxHistoryPoints) q.Dequeue();
        }

        private void DrawMiniChart(System.Windows.Controls.Canvas canvas, Queue<double> values, Color color)
        {
            canvas.Children.Clear();
            double w = canvas.ActualWidth;
            double h = canvas.ActualHeight;
            if (w <= 10 || h <= 10) return;

            var points = new PointCollection();
            double step = w / (MaxHistoryPoints - 1);
            int idx = 0;

            foreach (var val in values)
            {
                double x = idx * step;
                double y = h - (val / 100.0 * h);
                points.Add(new Point(x, y));
                idx++;
            }

            var polyline = new Polyline
            {
                Stroke = new SolidColorBrush(color),
                StrokeThickness = 2,
                Points = points
            };
            canvas.Children.Add(polyline);
        }

        private void OnToggleTopmostClick(object sender, RoutedEventArgs e)
        {
            Topmost = !Topmost;
            if (sender is System.Windows.Controls.Button btn)
            {
                btn.Content = Topmost ? "화면 고정 됨 (ON)" : "화면 고정";
                btn.Foreground = Topmost ? new SolidColorBrush(Color.FromRgb(46, 229, 157)) : new SolidColorBrush(Color.FromRgb(148, 163, 184));
            }
        }

        private void OnMinimizeToTrayClick(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void OnCloseAppClick(object sender, RoutedEventArgs e)
        {
            var res = MessageBox.Show("테스트를 종료하고 정상 상태로 마감하시겠습니까?", "PC-BlackBox 종료", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (res == MessageBoxResult.Yes)
            {
                Application.Current.Shutdown();
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            _chartTimer.Stop();
            _viewModel.Dispose();
            base.OnClosed(e);
        }
    }
}
