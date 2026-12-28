using System.Runtime.InteropServices;
using System.Text;

namespace AgentDebugToolkit.UiAutomation.Cli;

internal sealed class ForegroundActivationException : Exception
{
    public IntPtr TargetHwnd { get; }

    public ForegroundActivationException(string message = "The target window is no longer foreground.", IntPtr targetHwnd = default)
        : base(message)
    {
        TargetHwnd = targetHwnd;
    }
}

internal sealed class InputInjectionException : Exception
{
    public InputInjectionException(string message)
        : base(message)
    {
    }
}

internal sealed class WindowGoneException : Exception
{
    public WindowGoneException(IntPtr hwnd)
        : base($"The target window '0x{hwnd.ToInt64():X}' no longer exists. " +
            "Re-run list-windows --processName <name> to find the new hwnd and pid.")
    {
    }
}

/// <summary>
/// P/Invoke helpers for synthetic input and window queries. See docs/VALIDATION_FINDINGS.md
/// for why synthetic input (rather than UIA InvokePattern/ValuePattern) is the primary
/// interaction mechanism for this class of target application.
/// </summary>
internal static class NativeMethods
{
    [ThreadStatic]
    private static IntPtr expectedForegroundWindow;

    [DllImport("user32.dll", EntryPoint = "SetCursorPos", SetLastError = true)]
    private static extern bool SetCursorPosNative(int x, int y);

    [DllImport("user32.dll", EntryPoint = "GetCursorPos")]
    private static extern bool GetCursorPosNative(out POINT lpPoint);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    /// <summary>
    /// Throws <see cref="InvalidOperationException"/> if the underlying Win32 call fails --
    /// matching the check-and-throw convention <see cref="ScreenshotHelper"/> already uses for
    /// GetWindowRect, the nearest equivalent "read a rect/point, bool success indicator" API in
    /// this codebase, rather than silently returning a fabricated (0,0).
    /// </summary>
    public static (int x, int y) GetCursorPos()
    {
        if (!GetCursorPosNative(out var p))
        {
            throw new InvalidOperationException("GetCursorPos failed.");
        }

        return (p.X, p.Y);
    }

    // SendInput-based mouse button events replace mouse_event (deprecated by Microsoft in favor
    // of SendInput; see https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-mouse_event).
    // Cursor *movement* still goes through SetCursorPos (not deprecated, and simpler than
    // computing SendInput's normalized absolute coordinates against the virtual screen for
    // multi-monitor setups) -- only the button-down/button-up signal itself is migrated.
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public INPUTUNION union;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTUNION
    {
        [FieldOffset(0)]
        public MOUSEINPUT mi;

        [FieldOffset(0)]
        public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_UNICODE = 0x0004;

    private static void SendMouseInput(uint dwFlags)
    {
        var inputs = new INPUT[1];
        inputs[0].type = INPUT_MOUSE;
        inputs[0].union.mi = new MOUSEINPUT
        {
            dx = 0,
            dy = 0,
            mouseData = 0,
            dwFlags = dwFlags,
            time = 0,
            dwExtraInfo = IntPtr.Zero,
        };

        var sent = SendInput(1, inputs, Marshal.SizeOf<INPUT>());
        if (sent != 1)
        {
            throw new InputInjectionException(
                $"SendInput accepted {sent} of 1 mouse events (Win32 error {Marshal.GetLastWin32Error()}).");
        }
    }

    private const uint MOUSEEVENTF_WHEEL = 0x0800;
    private const uint MOUSEEVENTF_HWHEEL = 0x1000;
    private const int WHEEL_DELTA = 120;

    private static void SendMouseWheel(uint dwFlags, int delta)
    {
        var inputs = new INPUT[1];
        inputs[0].type = INPUT_MOUSE;
        inputs[0].union.mi = new MOUSEINPUT
        {
            dx = 0,
            dy = 0,
            mouseData = unchecked((uint)delta),
            dwFlags = dwFlags,
            time = 0,
            dwExtraInfo = IntPtr.Zero,
        };

        var sent = SendInput(1, inputs, Marshal.SizeOf<INPUT>());
        if (sent != 1)
        {
            throw new InputInjectionException(
                $"SendInput accepted {sent} of 1 mouse wheel events (Win32 error {Marshal.GetLastWin32Error()}).");
        }
    }

    /// <summary>
    /// Moves the cursor to (x, y) and sends <paramref name="clicks"/> mouse-wheel notches there,
    /// one per call to SendInput, re-checking the expected foreground window before each. A
    /// positive notch scrolls up (vertical) or right (horizontal), as on a physical wheel. The
    /// window under the point receives the wheel, which is not necessarily the target window.
    /// </summary>
    public static void Scroll(int x, int y, bool horizontal, bool positive, int clicks)
    {
        EnsureExpectedForegroundWindow();
        MoveCursorOrThrow(x, y);
        // SetCursorPos can succeed while a clip rectangle moves the cursor elsewhere, and the user
        // can move the mouse between notches; the wheel goes to the window under the cursor, so
        // stop instead of scrolling something other than the validated point.
        EnsureCursorAt(x, y);
        var flags = horizontal ? MOUSEEVENTF_HWHEEL : MOUSEEVENTF_WHEEL;
        var delta = positive ? WHEEL_DELTA : -WHEEL_DELTA;
        for (var i = 0; i < clicks; i++)
        {
            EnsureExpectedForegroundWindow();
            EnsureCursorAt(x, y);
            SendMouseWheel(flags, delta);
            Thread.Sleep(40);
        }
    }

    private static void EnsureCursorAt(int x, int y)
    {
        var (cursorX, cursorY) = GetCursorPos();
        if (cursorX != x || cursorY != y)
        {
            throw new InputInjectionException(
                $"The cursor is at ({cursorX}, {cursorY}), not the target point ({x}, {y}) " +
                "(moved by the user or clipped); the remaining wheel input was not sent.");
        }
    }

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    public const int SW_RESTORE = 9;

    [DllImport("user32.dll")]
    public static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    public static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam,
        uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

    [DllImport("user32.dll")]
    public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsWindow(IntPtr hWnd);

    public static void EnsureWindowExists(IntPtr hwnd)
    {
        if (!IsWindow(hwnd))
        {
            throw new WindowGoneException(hwnd);
        }
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    public static int GetProcessId(IntPtr hWnd)
    {
        GetWindowThreadProcessId(hWnd, out var pid);
        return (int)pid;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, uint dwAttribute, out int pvAttribute, uint cbAttribute);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(IntPtr hWnd);

    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);

    public const uint PW_CLIENTONLY = 0x00000001;
    public const uint PW_RENDERFULLCONTENT = 0x00000002;

    public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    public const uint MOUSEEVENTF_LEFTUP = 0x0004;
    public const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    public const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    public const uint GW_OWNER = 4;
    public const uint GA_ROOT = 2;
    public const uint SMTO_ABORTIFHUNG = 0x0002;
    public const uint WM_NULL = 0x0000;
    private const uint DWMWA_CLOAKED = 14;

    public static List<IntPtr> EnumerateVisibleTopLevelWindows(int pid)
    {
        var windows = new List<IntPtr>();
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var windowPid);
            if (windowPid == (uint)pid && IsWindowVisible(hwnd))
            {
                windows.Add(hwnd);
            }

            return true;
        }, IntPtr.Zero);
        return windows;
    }

    public static List<(IntPtr Hwnd, int Pid)> EnumerateVisibleTopLevelWindows()
    {
        var windows = new List<(IntPtr Hwnd, int Pid)>();
        EnumWindows((hwnd, _) =>
        {
            if (IsWindowVisible(hwnd))
            {
                GetWindowThreadProcessId(hwnd, out var windowPid);
                if (windowPid > 0 && windowPid <= int.MaxValue)
                {
                    windows.Add((hwnd, (int)windowPid));
                }
            }

            return true;
        }, IntPtr.Zero);
        return windows;
    }

    public static bool IsWindowCloaked(IntPtr hwnd)
    {
        try
        {
            return DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0
                && cloaked != 0;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    public static string GetWindowTitle(IntPtr hwnd)
    {
        var length = GetWindowTextLength(hwnd);
        var text = new StringBuilder(length + 1);
        GetWindowText(hwnd, text, text.Capacity);
        return text.ToString();
    }

    public static string GetWindowClassName(IntPtr hwnd)
    {
        var className = new StringBuilder(256);
        GetClassName(hwnd, className, className.Capacity);
        return className.ToString();
    }

    // --- DPI awareness -----------------------------------------------------------------
    // Declaring per-monitor-v2 DPI awareness (falling back to the legacy per-process API on
    // older Windows builds) must happen once, at process startup, before any window/coordinate
    // work occurs. Without this, Windows silently virtualizes every coordinate this process
    // reads (UIA BoundingRectangle, GetWindowRect) and writes (SetCursorPos/SendInput targets)
    // against a scaled "low-res" virtual desktop on any display that isn't at 100% scale --
    // the root cause of click/type/drag landing on the wrong element on such systems.
    private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetProcessDPIAware();

    /// <summary>
    /// Attempts to declare per-monitor-v2 DPI awareness (Windows 10 1703+). Returns false
    /// (rather than throwing) if the API isn't available on this OS version or the call fails,
    /// so the caller can fall back to <see cref="SetProcessDPIAware"/>.
    /// </summary>
    public static bool TrySetPerMonitorDpiAwareness()
    {
        try
        {
            return SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        }
        catch (EntryPointNotFoundException)
        {
            // SetProcessDpiAwarenessContext doesn't exist on pre-1703 Windows 10 / older OSes.
            return false;
        }
    }

    public static void SetExpectedForegroundWindow(IntPtr targetHwnd)
    {
        expectedForegroundWindow = GetAncestor(targetHwnd, GA_ROOT);
    }

    public static void EnsureExpectedForegroundWindow()
    {
        if (expectedForegroundWindow != IntPtr.Zero
            && GetForegroundWindow() != expectedForegroundWindow)
        {
            throw new ForegroundActivationException(targetHwnd: expectedForegroundWindow);
        }
    }

    public static bool SetCursorPos(int x, int y)
    {
        EnsureExpectedForegroundWindow();
        MoveCursorOrThrow(x, y);
        return true;
    }

    public static void Click(int x, int y)
    {
        EnsureExpectedForegroundWindow();
        MoveCursorOrThrow(x, y);
        SendCheckedMouseButtonPair(MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP, holdMs: 50);
    }

    public static void RightClick(int x, int y)
    {
        EnsureExpectedForegroundWindow();
        MoveCursorOrThrow(x, y);
        SendCheckedMouseButtonPair(MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP, holdMs: 50);
    }

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    /// <summary>
    /// Performs two rapid synthetic left-clicks timed against the OS-configured double-click
    /// threshold (<see cref="GetDoubleClickTime"/>). Uses a shorter per-click button-hold time
    /// (10ms) than a standalone <see cref="Click"/> (50ms), and budgets the inter-click delay so
    /// the full down-to-down round trip -- both clicks' hold time plus the gap between them --
    /// stays safely under the threshold, rather than only budgeting the inter-click gap itself.
    /// This keeps it reliable even on systems with a very short custom-configured double-click
    /// time, where the naive (threshold / N) formula could otherwise leave too little margin
    /// once each click's own hold time is accounted for.
    /// </summary>
    public static void DoubleClick(int x, int y)
    {
        EnsureExpectedForegroundWindow();
        const int clickHoldMs = 10;
        var threshold = (int)GetDoubleClickTime();
        var interClickDelayMs = Math.Max(0, (threshold - 2 * clickHoldMs) / 2);

        MoveCursorOrThrow(x, y);
        SendCheckedMouseButtonPair(MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP, clickHoldMs);

        Thread.Sleep(interClickDelayMs);

        EnsureExpectedForegroundWindow();
        SendCheckedMouseButtonPair(MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP, clickHoldMs);
    }

    /// <summary>
    /// Synthetic mouse drag from (sourceX, sourceY) to (targetX, targetY): presses the left
    /// button at the source, moves through <paramref name="steps"/> interpolated points spread
    /// across <paramref name="durationMs"/> (some drag targets only recognize a drag if they
    /// observe intermediate mouse-move events rather than an instantaneous jump), then releases
    /// at the target.
    /// </summary>
    public static void Drag(int sourceX, int sourceY, int targetX, int targetY, int steps, int durationMs)
    {
        EnsureExpectedForegroundWindow();
        MoveCursorOrThrow(sourceX, sourceY);
        SendMouseInput(MOUSEEVENTF_LEFTDOWN);
        try
        {
            var delayPerStep = steps > 0 ? durationMs / steps : 0;
            for (var i = 1; i <= steps; i++)
            {
                EnsureExpectedForegroundWindow();
                var x = sourceX + (targetX - sourceX) * i / steps;
                var y = sourceY + (targetY - sourceY) * i / steps;
                MoveCursorOrThrow(x, y);
                if (delayPerStep > 0)
                {
                    Thread.Sleep(delayPerStep);
                }
            }

            EnsureExpectedForegroundWindow();
            MoveCursorOrThrow(targetX, targetY);
        }
        finally
        {
            // A button-up must always follow a dispatched button-down, even if focus changed
            // while dragging; otherwise the system can be left believing the button is held.
            SendMouseInput(MOUSEEVENTF_LEFTUP);
        }
    }

    public static void SendText(string text)
    {
        foreach (var character in text)
        {
            EnsureExpectedForegroundWindow();
            SendUnicodeCharacter(character);
        }
    }

    /// <summary>
    /// Sends raw, unescaped SendKeys syntax (e.g. "^a" for Ctrl+A, "{DELETE}", "{ENTER}") to the
    /// currently focused control. Unlike <see cref="SendText"/>, this does NOT escape special
    /// characters — it is the caller's responsibility to pass valid SendKeys syntax. This exists
    /// specifically so key combinations that cannot be expressed as literal text (which SendText
    /// intentionally escapes to prevent) can still be issued.
    /// </summary>
    public static void SendKeysRaw(string keys)
    {
        foreach (var keyUnit in SplitSendKeysUnits(keys))
        {
            EnsureExpectedForegroundWindow();
            System.Windows.Forms.SendKeys.SendWait(keyUnit);
        }
    }

    /// <summary>
    /// Splits a raw SendKeys expression into independently dispatchable units. This allows
    /// foreground validation before each ordinary key, braced key, or shortcut rather than only
    /// before an entire sequence. Parenthesized modifier groups and braced repeat expressions stay
    /// intact because their grammar deliberately represents one grouped SendKeys operation.
    /// </summary>
    private static IEnumerable<string> SplitSendKeysUnits(string keys)
    {
        for (var index = 0; index < keys.Length;)
        {
            var start = index;
            while (index < keys.Length && IsModifier(keys[index]))
            {
                index++;
            }

            if (index == keys.Length)
            {
                throw new ArgumentException("A modifier must be followed by a key.");
            }

            if (keys[index] == '(')
            {
                var depth = 0;
                do
                {
                    if (keys[index] == '(')
                    {
                        depth++;
                    }
                    else if (keys[index] == ')')
                    {
                        depth--;
                    }
                    else if (keys[index] == '{')
                    {
                        index = FindBracedTokenEnd(keys, index);
                        continue;
                    }

                    index++;
                }
                while (index < keys.Length && depth > 0);

                if (depth != 0)
                {
                    throw new ArgumentException("Unbalanced parenthesis in SendKeys syntax.");
                }
            }
            else if (keys[index] == '{')
            {
                index = FindBracedTokenEnd(keys, index);
            }
            else
            {
                index++;
            }

            yield return keys[start..index];
        }
    }

    private static bool IsModifier(char key) => key is '+' or '^' or '%';

    private static int FindBracedTokenEnd(string keys, int start)
    {
        // {}} is SendKeys' escaped literal closing brace. It is the only braced form whose first
        // closing brace is part of the token rather than its terminator.
        if (start + 2 < keys.Length && keys[start + 1] == '}' && keys[start + 2] == '}')
        {
            return start + 3;
        }

        var closeBrace = keys.IndexOf('}', start + 1);
        if (closeBrace < 0)
        {
            throw new ArgumentException("Unbalanced brace in SendKeys syntax.");
        }

        return closeBrace + 1;
    }

    private static void SendUnicodeCharacter(char character)
    {
        var inputs = new[]
        {
            CreateUnicodeKeyboardInput(character, KEYEVENTF_UNICODE),
            CreateUnicodeKeyboardInput(character, KEYEVENTF_UNICODE | KEYEVENTF_KEYUP),
        };
        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent != (uint)inputs.Length)
        {
            if (sent == 1)
            {
                TrySendUnicodeKeyUp(character);
            }

            throw new InputInjectionException(
                $"SendInput accepted {sent} of {inputs.Length} Unicode keyboard events (Win32 error {Marshal.GetLastWin32Error()}).");
        }
    }

    private static INPUT CreateUnicodeKeyboardInput(char character, uint flags)
    {
        return new INPUT
        {
            type = INPUT_KEYBOARD,
            union = new INPUTUNION
            {
                ki = new KEYBDINPUT
                {
                    wVk = 0,
                    wScan = character,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero,
                },
            },
        };
    }

    private static void TrySendUnicodeKeyUp(char character)
    {
        var input = new[] { CreateUnicodeKeyboardInput(character, KEYEVENTF_UNICODE | KEYEVENTF_KEYUP) };
        _ = SendInput(1, input, Marshal.SizeOf<INPUT>());
    }

    private static void MoveCursorOrThrow(int x, int y)
    {
        if (!SetCursorPosNative(x, y))
        {
            throw new InputInjectionException($"SetCursorPos failed (Win32 error {Marshal.GetLastWin32Error()}).");
        }
    }

    private static void SendCheckedMouseButtonPair(uint downFlag, uint upFlag, int holdMs)
    {
        EnsureExpectedForegroundWindow();
        SendMouseInput(downFlag);
        try
        {
            Thread.Sleep(holdMs);
            EnsureExpectedForegroundWindow();
        }
        finally
        {
            // Do not re-check here: releasing a button already sent down is cleanup, not a new
            // target interaction, and must occur even after foreground verification fails.
            SendMouseInput(upFlag);
        }
    }

    public static bool IsResponding(IntPtr hwnd, uint timeoutMs)
    {
        var result = SendMessageTimeout(
            hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero,
            SMTO_ABORTIFHUNG, timeoutMs, out _);
        return result != IntPtr.Zero;
    }
}
