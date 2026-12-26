using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Dicta;

internal sealed class PushToTalkHook : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;

    private const uint VkMenu = 0x12;
    private const uint VkLMenu = 0xA4;
    private const uint VkRMenu = 0xA5;
    private const uint VkLControl = 0xA2;
    private const uint VkRControl = 0xA3;
    private const uint VkEscape = 0x1B;

    private const uint LlKfExtended = 0x01;
    private const uint AltGrCtrlScan = 0x21D;
    private const int HoldGraceMs = 120;

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardHookStruct
    {
        public uint VkCode;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public IntPtr DwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    private readonly LowLevelKeyboardProc _proc;
    private readonly object _sync = new();
    private IntPtr _hookId;
    private bool _rightAltDown;
    private bool _isHeld;
    private CancellationTokenSource? _graceCts;

    public bool IsInstalled => _hookId != IntPtr.Zero;
    public bool InterceptEscape { get; set; }

    public event Action? HoldStarted;
    public event Action? HoldEnded;
    public event Action? EscapePressed;

    public PushToTalkHook()
    {
        _proc = HookCallback;
    }

    public bool Install()
    {
        if (_hookId != IntPtr.Zero) return true;

        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        var moduleHandle = GetModuleHandle(curModule?.ModuleName);
        _hookId = SetWindowsHookEx(WhKeyboardLl, _proc, moduleHandle, 0);
        return _hookId != IntPtr.Zero;
    }

    private static bool IsRightAlt(uint vk, uint scan, uint flags)
    {
        bool extended = (flags & LlKfExtended) != 0;
        return vk == VkRMenu || (vk == VkMenu && (extended || (scan & 0xFF) == 0xB8));
    }

    private static bool IsAltKey(uint vk) => vk == VkMenu || vk == VkLMenu || vk == VkRMenu;

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var msg = wParam.ToInt32();
            bool isDown = msg == WmKeyDown || msg == WmSysKeyDown;
            bool isUp = msg == WmKeyUp || msg == WmSysKeyUp;
            var info = Marshal.PtrToStructure<KeyboardHookStruct>(lParam);
            uint vk = info.VkCode;
            uint scan = info.ScanCode;

            bool end = false;

            if (IsAltKey(vk))
            {
                lock (_sync)
                {
                    if (isDown && !_rightAltDown && IsRightAlt(vk, scan, info.Flags))
                    {
                        _rightAltDown = true;
                        StartGraceLocked();
                    }
                    else if (isUp && _rightAltDown && IsRightAlt(vk, scan, info.Flags))
                    {
                        _rightAltDown = false;
                        CancelGraceLocked();
                        if (_isHeld)
                        {
                            _isHeld = false;
                            end = true;
                        }
                    }
                }
            }
            else if (isDown)
            {
                if (vk == VkEscape && InterceptEscape)
                {
                    EscapePressed?.Invoke();
                    return (IntPtr)1;
                }

                bool isCtrl = vk == VkLControl || vk == VkRControl;

                lock (_sync)
                {
                    bool altGrSyntheticCtrl = isCtrl && (scan == AltGrCtrlScan || _rightAltDown);
                    if (!altGrSyntheticCtrl)
                    {
                        if (_isHeld)
                        {
                            return (IntPtr)1;
                        }
                        if (_rightAltDown)
                        {
                            CancelGraceLocked();
                        }
                    }
                }
            }

            if (end) HoldEnded?.Invoke();
        }

        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    private void StartGraceLocked()
    {
        CancelGraceLocked();
        var cts = new CancellationTokenSource();
        _graceCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(HoldGraceMs, cts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            bool start = false;
            lock (_sync)
            {
                if (_rightAltDown && !_isHeld && ReferenceEquals(_graceCts, cts))
                {
                    _isHeld = true;
                    start = true;
                }
            }
            if (start) HoldStarted?.Invoke();
        });
    }

    private void CancelGraceLocked()
    {
        _graceCts?.Cancel();
        _graceCts?.Dispose();
        _graceCts = null;
    }

    public void Dispose()
    {
        if (_hookId != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookId);
            _hookId = IntPtr.Zero;
        }
        lock (_sync)
        {
            CancelGraceLocked();
            _rightAltDown = false;
            _isHeld = false;
        }
    }
}
