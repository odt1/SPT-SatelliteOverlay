// Out-of-game check of what 0.4.1 fixed: does a click in an interactive WebOverlay HUD owned by the game window take
// the keyboard from it, does the mod's FocusShield (Client/Controls/FocusShield.cs, compiled in) stop that and give a
// stolen focus back, and does WS_EX_LAYERED | WS_EX_TRANSPARENT on the WebOverlayWindow let the mouse through while
// the page keeps drawing? Drives the installed Anvil-WebOverlay.dll in a .NET host, with a stand-in game window set as
// WebOverlay's GameWindow and clicks posted to the HUD. Results of 2026-11-30 are in docs/PLAN.md ("0.4.1").
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using WebOverlay;

internal static class Program
{
    private static readonly List<string> pageLog = new();
    private static WndProc gameProc;
    private static HookProc cbtProc;
    private static IntPtr hudWindow;
    private static int vetoed;
    private static int gameKillFocus, gameSetFocus, gameActivateApp;

    [STAThread]
    private static int Main(string[] args)
    {
        bool onScreen = args.Length > 0 && args[0] == "onscreen";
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
        State("before create");

        bool ready = false, failed = false;
        IWebOverlay hud = WebOverlays.Create("FocusProbe HUD", new OverlayOptions
        {
            Transparent = true,
            Interactive = true,
            Frame = false,
            RememberBounds = false,
            CloseKeys = new int[0],
        });
        hud.Ready += () => ready = true;
        hud.Failed += () => failed = true;
        hud.MessageReceived += m => { lock (pageLog) pageLog.Add(m); };
        hud.LoadHtml("<!doctype html><html><body style='margin:0;background:rgba(0,0,0,0.5)'>"
            + "<input id=f style='position:absolute;left:20px;top:20px;width:200px;height:30px'>"
            + "<div id=d style='position:absolute;left:20px;top:100px;width:200px;height:100px;background:#335'></div>"
            + "<script>const s=m=>window.chrome.webview.postMessage(m);"
            + "window.addEventListener('focus',()=>s('window focus'));window.addEventListener('blur',()=>s('window blur'));"
            + "document.addEventListener('focusin',e=>s('focusin '+e.target.id));"
            + "document.addEventListener('mousedown',e=>s('mousedown '+e.target.id+' hasFocus='+document.hasFocus()));"
            + "document.addEventListener('click',e=>s('click '+e.target.id+' active='+(document.activeElement&&document.activeElement.id)+' hasFocus='+document.hasFocus()));"
            + "</script></body></html>");
        WaitPump(() => ready || failed, 25000);
        Console.WriteLine("ready=" + ready + " failed=" + failed);
        if (!ready)
            return 1;
        hud.Show();
        WaitPump(() => (hudWindow = Find("FocusProbe HUD")) != IntPtr.Zero, 5000);
        Pump(1500);
        uint woTid = GetWindowThreadProcessId(hudWindow, out _);
        Console.WriteLine("hud 0x" + hudWindow.ToString("x") + " class " + ClassOf(hudWindow) + " tid " + woTid
            + " owner 0x" + GetWindow(hudWindow, 4).ToString("x") + " ex 0x" + GetWindowLongPtrW(hudWindow, -20).ToString("x"));
        foreach (IntPtr child in Children(hudWindow))
        {
            GetWindowRect(child, out RECT r);
            Console.WriteLine("  child 0x" + child.ToString("x") + " " + ClassOf(child) + " rect " + r.l + "," + r.t + "-" + r.r + "," + r.b
                + " enabled " + IsWindowEnabled(child));
        }
        State("hud shown");
        Console.WriteLine("attached? WebOverlay thread sees: " + Gui(woTid));

        // 1. Click into the input, no hook.
        Click(hudWindow, 60, 35);
        Pump(1500);
        State("after click on the input (no hook)");
        DumpPage();

        // Give the focus back to the game, from the game's thread.
        SetActiveWindow(game);
        SetFocus(game);
        Pump(500);
        State("focus given back");
        DumpPage();

        // 2. The mod's FocusShield: Guard installs the hook; Watch gives back what was taken before.
        SatelliteOverlay.Client.Controls.ForegroundProbe.GameWindow = game;
        Click(hudWindow, 60, 35);
        Pump(1500);
        State("after a click before the guard (stolen again)");
        SatelliteOverlay.Client.Controls.FocusShield.Guard(hudWindow);
        SatelliteOverlay.Client.Controls.FocusShield.Watch();
        Pump(300);
        State("after Guard + Watch");
        Click(hudWindow, 100, 150);
        Pump(1500);
        SatelliteOverlay.Client.Controls.FocusShield.Watch();
        State("after a click on the div (guarded)");
        Click(hudWindow, 60, 35);
        Pump(1500);
        SatelliteOverlay.Client.Controls.FocusShield.Watch();
        State("after a click on the input (guarded)");
        DumpPage();
        IntPtr hook = IntPtr.Zero;

        // 3. Click-through by style on the WebOverlayWindow class.
        GetWindowRect(hudWindow, out RECT hr);
        Console.WriteLine("pixel of the div, interactive: " + Pixel(hr.l + 120, hr.t + 150) + "; beside it: " + Pixel(hr.l + 400, hr.t + 300));
        int cx = (hr.l + hr.r) / 2, cy = (hr.t + hr.b) / 2;
        Console.WriteLine("hit before: " + Describe(GetAncestor(WindowFromPoint(new POINT { x = cx, y = cy }), 2), game));
        long ex = GetWindowLongPtrW(hudWindow, -20).ToInt64();
        SetWindowLongPtrW(hudWindow, -20, new IntPtr(ex | 0x00080000 | 0x20));
        SetLayeredWindowAttributes(hudWindow, 0, 255, 2);
        Pump(300);
        Console.WriteLine("hit layered+transparent: " + Describe(GetAncestor(WindowFromPoint(new POINT { x = cx, y = cy }), 2), game));
        Pump(700);
        Console.WriteLine("pixel of the div, layered+transparent: " + Pixel(hr.l + 120, hr.t + 150));
        SetWindowLongPtrW(hudWindow, -20, new IntPtr((ex | 0x00080000) & ~0x20L));
        Pump(300);
        Console.WriteLine("hit layered only: " + Describe(GetAncestor(WindowFromPoint(new POINT { x = cx, y = cy }), 2), game));
        Pump(700);
        Console.WriteLine("pixel of the div, layered only: " + Pixel(hr.l + 120, hr.t + 150));

        SatelliteOverlay.Client.Controls.FocusShield.Remove();
        Console.WriteLine("game window messages: WM_KILLFOCUS " + gameKillFocus + ", WM_SETFOCUS " + gameSetFocus + ", WM_ACTIVATEAPP " + gameActivateApp);
        hud.Dispose();
        Pump(500);
        DestroyWindow(game);
        return 0;
    }

    private static string Pixel(int x, int y)
    {
        IntPtr dc = GetDC(IntPtr.Zero);
        uint c = GetPixel(dc, x, y);
        ReleaseDC(IntPtr.Zero, dc);
        return "#" + (c & 0xFF).ToString("x2") + ((c >> 8) & 0xFF).ToString("x2") + ((c >> 16) & 0xFF).ToString("x2") + " at " + x + "," + y;
    }

    private static IntPtr Cbt(int code, IntPtr wParam, IntPtr lParam)
    {
        if ((code == 9 /* HCBT_SETFOCUS */ || code == 5 /* HCBT_ACTIVATE */) && wParam != IntPtr.Zero
            && (wParam == hudWindow || GetAncestor(wParam, 2) == hudWindow))
        {
            Interlocked.Increment(ref vetoed);
            Console.WriteLine("  [cbt] vetoed " + (code == 9 ? "SETFOCUS" : "ACTIVATE") + " to 0x" + wParam.ToString("x") + " " + ClassOf(wParam));
            return new IntPtr(1);
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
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

    private static void DumpPage()
    {
        lock (pageLog)
        {
            foreach (string l in pageLog)
                Console.WriteLine("  [page] " + l);
            pageLog.Clear();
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

    private static List<IntPtr> Children(IntPtr parent)
    {
        var list = new List<IntPtr>();
        EnumChildWindows(parent, (h, _) => { list.Add(h); return true; }, IntPtr.Zero);
        return list;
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
        return CreateWindowExW(0x80 /* toolwindow, no taskbar */, "FocusProbeGame", "FocusProbeGame", 0x80000000 | 0x10000000, x, y, w, h,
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
    private delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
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
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr p);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtrW(IntPtr h, int i);
    [DllImport("user32.dll")] private static extern IntPtr SetWindowLongPtrW(IntPtr h, int i, IntPtr v);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookExW(int id, HookProc proc, IntPtr mod, uint tid);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(uint c);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr dc, int x, int y);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
}
