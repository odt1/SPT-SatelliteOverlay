// Out-of-game check of what 0.4.1 fixed: does a click in an interactive WebOverlay HUD owned by the game window take
// the keyboard from it, does the mod's FocusShield (Client/Controls/FocusShield.cs, compiled in) stop that and give a
// stolen focus back, and does WS_EX_LAYERED | WS_EX_TRANSPARENT on the WebOverlayWindow let the mouse through while
// the page keeps drawing? Drives the installed Anvil-WebOverlay.dll in a .NET host, with a stand-in game window set as
// WebOverlay's GameWindow and clicks posted to the HUD.
// Modes: none (off screen), onscreen (pixels too), guardfirst, realclick (real clicks, 0.4.2) and cursor (the cursor
// shown over an image cursor, 0.4.3). realclick and cursor move the real mouse for a moment and put it back. Run them
// with WEBVIEW2_USER_DATA_FOLDER set to a scratch folder while the game is up, so the probe gets a browser of its own.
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
    private static HookProc cbtProc;
    private static IntPtr hudWindow;
    private static int vetoed;
    private static int gameKillFocus, gameSetFocus, gameActivateApp;

    [STAThread]
    private static int Main(string[] args)
    {
        bool onScreen = args.Length > 0 && (args[0] == "onscreen" || args[0] == "realclick" || args[0] == "cursor");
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
        // The div has an image cursor, as Satellite's page has its own cursors (cursor mode): 32x32 like Satellite's
        // hand, with the same hotspot.
        hud.LoadHtml("<!doctype html><html><body style='margin:0;background:rgba(0,0,0,0.5)'>"
            + "<input id=f style='position:absolute;left:20px;top:20px;width:200px;height:30px'>"
            + "<div id=d style='position:absolute;left:20px;top:100px;width:200px;height:100px;background:#335;cursor:url(data:image/png;base64," + CursorPng + ") 7 6, pointer'></div>"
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

        if (args.Length > 0 && args[0] == "realclick")
            return RealClick(hud, game);
        if (args.Length > 0 && args[0] == "cursor")
            return CursorCheck(hud, game);

        if (args.Length > 0 && args[0] == "guardfirst")
        {
            // The game's order: guarded before the page ever had the focus.
            SatelliteOverlay.Client.Controls.ForegroundProbe.GameWindow = game;
            SatelliteOverlay.Client.Controls.FocusShield.Guard(hudWindow, hud);
            for (int i = 0; i < 3; i++)
            {
                if (i == 1)
                {
                    // as the mod does: a peek (layered + transparent), then in use (transparent off, layer kept)
                    long style = GetWindowLongPtrW(hudWindow, -20).ToInt64();
                    SetWindowLongPtrW(hudWindow, -20, new IntPtr(style | 0x00080000 | 0x20));
                    SetLayeredWindowAttributes(hudWindow, 0, 255, 2);
                    Pump(300);
                    SetWindowLongPtrW(hudWindow, -20, new IntPtr((style | 0x00080000) & ~0x20L));
                    Pump(300);
                    Console.WriteLine("now layered, ex 0x" + GetWindowLongPtrW(hudWindow, -20).ToString("x"));
                }
                if (i == 2)
                {
                    hud.SetShape(new[] { new OverlayRegion(10, 10, 300, 250) });
                    Pump(300);
                    Console.WriteLine("now shaped too");
                    GetWindowRect(hudWindow, out RECT wr);
                    Console.WriteLine("hit inside the shape (layered, shaped): " + Describe(GetAncestor(WindowFromPoint(new POINT { x = wr.l + 100, y = wr.t + 100 }), 2), game)
                        + "; outside it: " + Describe(GetAncestor(WindowFromPoint(new POINT { x = wr.l + 400, y = wr.t + 350 }), 2), game));
                    long st = GetWindowLongPtrW(hudWindow, -20).ToInt64();
                    SetWindowLongPtrW(hudWindow, -20, new IntPtr(st | 0x20));
                    Pump(200);
                    Console.WriteLine("hit inside the shape (layered, shaped, transparent): " + Describe(GetAncestor(WindowFromPoint(new POINT { x = wr.l + 100, y = wr.t + 100 }), 2), game));
                    SetWindowLongPtrW(hudWindow, -20, new IntPtr(st & ~0x20L));
                    Pump(200);
                    Console.WriteLine("hit inside the shape (back to in use): " + Describe(GetAncestor(WindowFromPoint(new POINT { x = wr.l + 100, y = wr.t + 100 }), 2), game));
                }
                Click(hudWindow, 100, 150);
                Pump(800);
                Click(hudWindow, 60, 35);
                Pump(800);
                SatelliteOverlay.Client.Controls.FocusShield.Watch();
                State("guarded from the start, round " + (i + 1));
                DumpPage();
            }

            SatelliteOverlay.Client.Controls.FocusShield.Remove();
            hud.Dispose();
            Pump(500);
            DestroyWindow(game);
            return 0;
        }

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
        SatelliteOverlay.Client.Controls.FocusShield.Guard(hudWindow, hud);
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

    // Real clicks (SendInput) on the HUD, guarded as 0.4.1 was (every activation refused) and as 0.4.2 is (the mod's
    // FocusShield). Moves the real cursor for a moment and puts it back; clicks only when the HUD is under the point.
    private static int RealClick(IWebOverlay hud, IntPtr game)
    {
        SetWindowPos(game, new IntPtr(-1) /* HWND_TOPMOST */, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 /* NOSIZE NOMOVE NOACTIVATE */);
        SetWindowPos(hudWindow, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        Pump(500);
        GetWindowRect(hudWindow, out RECT hr);
        int x = hr.l + 120, y = hr.t + 150;
        IntPtr under = GetAncestor(WindowFromPoint(new POINT { x = x, y = y }), 2);
        Console.WriteLine("under the click point: " + Describe(under, game));
        if (under != hudWindow)
        {
            Console.WriteLine("not clicking: the HUD is not under the point");
            return 2;
        }

        uint woTid = GetWindowThreadProcessId(hudWindow, out _);
        cbtProc = Cbt;
        IntPtr old = SetWindowsHookExW(5, cbtProc, IntPtr.Zero, woTid);
        RealClickAt(x, y);
        Pump(1500);
        State("real click, every activation refused (0.4.1)");
        Console.WriteLine("  vetoed " + vetoed);
        DumpPage();
        UnhookWindowsHookEx(old);

        SatelliteOverlay.Client.Controls.ForegroundProbe.GameWindow = game;
        SatelliteOverlay.Client.Controls.FocusShield.Guard(hudWindow, hud);
        IntPtr ma = SendMessageW(hudWindow, 0x0021, game, new IntPtr(0x02010001));
        Console.WriteLine("WM_MOUSEACTIVATE answer now " + ma);
        SatelliteOverlay.Client.Controls.FocusShield.TakeReport();
        if (GetAncestor(WindowFromPoint(new POINT { x = x, y = y }), 2) == hudWindow)
            RealClickAt(x, y);
        Pump(1500);
        SatelliteOverlay.Client.Controls.FocusShield.Watch();
        State("real click, FocusShield (0.4.2)");
        Console.WriteLine("  report: " + SatelliteOverlay.Client.Controls.FocusShield.TakeReport());
        DumpPage();

        SatelliteOverlay.Client.Controls.FocusShield.Remove();
        hud.Dispose();
        Pump(500);
        DestroyWindow(game);
        return 0;
    }

    // Which cursor Windows shows over a page element with an image cursor (Satellite's hand): never focused, focused by
    // an unguarded click (0.4.0), and with the mod's FocusShield. Moves the real cursor for a moment and puts it back.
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
            return 2;
        }

        object window = hud.GetType().GetField("window", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(hud);
        FieldInfo controllerField = window?.GetType().GetField("compositionController", BindingFlags.NonPublic | BindingFlags.Instance);
        FieldInfo currentField = window?.GetType().GetField("currentCursor", BindingFlags.NonPublic | BindingFlags.Instance);
        Console.WriteLine("reflection: window " + (window != null) + ", compositionController " + (controllerField != null) + ", currentCursor " + (currentField != null));
        void Hover(string when) { HoverAt(when + ", image cursor", x, y); HoverAt(when + ", text field", hr.l + 60, hr.t + 35); HoverAt(when + ", page background", hr.l + 400, hr.t + 300); }
        void HoverAt(string when, int x, int y)
        {
            GetCursorPos(out POINT before);
            SetCursorPos(x, y);
            Pump(400);
            SetCursorPos(x + 2, y + 1);
            Pump(400);
            GetCursorPos(out POINT at);
            if (at.x != x + 2 || at.y != y + 1)
                Console.WriteLine("  (the cursor is at " + at.x + "," + at.y + ", not on the HUD: this reading is not of the page)");
            var info = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
            GetCursorInfo(ref info);
            IntPtr controller = (IntPtr)controllerField.GetValue(window);
            string page = "";
            if (controller != IntPtr.Zero)
            {
                IntPtr vtable = Marshal.ReadIntPtr(controller);
                var getCursor = Marshal.GetDelegateForFunctionPointer<GetPtr>(Marshal.ReadIntPtr(vtable, 7 * IntPtr.Size));
                var getId = Marshal.GetDelegateForFunctionPointer<GetUInt>(Marshal.ReadIntPtr(vtable, 8 * IntPtr.Size));
                int hrCursor = getCursor(controller, out IntPtr pageCursor);
                int hrId = getId(controller, out uint id);
                page = "; WebView2 says: cursor 0x" + pageCursor.ToString("x") + " (hr 0x" + hrCursor.ToString("x") + "), system id " + id + " (hr 0x" + hrId.ToString("x") + ")"
                    + "; WebOverlay applies 0x" + ((IntPtr)currentField.GetValue(window)).ToString("x");
            }
            Console.WriteLine("[" + when + "] shown 0x" + info.hCursor.ToString("x") + " = " + CursorName(info.hCursor) + page);
            SetCursorPos(before.x, before.y);
            Pump(100);
        }

        Hover("never focused");
        RealClickAt(x, y);
        Pump(800);
        State("after an unguarded click (0.4.0)");
        Hover("focused by the click (0.4.0)");
        SetActiveWindow(game);
        SetFocus(game);
        Pump(300);
        Hover("focus given back to the game");

        SatelliteOverlay.Client.Controls.ForegroundProbe.GameWindow = game;
        SatelliteOverlay.Client.Controls.FocusShield.Guard(hudWindow, hud);
        RealClickAt(x, y);
        Pump(800);
        SatelliteOverlay.Client.Controls.FocusShield.Watch();
        State("after a guarded click");
        Hover("FocusShield");
        Console.WriteLine("  report: " + SatelliteOverlay.Client.Controls.FocusShield.TakeReport());
        DumpPage();

        SatelliteOverlay.Client.Controls.FocusShield.Remove();
        hud.Dispose();
        Pump(500);
        DestroyWindow(game);
        return 0;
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
        }
        return "not a stock cursor (the page's own" + shape + ")";
    }

    [StructLayout(LayoutKind.Sequential)] private struct ICONINFO { public bool icon; public int x, y; public IntPtr mask, color; }
    [StructLayout(LayoutKind.Sequential)] private struct BITMAP { public int type, width, height, widthBytes; public ushort planes, bitsPixel; public IntPtr bits; }
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr icon, out ICONINFO info);
    [DllImport("gdi32.dll")] private static extern int GetObjectW(IntPtr h, int size, out BITMAP bm);

    private delegate int GetPtr(IntPtr self, out IntPtr value);
    private delegate int GetUInt(IntPtr self, out uint value);
    [StructLayout(LayoutKind.Sequential)] private struct CURSORINFO { public int cbSize; public uint flags; public IntPtr hCursor; public POINT pt; }
    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CURSORINFO info);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursorW(IntPtr instance, IntPtr name);

    // Clicks only when the real cursor got to the point and the HUD is under it: a point off screen leaves the cursor at
    // the screen's edge, over whatever else is there.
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

    [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint type; public MOUSEINPUT mi; }
    [DllImport("user32.dll")] private static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);

    private static IntPtr Cbt(int code, IntPtr wParam, IntPtr lParam)
    {
        if ((code == 9 /* HCBT_SETFOCUS */ || code == 5 /* HCBT_ACTIVATE */) && wParam != IntPtr.Zero
            && (wParam == hudWindow || GetAncestor(wParam, 2) == hudWindow))
        {
            Interlocked.Increment(ref vetoed);
            Console.WriteLine("  [cbt] vetoed " + (code == 9 ? "SETFOCUS" : "ACTIVATE fMouse=" + Marshal.ReadInt32(lParam)) + " to 0x" + wParam.ToString("x") + " " + ClassOf(wParam));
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
