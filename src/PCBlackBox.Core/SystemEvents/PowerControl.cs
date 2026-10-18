using System;
using System.Runtime.InteropServices;

namespace PCBlackBox.Core.SystemEvents
{
    public static class PowerControl
    {
        [Flags]
        public enum ExecutionState : uint
        {
            ES_AWAYMODE_REQUIRED = 0x00000040,
            ES_CONTINUOUS = 0x80000000,
            ES_DISPLAY_REQUIRED = 0x00000002,
            ES_SYSTEM_REQUIRED = 0x00000001
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern ExecutionState SetThreadExecutionState(ExecutionState esFlags);

        /// <summary>
        /// 테스트 도중 모니터 꺼짐 및 절전(Sleep) 모드 강제 차단
        /// </summary>
        public static void PreventSleepAndMonitorOff()
        {
            try
            {
                SetThreadExecutionState(ExecutionState.ES_CONTINUOUS | ExecutionState.ES_SYSTEM_REQUIRED | ExecutionState.ES_DISPLAY_REQUIRED);
            }
            catch { }
        }

        /// <summary>
        /// 앱 종료 시 기본 윈도우 전원 관리로 복원
        /// </summary>
        public static void RestoreSleepSettings()
        {
            try
            {
                SetThreadExecutionState(ExecutionState.ES_CONTINUOUS);
            }
            catch { }
        }
    }
}
