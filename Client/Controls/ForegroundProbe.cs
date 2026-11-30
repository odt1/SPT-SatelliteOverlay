using System;
using System.Runtime.InteropServices;
using System.Text;

namespace SatelliteOverlay.Client.Controls;

/// <summary>
/// Whether the game's window has the keyboard, rather than another program or another mod's overlay.
/// </summary>
/// <remarks>
/// From ModProfiler's ForegroundProbe (maschine34675, MIT). The game window is the visible, unowned UnityWndClass
/// window of the main thread, so the first call must come from the main thread. The mod's keys are read from the
/// physical key state, which doesn't care which window has the keyboard, so they count only while the game has it.
/// </remarks>
internal static class ForegroundProbe
{
    private static bool resolved;
    private static IntPtr gameWindow;

    internal static IntPtr GameWindow
    {
        get
        {
            if (!resolved)
                Resolve();
            return gameWindow;
        }
    }

    internal static bool GameInFront =>
        GameWindow != IntPtr.Zero && GetForegroundWindow() == gameWindow;

    /// <summary>
    /// The game window's inside, in pixels: what WebOverlay sizes a HUD to. Unity's Screen size can be smaller, when the
    /// game draws a lower resolution than its window and stretches it (borderless below the desktop's resolution).
    /// </summary>
    internal static bool TryGameSize(out int width, out int height)
    {
        width = 0;
        height = 0;
        IntPtr window = GameWindow;
        if (window == IntPtr.Zero || !GetClientRect(window, out Rect inside))
            return false;
        width = inside.Right - inside.Left;
        height = inside.Bottom - inside.Top;
        return width > 0 && height > 0;
    }

    private static void Resolve()
    {
        resolved = true;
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
            Plugin.Log.LogWarning("the game window was not found; the mod's keys won't work.");
    }

    private delegate bool EnumThreadWindowsProc(IntPtr hwnd, IntPtr param);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool EnumThreadWindows(
        uint threadId,
        EnumThreadWindowsProc callback,
        IntPtr param
    );

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder className, int maxCount);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint command);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
