using System;
using System.Runtime.InteropServices;
using System.Text;

namespace SatelliteOverlay.Client.Controls;

/// <summary>
/// Which window has the keyboard: the game's, one of this process's overlays, or another program's.
/// </summary>
/// <remarks>
/// From ModProfiler's ForegroundProbe (maschine34675, MIT). The game window is the visible, unowned UnityWndClass
/// window of the main thread, so the first call must come from the main thread.
/// </remarks>
internal static class ForegroundProbe
{
    private static bool resolved;
    private static IntPtr gameWindow;
    private static uint processId;

    internal static IntPtr GameWindow
    {
        get
        {
            if (!resolved)
                Resolve();
            return gameWindow;
        }
    }

    internal static IntPtr Foreground => GetForegroundWindow();

    internal static bool GameInFront =>
        GameWindow != IntPtr.Zero && GetForegroundWindow() == gameWindow;

    /// <summary>
    /// This process's window of that title has the keyboard: one overlay in particular, as WebOverlay names each
    /// overlay's window after its title. Other mods' overlays (ModProfiler's window, say) don't count.
    /// </summary>
    internal static bool InFront(string title)
    {
        IntPtr game = GameWindow;
        IntPtr foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero || foreground == game)
            return false;
        GetWindowThreadProcessId(foreground, out uint owner);
        if (owner != processId)
            return false;
        // InternalGetWindowText reads the stored title and sends the window nothing (GetWindowText would send
        // WM_GETTEXT to the overlay's thread and wait for it). One character of room more than the title, so a longer
        // title doesn't match by being cut.
        var text = new StringBuilder(title.Length + 2);
        int length = InternalGetWindowText(foreground, text, text.Capacity);
        return length == title.Length && text.ToString() == title;
    }

    /// <summary>The game or one of its overlays is in front, as opposed to another program.</summary>
    internal static bool OursInFront
    {
        get
        {
            if (!resolved)
                Resolve();
            IntPtr foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero)
                return false;
            GetWindowThreadProcessId(foreground, out uint owner);
            return owner == processId;
        }
    }

    /// <summary>Gives the keyboard back to the game. Safe from any thread.</summary>
    internal static bool FocusGame()
    {
        IntPtr game = gameWindow;
        return game != IntPtr.Zero && SetForegroundWindow(game);
    }

    private static void Resolve()
    {
        resolved = true;
        processId = GetCurrentProcessId();
        EnumThreadWindows(
            GetCurrentThreadId(),
            (hwnd, param) =>
            {
                var className = new StringBuilder(256);
                GetClassName(hwnd, className, className.Capacity);
                if (className.ToString() != "UnityWndClass")
                    return true;
                if (
                    !IsWindowVisible(hwnd)
                    || GetWindow(
                        hwnd,
                        4 /* GW_OWNER */
                    ) != IntPtr.Zero
                )
                    return true;
                gameWindow = hwnd;
                return false;
            },
            IntPtr.Zero
        );
        if (gameWindow == IntPtr.Zero)
            Plugin.Log.LogWarning(
                "the game window was not found; the flyout cannot hand the keyboard back after a peek."
            );
    }

    private delegate bool EnumThreadWindowsProc(IntPtr hwnd, IntPtr param);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool EnumThreadWindows(
        uint threadId,
        EnumThreadWindowsProc callback,
        IntPtr param
    );

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder className, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int InternalGetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint command);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentProcessId();
}
