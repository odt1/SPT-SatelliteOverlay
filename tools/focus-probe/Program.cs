// Out-of-game check of the WebOverlay 1.13.0+ interactive HUD contracts SatelliteOverlay relies on:
// StartHidden (loads while hidden without showing), SetShape and SetClickThrough remembered before the window exists,
// runtime SetClickThrough(true/false), non-activating clicks keeping the keyboard with the stand-in game window, and
// CSS image cursors. Drives Anvil-WebOverlay.dll in a .NET host with a stand-in game window set as WebOverlay's
// OverlayHost.GameWindow.
// Modes: none (off screen), onscreen (hit-testing and pixels too), realclick (real SendInput clicks) and cursor (real
// mouse hover over an image cursor). realclick and cursor move the real mouse briefly and put it back, so never run
// them while playing. With the game running, set WEBVIEW2_USER_DATA_FOLDER to a scratch folder first.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using WebOverlay;

internal static class Program
{
    // A white disc in a black ring, 32x32, drawn for the probe.
    private const string CursorPng =
        "iVBORw0KGgoAAAANSUhEUgAAACAAAAAgCAYAAABzenr0AAAAX0lEQVR42u2WQQoAIAzD9v9PKx4FYTjL1kkDnpODaM0aMiqE3skTLzJCNqEHOuJKjo4IyZERYfkhIl/+GqGA0gCYnCJCd6BtQPlLSPEXlP+GFHuAYhFRbEKaVSyE+JsJtWRrzet0IpIAAAAASUVORK5CYII=";

    private static readonly List<string> pageLog = new();
    private static WndProc gameProc;
    private static IntPtr hudWindow;
    private static int gameKillFocus, gameSetFocus, gameActivateApp;

    [STAThread]
    private static int Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0] : "offscreen";
        bool onScreen = mode == "onscreen" || mode == "realclick" || mode == "cursor";
        Type host = typeof(WebOverlays).Assembly.GetType("WebOverlay.OverlayHost");
        host.GetField("LogInfo", BindingFlags.NonPublic | BindingFlags.Static)
            .SetValue(null, (Action<string>)(l => Console.WriteLine("[wo] " + l)));
        host.GetField("LogWarning", BindingFlags.NonPublic | BindingFlags.Static)
            .SetValue(null, (Action<string>)(l => Console.WriteLine("[wo warn] " + l)));

        int sw = GetSystemMetrics(0), sh = GetSystemMetrics(1);
        IntPtr game = CreateGame(onScreen ? sw - 620 : -12000, onScreen ? sh - 520 : 100, 600, 400);
        host.GetProperty("GameWindow", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, game);
        SetActiveWindow(game);
        SetFocus(game);
        Pump(200);
        Console.WriteLine("game 0x" + game.ToString("x") + " main tid " + GetCurrentThreadId());

        bool ready = false, pageLoaded = false, failed = false;
        string hello = null;
        IWebOverlay hud = WebOverlays.Create("FocusProbe HUD", new OverlayOptions
        {
            Transparent = true,
            Interactive = true,
            StartHidden = true,
            Frame = false,
            RememberBounds = false,
            CloseKeys = new int[0],
        });
        hud.Ready += () => ready = true;
        hud.PageLoaded += () => pageLoaded = true;
        hud.Failed += () => failed = true;
        hud.ChannelMessage += (c, p) => { if (c == "probe") hello = p; };
        hud.MessageReceived += m => { lock (pageLog) pageLog.Add(m); };

        // Mirror Flyout.Create: park shape and enable click-through before the window exists.
        hud.SetShape(new[] { new OverlayRegion(0, 0, 0, 0) });
        hud.SetClickThrough(true);
        hud.LoadHtml("<!doctype html><html><body style='margin:0;background:rgba(0,0,0,0.5)'>"
            + "<input id=f style='position:absolute;left:20px;top:20px;width:200px;height:30px'>"
            + "<div id=d style='position:absolute;left:20px;top:100px;width:200px;height:100px;background:#335;cursor:url(data:image/png;base64," + CursorPng + ") 7 6, pointer'></div>"
            + "<script>const s=m=>window.chrome.webview.postMessage(m);"
            + "if(window.overlay) window.overlay.send('probe','hello');"
            + "document.addEventListener('focusin',e=>s('focusin '+e.target.id));"
            + "document.addEventListener('mousedown',e=>s('mousedown '+e.target.id+' hasFocus='+document.hasFocus()));"
            + "document.addEventListener('click',e=>s('click '+e.target.id+' active='+(document.activeElement&&document.activeElement.id)+' hasFocus='+document.hasFocus()));"
            + "</script></body></html>");

        WaitPump(() => (ready && pageLoaded && hello != null) || failed, 25000);
        hudWindow = Find("FocusProbe HUD");
        bool visBeforeShow = hudWindow != IntPtr.Zero && IsWindowVisible(hudWindow);
        long exBeforeShow = hudWindow != IntPtr.Zero ? GetWindowLongPtrW(hudWindow, -20).ToInt64() : 0;
        int rgnBeforeShow = hudWindow != IntPtr.Zero ? GetWindowRgnBox(hudWindow, out _) : -1;
        Console.WriteLine($"before Show: ready={ready} pageLoaded={pageLoaded} failed={failed} hello={hello} vis={visBeforeShow} IsVisible={hud.IsVisible} ex=0x{exBeforeShow:x} rgn={rgnBeforeShow}");
        if (!ready || failed || visBeforeShow || hud.IsVisible || hello != "hello" || rgnBeforeShow != 1 || (exBeforeShow & 0x80020) != 0x80020)
        {
            Console.WriteLine("FAIL: StartHidden / early SetShape / early SetClickThrough check failed");
            Cleanup(hud, game);
            return 1;
        }

        // Show parked (as ShowForRaid does), then shape to a box for peek (still click-through).
        hud.Show();
        Pump(800);
        bool visAfterShow = IsWindowVisible(hudWindow);
        int rgnParked = GetWindowRgnBox(hudWindow, out _);
        hud.SetShape(new[] { new OverlayRegion(10, 10, 300, 250) });
        Pump(400);
        int rgnPeek = GetWindowRgnBox(hudWindow, out _);
        long exPeek = GetWindowLongPtrW(hudWindow, -20).ToInt64();
        Console.WriteLine($"peek: vis={visAfterShow} rgnParked={rgnParked} rgnPeek={rgnPeek} ex=0x{exPeek:x}");

        if (onScreen)
        {
            GetWindowRect(hudWindow, out RECT wr);
            Console.WriteLine("onscreen hit during peek (expect GAME): "
                + Describe(GetAncestor(WindowFromPoint(new POINT { x = wr.l + 100, y = wr.t + 150 }), 2), game));
        }

        // Switch to interactive (as Interact does).
        hud.SetClickThrough(false);
        Pump(400);
        long exInteractive = GetWindowLongPtrW(hudWindow, -20).ToInt64();
        Console.WriteLine($"interactive: ex=0x{exInteractive:x} (layered={(exInteractive & 0x80000) != 0}, transp={(exInteractive & 0x20) != 0})");

        if (mode == "realclick")
            return RealClick(hud, game);
        if (mode == "cursor")
            return CursorCheck(hud, game);

        if (onScreen)
        {
            GetWindowRect(hudWindow, out RECT wr);
            Console.WriteLine("onscreen hit interactive inside shape (expect HUD): "
                + Describe(GetAncestor(WindowFromPoint(new POINT { x = wr.l + 100, y = wr.t + 150 }), 2), game)
                + "; outside shape (expect GAME): "
                + Describe(GetAncestor(WindowFromPoint(new POINT { x = wr.l + 400, y = wr.t + 350 }), 2), game));
            Console.WriteLine("pixel of div: " + Pixel(wr.l + 120, wr.t + 150));
        }

        IntPtr ma = SendMessageW(hudWindow, 0x0021, game, new IntPtr(0x02010001));
        Console.WriteLine("WM_MOUSEACTIVATE=" + ma + " (expect 3 = MA_NOACTIVATE)");

        Click(hudWindow, 60, 35);
        Pump(800);
        Click(hudWindow, 100, 150);
        Pump(800);
        State("after clicks (WebOverlay 1.13.0 native guard)");
        List<string> logCopy = DumpPage();

        hud.SetClickThrough(true);
        Pump(400);
        long exBack = GetWindowLongPtrW(hudWindow, -20).ToInt64();
        Console.WriteLine($"back to click-through: ex=0x{exBack:x}");

        if (onScreen)
        {
            GetWindowRect(hudWindow, out RECT wr);
            Console.WriteLine("onscreen hit after SetClickThrough(true) (expect GAME): "
                + Describe(GetAncestor(WindowFromPoint(new POINT { x = wr.l + 100, y = wr.t + 150 }), 2), game));
            Console.WriteLine("pixel of div while click-through: " + Pixel(wr.l + 120, wr.t + 150));
        }

        bool sawClick = logCopy.Exists(l => l.StartsWith("click f ")) && logCopy.Exists(l => l.StartsWith("click d "));
        bool ok = visAfterShow
            && rgnParked == 1
            && rgnPeek == 2
            && (exPeek & 0x80020) == 0x80020
            && (exInteractive & 0x20) == 0
            && ma.ToInt32() == 3
            && sawClick
            && GetFocus() == game
            && gameKillFocus == 0
            && (exBack & 0x80020) == 0x80020;

        Console.WriteLine($"game messages: WM_KILLFOCUS={gameKillFocus} WM_SETFOCUS={gameSetFocus} WM_ACTIVATEAPP={gameActivateApp}");
        Console.WriteLine(ok ? "PASS" : "FAIL");
        Cleanup(hud, game);
        return ok ? 0 : 1;
    }

    private static int RealClick(IWebOverlay hud, IntPtr game)
    {
        SetWindowPos(game, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        SetWindowPos(hudWindow, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        Pump(500);
        GetWindowRect(hudWindow, out RECT hr);
        int x = hr.l + 120, y = hr.t + 150;
        IntPtr under = GetAncestor(WindowFromPoint(new POINT { x = x, y = y }), 2);
        Console.WriteLine("under click point: " + Describe(under, game));
        if (under != hudWindow)
        {
            Console.WriteLine("not clicking: the HUD is not under the point");
            Cleanup(hud, game);
            return 2;
        }

        RealClickAt(x, y);
        Pump(1000);
        State("after real click");
        List<string> logCopy = DumpPage();
        bool ok = logCopy.Exists(l => l.StartsWith("click d ")) && GetFocus() == game && gameKillFocus == 0;
        Console.WriteLine(ok ? "PASS" : "FAIL");
        Cleanup(hud, game);
        return ok ? 0 : 1;
    }

    private static int CursorCheck(IWebOverlay hud, IntPtr game)
    {
        SetWindowPos(game, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        SetWindowPos(hudWindow, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        Pump(500);
        GetWindowRect(hudWindow, out RECT hr);
        int x = hr.l + 120, y = hr.t + 150;
        if (GetAncestor(WindowFromPoint(new POINT { x = x, y = y }), 2) != hudWindow)
        {
            Console.WriteLine("not hovering: the HUD is not under the point");
            Cleanup(hud, game);
            return 2;
        }

        string HoverAt(string when, int hx, int hy)
        {
            GetCursorPos(out POINT before);
            SetCursorPos(hx, hy);
            Pump(400);
            SetCursorPos(hx + 2, hy + 1);
            Pump(400);
            var info = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
            GetCursorInfo(ref info);
            string name = CursorName(info.hCursor);
            Console.WriteLine("[" + when + "] shown 0x" + info.hCursor.ToString("x") + " = " + name);
            SetCursorPos(before.x, before.y);
            Pump(100);
            return name;
        }

        string img = HoverAt("image cursor", x, y);
        HoverAt("text field", hr.l + 60, hr.t + 35);
        HoverAt("page background", hr.l + 250, hr.t + 200);
        bool ok = img.Contains("32x32");
        Console.WriteLine(ok ? "PASS" : "FAIL");
        Cleanup(hud, game);
        return ok ? 0 : 1;
    }

    private static void Cleanup(IWebOverlay hud, IntPtr game)
    {
        hud.Dispose();
        Pump(400);
        DestroyWindow(game);
    }

    private static string Pixel(int x, int y)
    {
        IntPtr dc = GetDC(IntPtr.Zero);
        uint c = GetPixel(dc, x, y);
        ReleaseDC(IntPtr.Zero, dc);
        return "#" + (c & 0xFF).ToString("x2") + ((c >> 8) & 0xFF).ToString("x2") + ((c >> 16) & 0xFF).ToString("x2") + " at " + x + "," + y;
    }

    private static string CursorName(IntPtr c)
    {
        foreach (var (id, name) in new[] { (32512, "Windows arrow"), (32649, "Windows hand"), (32513, "Windows I-beam") })
            if (c == LoadCursorW(IntPtr.Zero, new IntPtr(id)))
                return name;
        if (c == IntPtr.Zero)
            return "none";
        string shape = "";
        if (GetIconInfo(c, out ICONINFO ii))
        {
            GetObjectW(ii.color != IntPtr.Zero ? ii.color : ii.mask, Marshal.SizeOf<BITMAP>(), out BITMAP bm);
            shape = ", " + bm.width + "x" + bm.height + " hotspot " + ii.x + "," + ii.y;
            if (ii.color != IntPtr.Zero) DeleteObject(ii.color);
            if (ii.mask != IntPtr.Zero) DeleteObject(ii.mask);
        }
        return "not a stock cursor (the page's own" + shape + ")";
    }

    private static void RealClickAt(int x, int y)
    {
        GetCursorPos(out POINT before);
        SetCursorPos(x, y);
        Pump(60);
        GetCursorPos(out POINT at);
        if (at.x != x || at.y != y || GetAncestor(WindowFromPoint(at), 2) != hudWindow)
        {
            Console.WriteLine("not clicking: the cursor is at " + at.x + "," + at.y + ", not on the HUD at " + x + "," + y);
            SetCursorPos(before.x, before.y);
            return;
        }

        var inputs = new INPUT[2];
        inputs[0].type = 0; inputs[0].mi.dwFlags = 0x0002; // LEFTDOWN
        inputs[1].type = 0; inputs[1].mi.dwFlags = 0x0004; // LEFTUP
        SendInput(1, new[] { inputs[0] }, Marshal.SizeOf<INPUT>());
        Pump(80);
        SendInput(1, new[] { inputs[1] }, Marshal.SizeOf<INPUT>());
        Pump(60);
        SetCursorPos(before.x, before.y);
    }

    private static void Click(IntPtr window, int x, int y)
    {
        IntPtr lp = new IntPtr((y << 16) | (x & 0xFFFF));
        PostMessageW(window, 0x0200, IntPtr.Zero, lp);
        Pump(50);
        PostMessageW(window, 0x0201, new IntPtr(1), lp);
        Pump(80);
        PostMessageW(window, 0x0202, IntPtr.Zero, lp);
    }

    private static void State(string when)
    {
        Console.WriteLine("[" + when + "] main thread sees: " + Gui(GetCurrentThreadId()) + "; GetFocus() 0x" + GetFocus().ToString("x") + " " + ClassOf(GetFocus()));
    }

    private static string Gui(uint tid)
    {
        var g = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
        if (!GetGUIThreadInfo(tid, ref g))
            return "GetGUIThreadInfo failed " + Marshal.GetLastWin32Error();
        return "active 0x" + g.active.ToString("x") + " " + ClassOf(g.active) + ", focus 0x" + g.focus.ToString("x") + " " + ClassOf(g.focus)
            + ", capture 0x" + g.capture.ToString("x");
    }

    private static string Describe(IntPtr w, IntPtr game) => w == game ? "GAME" : w == hudWindow ? "HUD" : "0x" + w.ToString("x") + " " + ClassOf(w);

    private static List<string> DumpPage()
    {
        lock (pageLog)
        {
            var copy = new List<string>(pageLog);
            foreach (string l in copy)
                Console.WriteLine("  [page] " + l);
            pageLog.Clear();
            return copy;
        }
    }

    private static string ClassOf(IntPtr w)
    {
        if (w == IntPtr.Zero)
            return "-";
        var sb = new StringBuilder(256);
        GetClassNameW(w, sb, 256);
        return sb.ToString();
    }

    private static IntPtr Find(string title)
    {
        uint pid = (uint)Environment.ProcessId;
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out uint p);
            if (p != pid) return true;
            var sb = new StringBuilder(256);
            InternalGetWindowText(h, sb, 256);
            if (sb.ToString() != title) return true;
            found = h;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    private static IntPtr CreateGame(int x, int y, int w, int h)
    {
        gameProc = (hw, m, wp, lp) =>
        {
            if (m == 0x0008) gameKillFocus++;
            if (m == 0x0007) gameSetFocus++;
            if (m == 0x001C) { gameActivateApp++; Console.WriteLine("  [game] WM_ACTIVATEAPP " + wp); }
            return DefWindowProcW(hw, m, wp, lp);
        };
        var wc = new WNDCLASSEXW
        {
            cbSize = Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(gameProc),
            hInstance = GetModuleHandleW(null),
            lpszClassName = "FocusProbeGame",
            hbrBackground = CreateSolidBrush(0x0000A000),
        };
        RegisterClassExW(ref wc);
        return CreateWindowExW(0x80, "FocusProbeGame", "FocusProbeGame", 0x80000000 | 0x10000000, x, y, w, h,
            IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
    }

    private static void Pump(int ms)
    {
        int end = Environment.TickCount + ms;
        while (Environment.TickCount < end)
        {
            while (PeekMessageW(out MSG msg, IntPtr.Zero, 0, 0, 1))
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
            Thread.Sleep(10);
        }
    }

    private static void WaitPump(Func<bool> done, int ms)
    {
        int end = Environment.TickCount + ms;
        while (!done() && Environment.TickCount < end)
            Pump(50);
    }

    private delegate IntPtr WndProc(IntPtr h, uint m, IntPtr w, IntPtr l);
    private delegate bool EnumProc(IntPtr h, IntPtr p);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public int cbSize; public uint style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string lpszMenuName, lpszClassName; public IntPtr hIconSm;
    }
    [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int l, t, r, b; }
    [StructLayout(LayoutKind.Sequential)] private struct GUITHREADINFO { public int cbSize; public uint flags; public IntPtr active, focus, capture, menuOwner, moveSize, caret; public RECT rc; }
    [StructLayout(LayoutKind.Sequential)] private struct ICONINFO { public bool icon; public int x, y; public IntPtr mask, color; }
    [StructLayout(LayoutKind.Sequential)] private struct BITMAP { public int type, width, height, widthBytes; public ushort planes, bitsPixel; public IntPtr bits; }
    [StructLayout(LayoutKind.Sequential)] private struct CURSORINFO { public int cbSize; public uint flags; public IntPtr hCursor; public POINT pt; }
    [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint type; public MOUSEINPUT mi; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(uint ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string name);
    [DllImport("user32.dll")] private static extern bool PeekMessageW(out MSG msg, IntPtr h, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref MSG msg);
    [DllImport("user32.dll")] private static extern IntPtr SetActiveWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetFocus();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetGUIThreadInfo(uint tid, ref GUITHREADINFO g);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int InternalGetWindowText(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr p);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern int GetWindowRgnBox(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtrW(IntPtr h, int i);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(uint c);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);
    [DllImport("gdi32.dll")] private static extern int GetObjectW(IntPtr h, int size, out BITMAP bm);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr dc, int x, int y);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr icon, out ICONINFO info);
    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CURSORINFO info);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursorW(IntPtr instance, IntPtr name);
    [DllImport("user32.dll")] private static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
}
