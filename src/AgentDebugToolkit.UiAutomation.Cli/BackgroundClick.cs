using System.Windows.Automation;

namespace AgentDebugToolkit.UiAutomation.Cli;

/// <summary>
/// <c>click --background true</c>: acts only through a UI Automation pattern, never activates the
/// target and never sends synthetic input. Some targets take the foreground by themselves when a
/// pattern is invoked, so the previous foreground window is handed back and both facts are reported.
/// A successful call does not prove the effect; the caller verifies it.
/// </summary>
internal static class BackgroundClick
{
    private const int SettleMs = 250;

    /// <summary>Returns null when the element offers no pattern, without doing anything.</summary>
    public static Action? ResolveAction(AutomationElement element, out string method)
    {
        method = "pattern";
        if (element.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke))
        {
            return ((InvokePattern)invoke).Invoke;
        }

        if (element.TryGetCurrentPattern(TogglePattern.Pattern, out var toggle))
        {
            return ((TogglePattern)toggle).Toggle;
        }

        if (element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var item))
        {
            method = "selection-pattern";
            return ((SelectionItemPattern)item).Select;
        }

        return null;
    }

    /// <summary>
    /// Runs the action and, only if the foreground moved from another process to the target's
    /// process, tries to hand it back. A window the person switched to is left alone.
    /// </summary>
    public static (bool FocusTaken, bool? FocusRestored) Run(Action action, int targetPid,
        Func<IntPtr> foreground, Func<IntPtr, int> processId, Func<IntPtr, bool> setForeground, Action settle)
    {
        var before = foreground();
        action();
        settle();

        var after = foreground();
        var taken = before != IntPtr.Zero && after != IntPtr.Zero && after != before
            && processId(after) == targetPid && processId(before) != targetPid;
        if (!taken)
        {
            return (false, null);
        }

        setForeground(before);
        settle();
        return (true, foreground() == before);
    }

    public static (bool FocusTaken, bool? FocusRestored) Run(Action action, int targetPid) => Run(action, targetPid,
        NativeMethods.GetForegroundWindow, NativeMethods.GetProcessId, NativeMethods.SetForegroundWindow,
        () => Thread.Sleep(SettleMs));
}
