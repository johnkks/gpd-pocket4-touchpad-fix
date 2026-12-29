using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace GpdTouchpadFix
{
    internal sealed class FixForm : Form
    {
        // Target hardware ID substring for GPD Pocket 4 built-in touchpad/mouse combo
        private const string TargetHardwareId = "VID_258A&PID_000C";

        // Unique marker for events injected by this tool (prevents hook re-processing)
        private static readonly UIntPtr MagicExtraInfo = new UIntPtr(0x47504434u); // "GPD4"

        // Threshold (in screen pixels) before a GPD L_DOWN + move is treated as accidental drag-lock
        private const int DragCancelThresholdPx = 3;
        // Threshold (in screen pixels) before holding physical middle button converts into left-drag
        private const int MiddleDragStartThresholdPx = 4;
        // Safety cap (ms) while holding back moves waiting for injected L_UP
        private const int WaitInjectedLUpTimeoutMs = 80;

        // Win32 constants
        private const int WM_INPUT = 0x00FF;
        private const int WM_HOTKEY = 0x0312;
        private const int WM_APP_SEND_LUP = 0x8001;
        private const int WM_APP_SEND_LDOWN = 0x8002;
        private const int WM_APP_SEND_MCLICK = 0x8003;

        private const int HOTKEY_ID_TOGGLE = 1;
        private const uint MOD_ALT = 0x0001;
        private const uint MOD_CONTROL = 0x0002;
        private const uint MOD_SHIFT = 0x0004;
        private const uint MOD_NOREPEAT = 0x4000;
        private const uint VK_T = 0x54;

        private const uint RID_INPUT = 0x10000003;
        private const uint RIDEV_INPUTSINK = 0x00000100;
        private const uint RIDI_DEVICENAME = 0x20000007;
        private const uint RIM_TYPEMOUSE = 0;

        private const ushort RI_MOUSE_LEFT_BUTTON_DOWN = 0x0001;
        private const ushort RI_MOUSE_LEFT_BUTTON_UP = 0x0002;
        private const ushort RI_MOUSE_MIDDLE_BUTTON_DOWN = 0x0010;

        private const int WH_MOUSE_LL = 14;
        private const int WM_MOUSEMOVE = 0x0200;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_MBUTTONDOWN = 0x0207;
        private const int WM_MBUTTONUP = 0x0208;

        private const uint INPUT_MOUSE = 0;
        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint MOUSEEVENTF_LEFTUP = 0x0004;
        private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
        private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;

        private const string RunRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunRegName = "GpdTouchpadFix";

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICE
        {
            public ushort usUsagePage;
            public ushort usUsage;
            public uint dwFlags;
            public IntPtr hwndTarget;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTHEADER
        {
            public uint dwType;
            public uint dwSize;
            public IntPtr hDevice;
            public IntPtr wParam;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct RAWMOUSE
        {
            [FieldOffset(0)] public ushort usFlags;
            [FieldOffset(4)] public ushort usButtonFlags;
            [FieldOffset(6)] public ushort usButtonData;
            [FieldOffset(8)] public uint ulRawButtons;
            [FieldOffset(12)] public int lLastX;
            [FieldOffset(16)] public int lLastY;
            [FieldOffset(20)] public uint ulExtraInformation;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUT
        {
            public RAWINPUTHEADER header;
            public RAWMOUSE mouse;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public MOUSEINPUT mi;
        }

        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetRawInputDeviceInfo(IntPtr hDevice, uint uiCommand, StringBuilder pData, ref uint pcbSize);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        // State
        private readonly Dictionary<IntPtr, bool> _deviceIsGpd = new Dictionary<IntPtr, bool>();
        private IntPtr _hook = IntPtr.Zero;
        private LowLevelMouseProc _hookProc;
        private bool _hotkeyRegistered;
        private System.Windows.Forms.Timer _watchdogTimer;

        // Health tracking for hook watchdog
        private long _lastRealRawTicks;
        private long _lastHookTicks;
        private int _hookReloadCount;

        // Feature toggles
        private bool _blockDragEnabled = true;
        private bool _midDragEnabled = true;

        // Device tracking (only updated by real hardware Raw Input, never injected hDevice == 0)
        private bool _lastActiveDeviceIsGpd = true;

        // Left-button drag-lock suppression state
        private bool _lDownActive;
        private bool _lDownIsGpd;
        private int _lDownX;
        private int _lDownY;
        private bool _waitingForInjectedLUp;
        private int _waitingLUpTick;
        private bool _suppressNextPhysicalLUp;
        private int _blockedCount;

        // Middle-button smart-drag state
        private bool _midPending;
        private bool _midDragging;
        private int _midStartX;
        private int _midStartY;

        // Tray UI
        private NotifyIcon _trayIcon;
        private Icon _iconActive;
        private Icon _iconPaused;
        private ToolStripMenuItem _menuToggleBlock;
        private ToolStripMenuItem _menuToggleMidDrag;
        private ToolStripMenuItem _menuAutostart;
        private ToolStripMenuItem _menuStats;

        public FixForm()
        {
            ShowInTaskbar = false;
            WindowState = FormWindowState.Minimized;
            Opacity = 0;

            _iconActive = CreateTrayIcon(Color.FromArgb(46, 204, 113));
            _iconPaused = CreateTrayIcon(Color.FromArgb(149, 165, 166));

            SetupTray();

            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.SessionSwitch += OnSessionSwitch;

            _watchdogTimer = new System.Windows.Forms.Timer { Interval = 5000 };
            _watchdogTimer.Tick += OnWatchdogTick;
            _watchdogTimer.Start();
        }

        private static Icon CreateTrayIcon(Color fill)
        {
            using (var bmp = new Bitmap(16, 16))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (var bg = new SolidBrush(Color.FromArgb(32, 34, 37)))
                using (var border = new Pen(fill, 1.5f))
                using (var dot = new SolidBrush(fill))
                {
                    g.FillRectangle(bg, 1, 2, 13, 11);
                    g.DrawRectangle(border, 1, 2, 13, 11);
                    g.FillEllipse(dot, 5, 5, 5, 5);
                }
                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    return (Icon)Icon.FromHandle(hIcon).Clone();
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }

        private void SetupTray()
        {
            var menu = new ContextMenuStrip();

            _menuToggleBlock = new ToolStripMenuItem("拦截自带触控板误拖动 (Ctrl+Alt+Shift+T)")
            {
                Checked = _blockDragEnabled,
                CheckOnClick = false
            };
            _menuToggleBlock.Click += (s, e) => ToggleBlockEnabled();

            _menuToggleMidDrag = new ToolStripMenuItem("按住实体中键代替左键拖动")
            {
                Checked = _midDragEnabled,
                CheckOnClick = false
            };
            _menuToggleMidDrag.Click += (s, e) =>
            {
                _midDragEnabled = !_midDragEnabled;
                if (!_midDragEnabled && _midDragging)
                {
                    _midDragging = false;
                    SendMouseFlag(MOUSEEVENTF_LEFTUP);
                }
                _midPending = false;
                UpdateUi();
            };

            _menuAutostart = new ToolStripMenuItem("开机自动启动")
            {
                Checked = IsAutostartEnabled(),
                CheckOnClick = false
            };
            _menuAutostart.Click += (s, e) =>
            {
                SetAutostart(!IsAutostartEnabled());
                UpdateUi();
            };

            var menuReload = new ToolStripMenuItem("重新加载监听钩子");
            menuReload.Click += (s, e) =>
            {
                ReinstallHooksAndResetState();
                UpdateUi();
            };

            _menuStats = new ToolStripMenuItem("已拦截误拖动：0 次") { Enabled = false };

            var menuExit = new ToolStripMenuItem("退出");
            menuExit.Click += (s, e) => Close();

            menu.Items.Add(_menuToggleBlock);
            menu.Items.Add(_menuToggleMidDrag);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_menuAutostart);
            menu.Items.Add(menuReload);
            menu.Items.Add(_menuStats);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(menuExit);

            menu.Opening += (s, e) => UpdateUi();

            _trayIcon = new NotifyIcon
            {
                Icon = _iconActive,
                ContextMenuStrip = menu,
                Visible = true
            };
            _trayIcon.DoubleClick += (s, e) => ToggleBlockEnabled();

            UpdateUi();
        }

        private void ToggleBlockEnabled()
        {
            _blockDragEnabled = !_blockDragEnabled;
            ResetTransientState();
            UpdateUi();
            _trayIcon.ShowBalloonTip(
                1200,
                "GPD 触控板防误拖",
                _blockDragEnabled ? "已开启：自带触控板误拖动拦截" : "已暂停：恢复原生左键长按拖动",
                ToolTipIcon.Info);
        }

        private void ResetTransientState()
        {
            _lDownActive = false;
            _waitingForInjectedLUp = false;
            _suppressNextPhysicalLUp = false;
            _midPending = false;
            if (_midDragging)
            {
                _midDragging = false;
                SendMouseFlag(MOUSEEVENTF_LEFTUP);
            }
        }

        private void UpdateUi()
        {
            _menuToggleBlock.Checked = _blockDragEnabled;
            _menuToggleMidDrag.Checked = _midDragEnabled;
            _menuAutostart.Checked = IsAutostartEnabled();
            _menuStats.Text = _hookReloadCount > 0
                ? string.Format("已拦截误拖动：{0} 次 (自动重载 {1} 次)", _blockedCount, _hookReloadCount)
                : string.Format("已拦截误拖动：{0} 次", _blockedCount);
            _trayIcon.Icon = _blockDragEnabled ? _iconActive : _iconPaused;
            _trayIcon.Text = _blockDragEnabled
                ? "GPD 触控板防误拖 v1.1：运行中"
                : "GPD 触控板防误拖 v1.1：已暂停";
        }

        private static bool IsAutostartEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunRegPath, false))
                {
                    if (key == null) return false;
                    var val = key.GetValue(RunRegName) as string;
                    return !string.IsNullOrEmpty(val);
                }
            }
            catch
            {
                return false;
            }
        }

        private static void SetAutostart(bool enable)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunRegPath, true))
                {
                    if (key == null) return;
                    if (enable)
                    {
                        key.SetValue(RunRegName, "\"" + Application.ExecutablePath + "\"");
                    }
                    else
                    {
                        key.DeleteValue(RunRegName, false);
                    }
                }
            }
            catch
            {
                // Ignore registry errors
            }
        }

        private void RegisterRawMouse()
        {
            var rid = new RAWINPUTDEVICE[1];
            rid[0].usUsagePage = 0x01;
            rid[0].usUsage = 0x02;
            rid[0].dwFlags = RIDEV_INPUTSINK;
            rid[0].hwndTarget = Handle;
            RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE)));
        }

        private void InstallMouseHook()
        {
            if (_hook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
            _hookProc = HookCallback;
            using (var cur = Process.GetCurrentProcess())
            using (var mod = cur.MainModule)
            {
                _hook = SetWindowsHookEx(WH_MOUSE_LL, _hookProc, GetModuleHandle(mod.ModuleName), 0);
            }
        }

        private void ReinstallHooksAndResetState()
        {
            if (!IsHandleCreated || IsDisposed) return;
            _deviceIsGpd.Clear();
            ResetTransientState();
            RegisterRawMouse();
            InstallMouseHook();
            _lastRealRawTicks = 0;
            _lastHookTicks = Stopwatch.GetTimestamp();
            _hookReloadCount++;
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume)
            {
                BeginInvoke(new Action(ReinstallHooksAndResetState));
            }
        }

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionUnlock || e.Reason == SessionSwitchReason.ConsoleConnect)
            {
                BeginInvoke(new Action(ReinstallHooksAndResetState));
            }
        }

        private void OnWatchdogTick(object sender, EventArgs e)
        {
            // If real hardware Raw Input arrived more than 1s after the last WH_MOUSE_LL callback,
            // Windows may have silently detached the low-level hook. Reinstall it automatically.
            if (_lastRealRawTicks > 0 && _lastRealRawTicks > _lastHookTicks)
            {
                long deltaMs = (_lastRealRawTicks - _lastHookTicks) * 1000 / Stopwatch.Frequency;
                if (deltaMs > 1000)
                {
                    ReinstallHooksAndResetState();
                }
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            RegisterRawMouse();
            InstallMouseHook();
            _hotkeyRegistered = RegisterHotKey(Handle, HOTKEY_ID_TOGGLE, MOD_CONTROL | MOD_ALT | MOD_SHIFT | MOD_NOREPEAT, VK_T);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;

            if (_watchdogTimer != null)
            {
                _watchdogTimer.Stop();
                _watchdogTimer.Dispose();
                _watchdogTimer = null;
            }
            if (_midDragging)
            {
                _midDragging = false;
                SendMouseFlag(MOUSEEVENTF_LEFTUP);
            }
            if (_hotkeyRegistered)
            {
                UnregisterHotKey(Handle, HOTKEY_ID_TOGGLE);
                _hotkeyRegistered = false;
            }
            if (_hook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            if (_iconActive != null) { _iconActive.Dispose(); _iconActive = null; }
            if (_iconPaused != null) { _iconPaused.Dispose(); _iconPaused = null; }
            base.OnFormClosing(e);
        }

        private bool IsGpdDevice(IntPtr hDevice)
        {
            if (hDevice == IntPtr.Zero) return false;
            bool isGpd;
            if (_deviceIsGpd.TryGetValue(hDevice, out isGpd)) return isGpd;

            uint size = 0;
            GetRawInputDeviceInfo(hDevice, RIDI_DEVICENAME, null, ref size);
            if (size > 0)
            {
                var sb = new StringBuilder((int)size);
                if (GetRawInputDeviceInfo(hDevice, RIDI_DEVICENAME, sb, ref size) != unchecked((uint)-1))
                {
                    string name = sb.ToString();
                    isGpd = name.IndexOf(TargetHardwareId, StringComparison.OrdinalIgnoreCase) >= 0;
                    _deviceIsGpd[hDevice] = isGpd;
                    return isGpd;
                }
            }
            _deviceIsGpd[hDevice] = false;
            return false;
        }

        private static void SendMouseFlag(uint flag)
        {
            var inputs = new INPUT[1];
            inputs[0].type = INPUT_MOUSE;
            inputs[0].mi.dwFlags = flag;
            inputs[0].mi.dwExtraInfo = MagicExtraInfo;
            SendInput(1, inputs, Marshal.SizeOf(typeof(INPUT)));
        }

        private static void SendMiddleClick()
        {
            var inputs = new INPUT[2];
            inputs[0].type = INPUT_MOUSE;
            inputs[0].mi.dwFlags = MOUSEEVENTF_MIDDLEDOWN;
            inputs[0].mi.dwExtraInfo = MagicExtraInfo;
            inputs[1].type = INPUT_MOUSE;
            inputs[1].mi.dwFlags = MOUSEEVENTF_MIDDLEUP;
            inputs[1].mi.dwExtraInfo = MagicExtraInfo;
            SendInput(2, inputs, Marshal.SizeOf(typeof(INPUT)));
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                _lastHookTicks = Stopwatch.GetTimestamp();
                var info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                int msg = wParam.ToInt32();

                // Events injected by ourselves: let them pass through, and clear move-barrier on our L_UP
                if (info.dwExtraInfo == MagicExtraInfo)
                {
                    if (msg == WM_LBUTTONUP)
                    {
                        _waitingForInjectedLUp = false;
                    }
                    return CallNextHookEx(_hook, nCode, wParam, lParam);
                }

                if (msg == WM_LBUTTONDOWN)
                {
                    _suppressNextPhysicalLUp = false;
                    _waitingForInjectedLUp = false;
                    if (_blockDragEnabled)
                    {
                        _lDownActive = true;
                        _lDownIsGpd = _lastActiveDeviceIsGpd;
                        _lDownX = info.pt.x;
                        _lDownY = info.pt.y;
                    }
                    else
                    {
                        _lDownActive = false;
                    }
                }
                else if (msg == WM_LBUTTONUP)
                {
                    _lDownActive = false;
                    _waitingForInjectedLUp = false;
                    if (_suppressNextPhysicalLUp)
                    {
                        _suppressNextPhysicalLUp = false;
                        return (IntPtr)1; // Swallow delayed firmware L_UP
                    }
                }
                else if (msg == WM_MBUTTONDOWN)
                {
                    if (_midDragEnabled && _lastActiveDeviceIsGpd)
                    {
                        _midPending = true;
                        _midDragging = false;
                        _midStartX = info.pt.x;
                        _midStartY = info.pt.y;
                        return (IntPtr)1;
                    }
                }
                else if (msg == WM_MBUTTONUP)
                {
                    if (_midPending)
                    {
                        _midPending = false;
                        PostMessage(Handle, WM_APP_SEND_MCLICK, IntPtr.Zero, IntPtr.Zero);
                        return (IntPtr)1;
                    }
                    if (_midDragging)
                    {
                        _midDragging = false;
                        PostMessage(Handle, WM_APP_SEND_LUP, IntPtr.Zero, IntPtr.Zero);
                        return (IntPtr)1;
                    }
                }
                else if (msg == WM_MOUSEMOVE)
                {
                    // Hold back any move frames until our injected L_UP has actually cleared left-button state
                    if (_waitingForInjectedLUp)
                    {
                        int elapsed = unchecked(Environment.TickCount - _waitingLUpTick);
                        if (elapsed < WaitInjectedLUpTimeoutMs)
                        {
                            return (IntPtr)1;
                        }
                        _waitingForInjectedLUp = false;
                    }

                    // 1) Convert held physical middle button into smooth left-drag
                    if (_midPending)
                    {
                        if (Math.Abs(info.pt.x - _midStartX) >= MiddleDragStartThresholdPx ||
                            Math.Abs(info.pt.y - _midStartY) >= MiddleDragStartThresholdPx)
                        {
                            _midPending = false;
                            _midDragging = true;
                            PostMessage(Handle, WM_APP_SEND_LDOWN, IntPtr.Zero, IntPtr.Zero);
                        }
                    }

                    // 2) Cancel accidental drag-lock on GPD touchpad before Windows starts dragging
                    if (_blockDragEnabled && _lDownActive && _lDownIsGpd)
                    {
                        if (Math.Abs(info.pt.x - _lDownX) >= DragCancelThresholdPx ||
                            Math.Abs(info.pt.y - _lDownY) >= DragCancelThresholdPx)
                        {
                            _lDownActive = false;
                            _suppressNextPhysicalLUp = true;
                            _waitingForInjectedLUp = true;
                            _waitingLUpTick = Environment.TickCount;
                            _blockedCount++;
                            PostMessage(Handle, WM_APP_SEND_LUP, IntPtr.Zero, IntPtr.Zero);
                            return (IntPtr)1;
                        }
                    }
                }
            }

            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_INPUT)
            {
                HandleRawInput(m.LParam);
            }
            else if (m.Msg == WM_APP_SEND_LUP)
            {
                SendMouseFlag(MOUSEEVENTF_LEFTUP);
                return;
            }
            else if (m.Msg == WM_APP_SEND_LDOWN)
            {
                SendMouseFlag(MOUSEEVENTF_LEFTDOWN);
                return;
            }
            else if (m.Msg == WM_APP_SEND_MCLICK)
            {
                SendMiddleClick();
                return;
            }
            else if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HOTKEY_ID_TOGGLE)
            {
                ToggleBlockEnabled();
                return;
            }

            base.WndProc(ref m);
        }

        private void HandleRawInput(IntPtr hRawInput)
        {
            uint dwSize = 0;
            uint headerSize = (uint)Marshal.SizeOf(typeof(RAWINPUTHEADER));
            GetRawInputData(hRawInput, RID_INPUT, IntPtr.Zero, ref dwSize, headerSize);
            if (dwSize == 0) return;

            IntPtr buf = Marshal.AllocHGlobal((int)dwSize);
            try
            {
                if (GetRawInputData(hRawInput, RID_INPUT, buf, ref dwSize, headerSize) == dwSize)
                {
                    var raw = (RAWINPUT)Marshal.PtrToStructure(buf, typeof(RAWINPUT));
                    if (raw.header.dwType == RIM_TYPEMOUSE)
                    {
                        // Ignore software-injected mouse events (hDevice == 0) so our own SendInput
                        // never overwrites _lastActiveDeviceIsGpd!
                        if (raw.header.hDevice == IntPtr.Zero)
                        {
                            return;
                        }

                        _lastRealRawTicks = Stopwatch.GetTimestamp();

                        bool isGpd = IsGpdDevice(raw.header.hDevice);
                        _lastActiveDeviceIsGpd = isGpd;

                        ushort bf = raw.mouse.usButtonFlags;
                        if ((bf & RI_MOUSE_LEFT_BUTTON_DOWN) != 0 && _lDownActive)
                        {
                            _lDownIsGpd = isGpd;
                        }
                        else if ((bf & RI_MOUSE_LEFT_BUTTON_UP) != 0 && !isGpd)
                        {
                            // External mouse L_UP should never be suppressed
                            _lDownActive = false;
                        }
                        else if ((bf & RI_MOUSE_MIDDLE_BUTTON_DOWN) != 0 && !isGpd && _midPending)
                        {
                            // External mouse middle button arrived unexpectedly while pending: flush normal click
                            _midPending = false;
                            SendMouseFlag(MOUSEEVENTF_MIDDLEDOWN);
                        }
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }

        [STAThread]
        private static void Main(string[] args)
        {
            bool createdNew;
            using (var mutex = new Mutex(true, "Local\\GpdPocket4TouchpadDragFix_SingleInstance", out createdNew))
            {
                if (!createdNew)
                {
                    return;
                }

                foreach (string arg in args)
                {
                    if (string.Equals(arg, "--enable-autostart", StringComparison.OrdinalIgnoreCase))
                    {
                        SetAutostart(true);
                    }
                    else if (string.Equals(arg, "--disable-autostart", StringComparison.OrdinalIgnoreCase))
                    {
                        SetAutostart(false);
                    }
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new FixForm());
            }
        }
    }
}
