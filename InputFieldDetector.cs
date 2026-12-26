using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace Dicta;

internal static class InputFieldDetector
{
    private const uint GuiCaretBlinking = 0x00000001;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int CbSize;
        public uint Flags;
        public IntPtr HwndActive;
        public IntPtr HwndFocus;
        public IntPtr HwndCapture;
        public IntPtr HwndMenuOwner;
        public IntPtr HwndMoveSize;
        public IntPtr HwndCaret;
        public Rect RcCaret;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetGUIThreadInfo(uint idThread, ref GuiThreadInfo lpgui);

    public static bool TryGetFocusedTextInput(out IntPtr targetHwnd, out string reason)
    {
        targetHwnd = GetForegroundWindow();
        reason = "no_foreground_window";

        if (targetHwnd == IntPtr.Zero)
            return false;

        try
        {
            var threadId = GetWindowThreadProcessId(targetHwnd, out _);
            var info = new GuiThreadInfo { CbSize = Marshal.SizeOf<GuiThreadInfo>() };
            if (GetGUIThreadInfo(threadId, ref info))
            {
                if (info.HwndCaret != IntPtr.Zero || (info.Flags & GuiCaretBlinking) != 0)
                {
                    reason = "caret";
                    return true;
                }
            }
        }
        catch
        {
        }

        try
        {
            var focused = AutomationElement.FocusedElement;
            if (focused is null)
            {
                reason = "no_focused_element";
                return false;
            }

            var current = focused.Current;
            if (!current.IsEnabled)
            {
                reason = "disabled";
                return false;
            }

            var type = current.ControlType;

            if (type == ControlType.Edit || type == ControlType.ComboBox)
            {
                if (IsReadOnlyValue(focused))
                {
                    reason = "readonly_edit";
                    return false;
                }
                reason = $"uia:{type.ProgrammaticName}";
                return true;
            }

            if (type == ControlType.Document)
            {
                if (IsReadOnlyValue(focused))
                {
                    reason = "readonly_document";
                    return false;
                }

                if (focused.TryGetCurrentPattern(ValuePattern.Pattern, out _))
                {
                    reason = "uia:document_value";
                    return true;
                }
                if (focused.TryGetCurrentPattern(TextPattern.Pattern, out _))
                {
                    reason = "uia:document_text";
                    return true;
                }
                if (current.IsKeyboardFocusable &&
                    !string.IsNullOrEmpty(current.ClassName) &&
                    current.ClassName.Contains("Edit", StringComparison.OrdinalIgnoreCase))
                {
                    reason = "uia:document_edit_class";
                    return true;
                }
            }

            if ((type == ControlType.Custom || type == ControlType.Group || type == ControlType.Pane) &&
                focused.TryGetCurrentPattern(ValuePattern.Pattern, out var vpObj) &&
                vpObj is ValuePattern vp && !vp.Current.IsReadOnly)
            {
                reason = $"uia:{type.ProgrammaticName}_value";
                return true;
            }

            reason = $"not_input:{type?.ProgrammaticName ?? "unknown"}";
            return false;
        }
        catch (Exception ex)
        {
            reason = $"uia_error:{ex.GetType().Name}";
            return false;
        }
    }

    private static bool IsReadOnlyValue(AutomationElement element)
    {
        try
        {
            if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var vpObj) &&
                vpObj is ValuePattern vp)
            {
                return vp.Current.IsReadOnly;
            }
        }
        catch
        {
        }
        return false;
    }
}
