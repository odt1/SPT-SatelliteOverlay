using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using WebOverlay;

namespace SatelliteOverlay.Client.Controls;

/// <summary>
/// Keeps the keyboard with the game while the flyout's page is clicked.
/// </summary>
/// <remarks>
/// <para>
/// WebOverlay's windows are owned by the game window, and Windows joins the input state of two threads whose windows
/// are owner and owned: WebOverlay's thread and the game's main thread share one keyboard focus and one active window.
/// Two things then take the keyboard from the game when the flyout is clicked, and either leaves the player with no
/// controls (0.4.0, 2026-11-30):
/// </para>
/// <list type="bullet">
/// <item>The browser asks for the keyboard focus on every mouse press, for the small input window it keeps inside the
/// HUD, and gets it: the HUD becomes the active window and the game is told it lost the focus (WM_ACTIVATEAPP, which
/// Unity treats as being in the background). Seen outside the game with WebOverlay 1.12.0 and a stand-in game
/// window.</item>
/// <item>Windows activates a window that is clicked unless its WM_MOUSEACTIVATE answer says not to. WebOverlay leaves
/// that message to DefWindowProc. Refusing that activation instead is no answer: Windows then drops the click, which
/// is what 0.4.1 did (the flyout took no clicks at all).</item>
/// </list>
/// <para>
/// So the flyout's window is subclassed to answer WM_MOUSEACTIVATE with MA_NOACTIVATE, as windows that are clicked but
/// never activated do (the on-screen keyboard); the click is delivered and nothing is activated. A computer-based
/// training hook (WH_CBT) on WebOverlay's thread refuses the browser's focus and any activation of the flyout that is
/// not a click; activation by a click is let through, so it can never cost a click, and <see cref="Watch"/> takes it
/// back. Both run on WebOverlay's thread, so they only count; the main thread reports (<see cref="TakeReport"/>). Both
/// are installed from the main thread, which lives as long as the game: a hook ends with the thread that set it.
/// </para>
/// <para>
/// <see cref="Watch"/> is the safety net: should the keyboard reach the flyout anyway, it is given back to the game
/// window once per frame, and the log says so.
/// </para>
/// <para>
/// The subclass also shows the page's own cursor (Satellite draws its own arrow and hands). In a glass HUD the browser
/// has no window of its own to set the cursor on, so WebOverlay sets it, and only to the stock Windows cursor a page
/// asks for: an image cursor reaches it as none, and it shows the Windows arrow. Up to 0.3.x the flyout was a panel,
/// where the browser sets its cursors itself; the arrow came with the glass HUD (0.4.0, seen in game with 0.4.2). So
/// WM_SETCURSOR is answered with the cursor the browser says it should be
/// (ICoreWebView2CompositionController.get_Cursor, on WebOverlay's thread: elsewhere it fails with UI_E_WRONG_THREAD).
/// WebOverlay keeps the controller out of its API: it is read from WebOverlay's private fields, and if they are not
/// found the flyout keeps WebOverlay's arrow.
/// </para>
/// </remarks>
internal static class FocusShield
{
    private const int WH_CBT = 5;
    private const int HCBT_ACTIVATE = 5;
    private const int HCBT_SETFOCUS = 9;
    private const int GWLP_WNDPROC = -4;
    private const uint WM_SETCURSOR = 0x0020;
    private const uint WM_MOUSEACTIVATE = 0x0021;
    private const int MA_NOACTIVATE = 3;
    private const int HTCLIENT = 1;
    private const uint GA_ROOT = 2;

    // ICoreWebView2CompositionController: IUnknown's three, get/put_RootVisualTarget, SendMouseInput,
    // SendPointerInput, then get_Cursor (WebOverlay calls get_SystemCursorId, the next one, as 8).
    private const int GetCursorSlot = 7;

    // Kept in static fields: the delegates must outlive the hook and the subclass, or the native side calls freed code.
    private static readonly HookProc Proc = OnCbt;
    private static readonly WndProc Subclass = OnMessage;
    private static readonly IntPtr SubclassPointer = Marshal.GetFunctionPointerForDelegate(Subclass);

    private static IntPtr hook;
    private static uint hookedThread;
    private static IntPtr guarded;
    private static IntPtr subclassed;
    private static IntPtr previousProc;
    private static int focusRefused;
    private static int activationRefused;
    private static int clickActivations;
    private static int clicksNotActivating;
    private static int givenBack;
    private static bool failedWarned;

    // WebOverlay's own window object behind the flyout, and its composition controller field; the controller is read
    // on WebOverlay's thread, in WM_SETCURSOR, where WebOverlay sets and releases it.
    private static object page;
    private static FieldInfo controllerField;
    private static IntPtr getCursorEntry;
    private static GetCursorMethod getCursor;
    private static int cursorFailures;
    private static bool cursorWarned;

    /// <summary>
    /// Guards this window (the flyout's, of <paramref name="overlay"/>): installs the hook on its thread and the
    /// subclass on the window, once each. Call on the main thread.
    /// </summary>
    internal static void Guard(IntPtr window, IWebOverlay overlay)
    {
        if (window == IntPtr.Zero)
            return;
        Interlocked.Exchange(ref guarded, window);
        FindPage(overlay);
        SubclassWindow(window);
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
            Warn(
                $"flyout: the focus hook could not be installed (error {Marshal.GetLastWin32Error()}); a click in the flyout may take the keyboard from the game, and the mod gives it back."
            );
            return;
        }

        hookedThread = thread;
        Plugin.Log.LogInfo(
            "flyout: clicks in it don't take the keyboard from the game (focus hook on WebOverlay's thread"
                + (subclassed == window ? ", clicks answered as not activating)" : ")")
                + (subclassed == window && Volatile.Read(ref page) != null ? "; it shows the page's own cursor" : "")
        );
    }

    private static void FindPage(IWebOverlay overlay)
    {
        object found = null;
        FieldInfo field = null;
        try
        {
            const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
            found = overlay?.GetType().GetField("window", Private)?.GetValue(overlay);
            field = found?.GetType().GetField("compositionController", Private);
        }
        catch
        {
            // as not found
        }

        if (field == null || field.FieldType != typeof(IntPtr))
        {
            found = null;
            WarnCursor("WebOverlay's browser was not found behind the flyout");
        }

        controllerField = field;
        Volatile.Write(ref page, found);
    }

    private static void SubclassWindow(IntPtr window)
    {
        if (subclassed == window)
            return;
        // The previous procedure is known before ours is in: a message can arrive the moment it is.
        IntPtr previous = GetWindowLongPtrW(window, GWLP_WNDPROC);
        if (previous == IntPtr.Zero)
            return;
        if (previous == SubclassPointer)
        {
            subclassed = window;
            return;
        }
        Interlocked.Exchange(ref previousProc, previous);
        IntPtr replaced = SetWindowLongPtrW(window, GWLP_WNDPROC, SubclassPointer);
        if (replaced == IntPtr.Zero)
        {
            Warn(
                $"flyout: its window could not be told to take clicks without activating (error {Marshal.GetLastWin32Error()}); a click may take the keyboard, and the mod gives it back."
            );
            return;
        }

        if (replaced != previous)
            Interlocked.Exchange(ref previousProc, replaced);
        subclassed = window;
    }

    /// <summary>
    /// What happened since the last report, for the log line of a closed flyout; null when nothing did. Main thread.
    /// </summary>
    internal static string TakeReport()
    {
        int focus = Interlocked.Exchange(ref focusRefused, 0);
        int activation = Interlocked.Exchange(ref activationRefused, 0);
        int clickActivated = Interlocked.Exchange(ref clickActivations, 0);
        int clicks = Interlocked.Exchange(ref clicksNotActivating, 0);
        if (focus + activation + clickActivated + clicks == 0)
            return null;
        return $"{clicks} clicks taken without activating, {focus} focus and {activation} activation requests refused"
            + (clickActivated > 0 ? $", {clickActivated} activations by a click let through" : "");
    }

    /// <summary>
    /// Gives the keyboard back to the game window if the flyout has it. Call on the main thread, once per frame in a
    /// raid.
    /// </summary>
    internal static void Watch()
    {
        if (Volatile.Read(ref cursorFailures) > 0)
            WarnCursor("reading the page's cursor failed");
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
    internal static void Forget()
    {
        Interlocked.Exchange(ref guarded, IntPtr.Zero);
        Volatile.Write(ref page, null);
        subclassed = IntPtr.Zero;
    }

    internal static void Remove()
    {
        IntPtr window = subclassed;
        if (window != IntPtr.Zero && GetWindowLongPtrW(window, GWLP_WNDPROC) == SubclassPointer)
            SetWindowLongPtrW(window, GWLP_WNDPROC, previousProc);
        Forget();
        if (hook != IntPtr.Zero)
            UnhookWindowsHookEx(hook);
        hook = IntPtr.Zero;
    }

    private static IntPtr OnMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (message == WM_MOUSEACTIVATE)
        {
            Interlocked.Increment(ref clicksNotActivating);
            return new IntPtr(MA_NOACTIVATE);
        }

        if (message == WM_SETCURSOR && (lParam.ToInt64() & 0xFFFF) == HTCLIENT && hwnd == Volatile.Read(ref guarded))
        {
            IntPtr cursor = PageCursor();
            if (cursor != IntPtr.Zero)
            {
                SetCursor(cursor);
                return new IntPtr(1);
            }
        }

        return CallWindowProcW(Volatile.Read(ref previousProc), hwnd, message, wParam, lParam);
    }

    /// <summary>The cursor the browser says the page wants, or zero. WebOverlay's thread.</summary>
    private static IntPtr PageCursor()
    {
        object window = Volatile.Read(ref page);
        if (window == null)
            return IntPtr.Zero;
        try
        {
            var controller = (IntPtr)controllerField.GetValue(window);
            if (controller == IntPtr.Zero)
                return IntPtr.Zero;
            IntPtr entry = Marshal.ReadIntPtr(Marshal.ReadIntPtr(controller), GetCursorSlot * IntPtr.Size);
            if (entry != getCursorEntry)
            {
                getCursor = (GetCursorMethod)Marshal.GetDelegateForFunctionPointer(entry, typeof(GetCursorMethod));
                getCursorEntry = entry;
            }

            return getCursor(controller, out IntPtr cursor) == 0 ? cursor : IntPtr.Zero;
        }
        catch
        {
            // WebOverlay's arrow from now on; the main thread logs it
            Volatile.Write(ref page, null);
            Interlocked.Increment(ref cursorFailures);
            return IntPtr.Zero;
        }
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
                    if (code == HCBT_SETFOCUS)
                    {
                        Interlocked.Increment(ref focusRefused);
                        return new IntPtr(1);
                    }

                    // CBTACTIVATESTRUCT.fMouse: activated by a click. Refused, Windows would drop the click.
                    if (lParam != IntPtr.Zero && Marshal.ReadInt32(lParam) != 0)
                        Interlocked.Increment(ref clickActivations);
                    else
                    {
                        Interlocked.Increment(ref activationRefused);
                        return new IntPtr(1);
                    }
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

    private static void Warn(string message)
    {
        if (failedWarned)
            return;
        failedWarned = true;
        Plugin.Log.LogWarning(message);
    }

    private static void WarnCursor(string why)
    {
        if (cursorWarned)
            return;
        cursorWarned = true;
        Plugin.Log.LogWarning($"flyout: {why}; it shows the Windows arrow instead of the page's own cursor");
    }

    private static string ClassOf(IntPtr window)
    {
        if (window == IntPtr.Zero)
            return "own";
        var name = new StringBuilder(64);
        GetClassName(window, name, name.Capacity);
        return name.ToString();
    }

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    private delegate IntPtr WndProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetCursorMethod(IntPtr self, out IntPtr cursor);

    [DllImport("user32.dll")]
    private static extern IntPtr SetCursor(IntPtr cursor);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int id, HookProc proc, IntPtr module, uint thread);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int index);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtrW(IntPtr hwnd, int index, IntPtr value);

    [DllImport("user32.dll")]
    private static extern IntPtr CallWindowProcW(IntPtr previous, IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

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
