using System.Runtime.InteropServices;

namespace Dicta;

internal static class TextInserter
{
    private const uint InputKeyboard = 1;
    private const uint KeyEventFKeyUp = 0x0002;
    private const uint KeyEventFUnicode = 0x0004;
    private const ushort VkControl = 0x11;
    private const ushort VkV = 0x56;
    private const ushort VkBack = 0x08;

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public KeyboardInput Ki;
        [FieldOffset(0)] public MouseInput Mi;
        [FieldOffset(0)] public HardwareInput Hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort WVk;
        public ushort WScan;
        public uint DwFlags;
        public uint Time;
        public IntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx, Dy;
        public uint MouseData, DwFlags, Time;
        public IntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HardwareInput
    {
        public uint UMsg;
        public ushort WParamL, WParamH;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, Input[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    public static async Task InsertAsync(string text, IntPtr targetHwnd)
    {
        if (string.IsNullOrEmpty(text)) return;

        if (targetHwnd != IntPtr.Zero && GetForegroundWindow() != targetHwnd)
        {
            SetForegroundWindow(targetHwnd);
            await Task.Delay(35);
        }

        string? previousText = null;
        bool hadText = false;
        bool pasted = false;

        try
        {
            if (System.Windows.Clipboard.ContainsText())
            {
                hadText = true;
                previousText = System.Windows.Clipboard.GetText();
            }

            System.Windows.Clipboard.SetText(text);
            await Task.Delay(25);
            SendCtrlV();
            pasted = true;
            await Task.Delay(160);
        }
        catch (Exception ex)
        {
            AppLog.Write("Warn", $"Clipboard paste failed, falling back to Unicode typing: {ex.Message}");
        }
        finally
        {
            if (pasted)
            {
                try
                {
                    if (hadText && previousText is not null)
                        System.Windows.Clipboard.SetText(previousText);
                    else if (!hadText)
                        System.Windows.Clipboard.Clear();
                }
                catch
                {
                }
            }
        }

        if (!pasted)
        {
            SendUnicodeText(text);
        }
    }

    public static async Task ReplaceSuffixAsync(int deleteCount, string appendText, IntPtr targetHwnd)
    {
        if (deleteCount <= 0 && string.IsNullOrEmpty(appendText))
            return;

        if (targetHwnd != IntPtr.Zero && GetForegroundWindow() != targetHwnd)
        {
            SetForegroundWindow(targetHwnd);
            await Task.Delay(25);
        }

        if (deleteCount > 0)
        {
            SendBackspaces(deleteCount);
            if (!string.IsNullOrEmpty(appendText))
                await Task.Delay(12);
        }

        if (!string.IsNullOrEmpty(appendText))
        {
            if (appendText.Length <= 28 && !appendText.Contains('\n'))
                SendUnicodeText(appendText);
            else
                await InsertAsync(appendText, targetHwnd);
        }
    }

    public static async Task DeleteCharsAsync(int count, IntPtr targetHwnd)
    {
        if (count <= 0) return;
        await ReplaceSuffixAsync(count, string.Empty, targetHwnd);
    }

    private static void SendBackspaces(int count)
    {
        var inputs = new List<Input>(count * 2);
        for (int i = 0; i < count; i++)
        {
            inputs.Add(Key(VkBack, 0, 0));
            inputs.Add(Key(VkBack, 0, KeyEventFKeyUp));
        }
        SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<Input>());
    }

    private static void SendCtrlV()
    {
        var inputs = new Input[]
        {
            Key(VkControl, 0, 0),
            Key(VkV, 0, 0),
            Key(VkV, 0, KeyEventFKeyUp),
            Key(VkControl, 0, KeyEventFKeyUp)
        };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
    }

    private static void SendUnicodeText(string text)
    {
        var inputs = new List<Input>(text.Length * 2);
        foreach (char ch in text)
        {
            inputs.Add(Key(0, ch, KeyEventFUnicode));
            inputs.Add(Key(0, ch, KeyEventFUnicode | KeyEventFKeyUp));
        }
        SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<Input>());
    }

    private static Input Key(ushort vk, ushort scan, uint flags) => new()
    {
        Type = InputKeyboard,
        Data = new InputUnion
        {
            Ki = new KeyboardInput
            {
                WVk = vk,
                WScan = scan,
                DwFlags = flags,
                Time = 0,
                DwExtraInfo = IntPtr.Zero
            }
        }
    };
}
