using AgentDebugToolkit.UiAutomation.Cli;
using Xunit;

namespace AgentDebugToolkit.UiAutomation.Tests;

/// <summary>Focus handling only: fake windows, so nothing on the desktop is touched.</summary>
public class BackgroundClickTests
{
    private const int TargetPid = 10;
    private static readonly IntPtr Person = 1;
    private static readonly IntPtr Target = 2;
    private static readonly IntPtr Other = 3;

    private static (bool Taken, bool? Restored, int SetCalls) Run(IntPtr before, IntPtr after, bool allowRestore = true)
    {
        var current = before;
        var setCalls = 0;
        var result = BackgroundClick.Run(() => current = after, TargetPid,
            () => current,
            hwnd => hwnd == Target ? TargetPid : 99,
            hwnd =>
            {
                setCalls++;
                if (allowRestore) current = hwnd;
                return allowRestore;
            },
            () => { });
        return (result.FocusTaken, result.FocusRestored, setCalls);
    }

    [Fact]
    public void UnchangedForegroundIsLeftAlone() => Assert.Equal((false, null, 0), Run(Person, Person));

    [Fact]
    public void TargetTakingFocusIsHandedBack() => Assert.Equal((true, true, 1), Run(Person, Target));

    [Fact]
    public void DeniedHandBackIsReported() => Assert.Equal((true, false, 1), Run(Person, Target, allowRestore: false));

    [Fact]
    public void WindowThePersonSwitchedToIsLeftAlone() => Assert.Equal((false, null, 0), Run(Person, Other));

    [Fact]
    public void TargetAlreadyInFrontIsNotCountedAsTaken() => Assert.Equal((false, null, 0), Run(Target, Target));
}
