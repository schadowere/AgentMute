using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AIOverseer
{
    public enum PowerWhenDoneAction
    {
        None,
        Sleep,
        Shutdown
    }

    public enum PowerWhenDonePhase
    {
        Off,
        WaitingForStart, // nothing has worked since it was switched on
        Working,
        Settling,        // all done, waiting a moment in case an agent goes on
        Countdown
    }

    public enum PowerWhenDoneEvent
    {
        None,
        CountdownStarted,
        CountdownCancelled,
        Fire
    }

    public class PowerWhenDoneSample
    {
        /// <summary>False when the logs could not be read. Counts as working, so the PC stays on.</summary>
        public bool ScanOk;
        public int WorkingSessions;
        /// <summary>A command started by an agent still uses the CPU, for example a build in the background.</summary>
        public bool BackgroundBusy;
        /// <summary>An app without a readable log (Cursor, Windsurf, ...) looks active.</summary>
        public bool OtherAppWorking;
    }

    /// <summary>
    /// Decides when the PC may sleep or shut down. Holds no clock and touches nothing, so every rule can be tested.
    /// It works once: after it fired or was cancelled it is off again.
    /// </summary>
    public class PowerWhenDoneEngine
    {
        public const double SettleSeconds = 60;
        public const double OtherAppSettleSeconds = 300; // CPU load is a weak sign, so wait longer
        public const double CountdownSeconds = 60;
        public const double MaxGapSeconds = 45;

        private bool _sawWork;
        private bool _sawOtherApp;
        private double _lastWorkAt;
        private double _lastOtherAppAt;
        private double _countdownAt;
        private double _lastStepAt;

        public PowerWhenDoneAction Action { get; private set; }
        public PowerWhenDonePhase Phase { get; private set; }
        public bool IsArmed { get { return Action != PowerWhenDoneAction.None; } }

        public void Arm(PowerWhenDoneAction action, double now)
        {
            Action = action;
            Phase = action == PowerWhenDoneAction.None ? PowerWhenDonePhase.Off : PowerWhenDonePhase.WaitingForStart;
            _sawWork = false;
            _sawOtherApp = false;
            _lastStepAt = now;
        }

        public void Disarm()
        {
            Action = PowerWhenDoneAction.None;
            Phase = PowerWhenDonePhase.Off;
        }

        public int SecondsLeft(double now)
        {
            if (Phase != PowerWhenDonePhase.Countdown) return 0;
            return (int)Math.Ceiling(Math.Max(0, CountdownSeconds - (now - _countdownAt)));
        }

        /// <summary>After Fire the engine is already off. The caller keeps the action it read before.</summary>
        public PowerWhenDoneEvent Step(PowerWhenDoneSample sample, double now)
        {
            if (!IsArmed) return PowerWhenDoneEvent.None;
            bool wasCountdown = Phase == PowerWhenDonePhase.Countdown;

            // The PC slept or hung in between. Start the waiting over, or it would go off right after waking up.
            if (now - _lastStepAt > MaxGapSeconds)
            {
                _lastWorkAt = now;
                _lastOtherAppAt = now;
            }
            _lastStepAt = now;

            bool sessionsWorking = !sample.ScanOk || sample.WorkingSessions > 0;
            if (sample.ScanOk && sample.WorkingSessions > 0) _sawWork = true;
            if (sample.OtherAppWorking)
            {
                _sawWork = true;
                _sawOtherApp = true;
                _lastOtherAppAt = now;
            }
            if (sessionsWorking || sample.BackgroundBusy) _lastWorkAt = now;

            bool settled = now - _lastWorkAt >= SettleSeconds &&
                           (!_sawOtherApp || now - _lastOtherAppAt >= OtherAppSettleSeconds);

            if (!_sawWork)
            {
                Phase = PowerWhenDonePhase.WaitingForStart;
                return PowerWhenDoneEvent.None;
            }
            if (!settled)
            {
                bool working = sessionsWorking || sample.BackgroundBusy || sample.OtherAppWorking;
                Phase = working ? PowerWhenDonePhase.Working : PowerWhenDonePhase.Settling;
                return wasCountdown ? PowerWhenDoneEvent.CountdownCancelled : PowerWhenDoneEvent.None;
            }
            if (!wasCountdown)
            {
                Phase = PowerWhenDonePhase.Countdown;
                _countdownAt = now;
                return PowerWhenDoneEvent.CountdownStarted;
            }
            if (now - _countdownAt < CountdownSeconds) return PowerWhenDoneEvent.None;

            Disarm();
            return PowerWhenDoneEvent.Fire;
        }
    }

    /// <summary>The only place that really puts the PC to sleep or shuts it down.</summary>
    public static class PowerActions
    {
        private const uint ES_SYSTEM_REQUIRED = 0x00000001;
        private const int WM_SYSCOMMAND = 0x0112;
        private const int SC_MONITORPOWER = 0xF170;
        private static readonly IntPtr HWND_BROADCAST = new IntPtr(0xFFFF);

        [DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint esFlags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_POWER_CAPABILITIES
        {
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 76)]
            public byte[] Raw;
        }

        [DllImport("powrprof.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool GetPwrCapabilities(out SYSTEM_POWER_CAPABILITIES caps);

        /// <summary>Restarts the Windows idle timer, so the PC does not fall asleep while agents still work.</summary>
        public static void KeepAwakeForNow()
        {
            SetThreadExecutionState(ES_SYSTEM_REQUIRED);
        }

        /// <summary>Returns null when it worked, otherwise what went wrong. Sleep returns only after the PC woke up.</summary>
        public static string Run(PowerWhenDoneAction action)
        {
            try
            {
                if (action == PowerWhenDoneAction.Shutdown) return Shutdown();
                if (action == PowerWhenDoneAction.Sleep) return Sleep();
                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        private static string Shutdown()
        {
            // "/t 0" and no "/f": any longer wait would force apps to close and lose unsaved work.
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/s /t 0")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (var p = Process.Start(psi))
            {
                if (!p.WaitForExit(15000) || p.ExitCode == 0) return null;
                return "shutdown.exe: " + p.ExitCode;
            }
        }

        private static string Sleep()
        {
            if (UsesModernStandby())
            {
                // These PCs have no classic sleep. They enter standby when the screen goes off.
                return PostMessage(HWND_BROADCAST, WM_SYSCOMMAND, new IntPtr(SC_MONITORPOWER), new IntPtr(2))
                    ? null
                    : "SC_MONITORPOWER: " + Marshal.GetLastWin32Error();
            }
            return Application.SetSuspendState(PowerState.Suspend, false, false)
                ? null
                : L.T("Windows refused to sleep", "Windows hat den Schlafmodus abgelehnt");
        }

        private static bool UsesModernStandby()
        {
            SYSTEM_POWER_CAPABILITIES caps;
            if (!GetPwrCapabilities(out caps)) return false;
            bool hasS3 = caps.Raw[5] != 0;  // SystemS3
            bool aoAc = caps.Raw[20] != 0;  // AoAc
            return aoAc && !hasS3;
        }

        public static string DescribeSleepSupport()
        {
            SYSTEM_POWER_CAPABILITIES caps;
            if (!GetPwrCapabilities(out caps)) return "unknown";
            return "S3=" + (caps.Raw[5] != 0) + " ModernStandby=" + (caps.Raw[20] != 0);
        }
    }
}
