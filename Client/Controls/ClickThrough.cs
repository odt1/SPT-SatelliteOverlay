using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace SatelliteOverlay.Client.Controls;

/// <summary>
/// Lets the mouse through an interactive WebOverlay HUD, or takes it again, by its window's style.
/// </summary>
/// <remarks>
/// <para>
/// The flyout is an interactive HUD: it takes the mouse and never the keyboard. During a peek it must let the mouse
/// through, or it would take the mouse movement from the game at the screen's centre, where the game holds the cursor,
/// and the player could not turn (WebOverlay's TROUBLESHOOTING). WebOverlay fixes a HUD's interactivity at creation
/// and its ClickThroughWhenUnfocused skips HUDs, so the style is switched here: WS_EX_LAYERED plus WS_EX_TRANSPARENT,
/// set opaque with SetLayeredWindowAttributes, which is exactly how WebOverlay makes its own display-only composed HUDs
/// (OverlayWindow.cs, the window's creation). The layer is added once and stays; only WS_EX_TRANSPARENT goes on and off.
/// </para>
/// <para>
/// The window belongs to WebOverlay's thread, and changing its style sends it messages and waits for the answer, so
/// the change is made on a worker thread: the game's main thread never waits for the overlay's. The window is found by
/// its class and title among this process's windows (WebOverlay names a window after its overlay). The class is
/// WebOverlayWindow for a composed HUD like this one; WebOverlayHudWindow is only the chroma-key fallback's, and 0.4.0
/// looked for that one alone, so it never found the window and every peek took the mouse.
/// </para>
/// </remarks>
internal sealed class ClickThrough
{
    // OverlayWindow.cs: WindowClassName for composed HUDs and panels, HudWindowClassName for chroma-key HUDs.
    private static readonly string[] Classes = { "WebOverlayWindow", "WebOverlayHudWindow" };

    private readonly string title;
    private readonly object gate = new();
    private IntPtr window;
    private bool wanted = true;
    private bool? applied;
    private bool working;

    internal ClickThrough(string title) => this.title = title;

    /// <summary>The overlay's window once found, else zero. Read from any thread.</summary>
    internal IntPtr Window
    {
        get
        {
            lock (gate)
                return window;
        }
    }

    /// <summary>Whether the window was found and has the style last asked for.</summary>
    internal bool Settled
    {
        get
        {
            lock (gate)
                return applied == wanted && !working;
        }
    }

    /// <summary>Asks for the mouse to pass through (true) or to be taken (false); applied in the background.</summary>
    internal void Want(bool through)
    {
        lock (gate)
        {
            wanted = through;
            if (working || applied == through)
                return;
            working = true;
        }

        Task.Run(Work);
    }

    /// <summary>The window is gone (hidden for real, or the overlay failed): look it up again next time.</summary>
    internal void Forget()
    {
        lock (gate)
        {
            window = IntPtr.Zero;
            applied = null;
        }
    }

    private void Work()
    {
        while (true)
        {
            bool target;
            IntPtr hwnd;
            lock (gate)
            {
                target = wanted;
                hwnd = window;
            }

            if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
                hwnd = Find();
            bool done = hwnd != IntPtr.Zero && Apply(hwnd, target);
            lock (gate)
            {
                window = hwnd;
                if (done)
                    applied = target;
                if (!done || wanted == applied)
                {
                    working = false;
                    return;
                }
            }
        }
    }

    private static bool Apply(IntPtr hwnd, bool through)
    {
        long style = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        long next = through ? style | WS_EX_LAYERED | WS_EX_TRANSPARENT : style & ~WS_EX_TRANSPARENT;
        if (next == style)
            return true;
        bool newLayer = (style & WS_EX_LAYERED) == 0 && (next & WS_EX_LAYERED) != 0;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(next));
        // A layered window shows nothing until its attributes are set; fully opaque, the alpha comes from the page.
        if (newLayer)
            SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);
        return true;
    }

    private IntPtr Find()
    {
        uint process = GetCurrentProcessId();
        IntPtr found = IntPtr.Zero;
        EnumWindows(
            (hwnd, _) =>
            {
                GetWindowThreadProcessId(hwnd, out uint owner);
                if (owner != process)
                    return true;
                var name = new StringBuilder(64);
                GetClassName(hwnd, name, name.Capacity);
                if (Array.IndexOf(Classes, name.ToString()) < 0)
                    return true;
                // InternalGetWindowText sends the window nothing; one character of room more than the title, so a
                // longer title doesn't match by being cut
                var text = new StringBuilder(title.Length + 2);
                if (InternalGetWindowText(hwnd, text, text.Capacity) != title.Length || text.ToString() != title)
                    return true;
                found = hwnd;
                return false;
            },
            IntPtr.Zero
        );
        return found;
    }

    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_LAYERED = 0x00080000;
    private const long WS_EX_TRANSPARENT = 0x00000020;
    private const uint LWA_ALPHA = 0x2;

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder className, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int InternalGetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint colorKey, byte alpha, uint flags);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentProcessId();
}
