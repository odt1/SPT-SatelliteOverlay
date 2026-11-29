using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SatelliteOverlay.Client.Controls;

/// <summary>
/// Keeps the keyboard with the game while the flyout's page is clicked.
/// </summary>
/// <remarks>
/// <para>
/// WebOverlay's windows are owned by the game window, and Windows joins the input state of two threads whose windows
/// are owner and owned: WebOverlay's thread and the game's main thread share one keyboard focus. The browser in an
/// interactive HUD asks for that focus on every mouse press, for the small input window it keeps inside the HUD, and
/// gets it: the HUD becomes the active window, the game is told it lost the focus (WM_ACTIVATEAPP, which Unity treats
/// as being in the background) and hears no keys again until something gives the focus back. Seen outside the game
/// with WebOverlay 1.12.0 and a stand-in game window (2026-11-30); in the game it left the player with no controls.
/// </para>
/// <para>
/// A computer-based-training hook (WH_CBT) on WebOverlay's thread is told before that thread moves the focus or
/// activates a window, and may refuse. It refuses both for the flyout's window and the windows inside it, and nothing
/// else: the page still gets the click and focuses its text box, the game keeps the keyboard, and the keys reach the
/// page through the mod (Flyout's key relay). The hook runs on WebOverlay's thread, so it only counts; the main thread
/// reports. It is installed from the main thread, which lives as long as the game: a hook ends with the thread that
/// set it.
/// </para>
/// <para>
/// <see cref="Watch"/> is the safety net: should the focus reach the flyout some other way, it is given back to the
/// game window once per frame, and the log says so.
/// </para>
/// </remarks>
internal static class FocusShield
{
    private const int WH_CBT = 5;
    private const int HCBT_ACTIVATE = 5;
    private const int HCBT_SETFOCUS = 9;
    private const uint GA_ROOT = 2;

    // Kept in a static field: the delegate must outlive the hook, or the native side calls into freed code.
    private static readonly HookProc Proc = OnCbt;
    private static IntPtr hook;
    private static uint hookedThread;
    private static IntPtr guarded;
    private static int refused;
    private static bool refusalReported;
    private static int givenBack;
    private static bool failedWarned;

    /// <summary>Whether the flyout's window is guarded by the hook.</summary>
    internal static bool Installed => hook != IntPtr.Zero;

    /// <summary>
    /// Guards this window (the flyout's) against taking the focus; installs the hook on its thread the first time.
    /// Call on the main thread.
    /// </summary>
    internal static void Guard(IntPtr window)
    {
        if (window == IntPtr.Zero)
            return;
        Interlocked.Exchange(ref guarded, window);
        uint thread = GetWindowThreadProcessId(window, out _);
        if (thread == 0 || (hook != IntPtr.Zero && thread == hookedThread))
            return;
        if (hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
        }

        hook = SetWindowsHookExW(WH_CBT, Proc, IntPtr.Zero, thread);
        if (hook == IntPtr.Zero)
        {
            if (!failedWarned)
            {
                failedWarned = true;
                Plugin.Log.LogWarning(
                    $"flyout: the focus hook could not be installed (error {Marshal.GetLastWin32Error()}); a click in the flyout may take the keyboard from the game, and the mod gives it back."
                );
            }

            return;
        }

        hookedThread = thread;
        Plugin.Log.LogInfo("flyout: clicks in it can't take the keyboard from the game (focus hook on WebOverlay's thread)");
    }

    /// <summary>
    /// Gives the keyboard back to the game window if the flyout has it, and reports what the hook refused. Call on
    /// the main thread, once per frame in a raid.
    /// </summary>
    internal static void Watch()
    {
        // Once, then quiet: a press in the page asks every time, and every refusal is the hook doing its job.
        if (!refusalReported && Volatile.Read(ref refused) > 0)
        {
            refusalReported = true;
            Plugin.Log.LogInfo("flyout: the page asked for the keyboard and was refused; the game keeps it");
        }

        IntPtr window = Volatile.Read(ref guarded);
        if (window == IntPtr.Zero)
            return;
        IntPtr focus = GetFocus();
        IntPtr active = GetActiveWindow();
        bool inFlyout = (focus != IntPtr.Zero && Inside(focus, window)) || active == window;
        if (!inFlyout)
            return;
        IntPtr game = ForegroundProbe.GameWindow;
        if (game == IntPtr.Zero)
            return;
        SetActiveWindow(game);
        SetFocus(game);
        givenBack++;
        if (givenBack <= 3)
            Plugin.Log.LogWarning(
                $"flyout: the keyboard had gone to its {ClassOf(focus)} window; given back to the game"
                    + (givenBack == 3 ? " (not reported again this session)" : "")
            );
    }

    /// <summary>The flyout window is gone: stop guarding it (the hook stays, it refuses nothing then).</summary>
    internal static void Forget() => Interlocked.Exchange(ref guarded, IntPtr.Zero);

    internal static void Remove()
    {
        Forget();
        if (hook != IntPtr.Zero)
            UnhookWindowsHookEx(hook);
        hook = IntPtr.Zero;
    }

    private static IntPtr OnCbt(int code, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if ((code == HCBT_SETFOCUS || code == HCBT_ACTIVATE) && wParam != IntPtr.Zero)
            {
                IntPtr window = Volatile.Read(ref guarded);
                if (window != IntPtr.Zero && Inside(wParam, window))
                {
                    Interlocked.Increment(ref refused);
                    return new IntPtr(1);
                }
            }
        }
        catch
        {
            // never let an exception reach the native caller
        }

        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private static bool Inside(IntPtr window, IntPtr root) =>
        window == root || GetAncestor(window, GA_ROOT) == root;

    private static string ClassOf(IntPtr window)
    {
        if (window == IntPtr.Zero)
            return "own";
        var name = new StringBuilder(64);
        GetClassName(window, name, name.Capacity);
        return name.ToString();
    }

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int id, HookProc proc, IntPtr module, uint thread);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetFocus();

    [DllImport("user32.dll")]
    private static extern IntPtr GetActiveWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr SetActiveWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder className, int maxCount);
}
