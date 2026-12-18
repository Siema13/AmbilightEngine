using System;
using System.Runtime.InteropServices;

namespace AmbilightEngine.Core.SystemState
{
    // Nasłuchuje natywnego komunikatu WM_WTSSESSION_CHANGE bezpośrednio w kolejce
    // komunikatów głównego okna aplikacji (safe subclassing przez comctl32). To jest
    // najbardziej wiarygodny sposób wykrywania blokady/odblokowania ekranu - w
    // przeciwieństwie do SystemEvents.SessionSwitch (nigdy się nie odpalał w tej aplikacji)
    // czy OpenInputDesktop/WTSQuerySessionInformation (obie okazały się niewiarygodne przy
    // testach - druga zawsze zwracała "zablokowane", bo SessionFlags działa poprawnie
    // głównie na Windows Server/RDS, nie na kliencie). WinUI 3 pompuje realne komunikaty
    // Win32 swojego okna, więc podczepienie się pod nie jest w pełni skuteczne.
    public sealed class WtsSessionMessageMonitor : IDisposable
    {
        private const int WM_WTSSESSION_CHANGE = 0x02B1;
        private const int WTS_SESSION_LOCK = 0x7;
        private const int WTS_SESSION_UNLOCK = 0x8;
        private const int WM_POWERBROADCAST = 0x0218;
        private const int PBT_APMSUSPEND = 0x0004;
        private const int PBT_APMRESUMESUSPEND = 0x0007;
        private const int PBT_APMRESUMEAUTOMATIC = 0x0012;
        private const int PBT_POWERSETTINGCHANGE = 0x8013;
        private const uint DEVICE_NOTIFY_WINDOW_HANDLE = 0x00000000;
        private const int NOTIFY_FOR_THIS_SESSION = 0;
        private static readonly Guid GuidConsoleDisplayState = new("6FE69556-704A-47A0-8F24-C28D936F471A");
        private static readonly IntPtr SubclassId = new IntPtr(0x414D4249); // unikalny identyfikator ("AMBI").

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct PowerBroadcastSettingHeader
        {
            public Guid PowerSetting;
            public uint DataLength;
        }

        private delegate IntPtr SubclassProcDelegate(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, IntPtr uIdSubclass, IntPtr dwRefData);

        [DllImport("comctl32.dll", SetLastError = true)]
        private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProcDelegate pfnSubclass, IntPtr uIdSubclass, IntPtr dwRefData);

        [DllImport("comctl32.dll", SetLastError = true)]
        private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProcDelegate pfnSubclass, IntPtr uIdSubclass);

        [DllImport("comctl32.dll")]
        private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

        [DllImport("wtsapi32.dll", SetLastError = true)]
        private static extern bool WTSRegisterSessionNotification(IntPtr hWnd, int dwFlags);

        [DllImport("wtsapi32.dll", SetLastError = true)]
        private static extern bool WTSUnRegisterSessionNotification(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr RegisterPowerSettingNotification(IntPtr hRecipient, ref Guid powerSettingGuid, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterPowerSettingNotification(IntPtr handle);

        private readonly IntPtr hwnd;
        // Ważne: delegat musi być przechowany jako pole, inaczej GC może go zwolnić,
        // podczas gdy natywny kod Win32 wciąż będzie próbował go wywołać (crash).
        private readonly SubclassProcDelegate subclassProcDelegate;
        private IntPtr displayStateNotificationHandle;
        private bool isRegistered;
        private bool isDisposed;

        public event Action? SessionLocked;
        public event Action? SessionUnlocked;
        public event Action? SystemSuspending;
        public event Action? SystemResumed;
        /// <summary>0 = monitor wyłączony, 1 = włączony, 2 = przyciemniony.</summary>
        public event Action<int>? DisplayStateChanged;

        public WtsSessionMessageMonitor(IntPtr hwnd)
        {
            this.hwnd = hwnd;
            subclassProcDelegate = SubclassWndProc;

            bool subclassOk = SetWindowSubclass(hwnd, subclassProcDelegate, SubclassId, IntPtr.Zero);
            bool notifyOk = WTSRegisterSessionNotification(hwnd, NOTIFY_FOR_THIS_SESSION);
            Guid displayGuid = GuidConsoleDisplayState;
            displayStateNotificationHandle = RegisterPowerSettingNotification(hwnd, ref displayGuid, DEVICE_NOTIFY_WINDOW_HANDLE);
            isRegistered = subclassOk && notifyOk;

            System.Diagnostics.Debug.WriteLine(
                $"[DIAG] WtsSessionMessageMonitor: subclassOk={subclassOk}, notifyOk={notifyOk}, displayNotify={displayStateNotificationHandle != IntPtr.Zero}");
        }

        private IntPtr SubclassWndProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, IntPtr uIdSubclass, IntPtr dwRefData)
        {
            if (uMsg == WM_WTSSESSION_CHANGE)
            {
                int code = wParam.ToInt32();

                if (code == WTS_SESSION_LOCK)
                {
                    SessionLocked?.Invoke();
                }
                else if (code == WTS_SESSION_UNLOCK)
                {
                    SessionUnlocked?.Invoke();
                }
            }
            else if (uMsg == WM_POWERBROADCAST)
            {
                int code = wParam.ToInt32();

                if (code == PBT_APMSUSPEND)
                {
                    SystemSuspending?.Invoke();
                }
                else if (code == PBT_APMRESUMEAUTOMATIC || code == PBT_APMRESUMESUSPEND)
                {
                    SystemResumed?.Invoke();
                }
                else if (code == PBT_POWERSETTINGCHANGE && lParam != IntPtr.Zero)
                {
                    var header = Marshal.PtrToStructure<PowerBroadcastSettingHeader>(lParam);
                    if (header.PowerSetting == GuidConsoleDisplayState && header.DataLength >= 4)
                    {
                        int state = Marshal.ReadInt32(lParam, Marshal.SizeOf<PowerBroadcastSettingHeader>());
                        DisplayStateChanged?.Invoke(state);
                    }
                }
            }

            return DefSubclassProc(hWnd, uMsg, wParam, lParam);
        }

        public void Dispose()
        {
            if (isDisposed) return;
            isDisposed = true;

            if (displayStateNotificationHandle != IntPtr.Zero)
            {
                UnregisterPowerSettingNotification(displayStateNotificationHandle);
                displayStateNotificationHandle = IntPtr.Zero;
            }

            if (isRegistered)
            {
                WTSUnRegisterSessionNotification(hwnd);
                RemoveWindowSubclass(hwnd, subclassProcDelegate, SubclassId);
            }
        }
    }
}