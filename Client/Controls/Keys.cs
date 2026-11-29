using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using BepInEx.Configuration;
using UnityEngine;

namespace SatelliteOverlay.Client.Controls;

/// <summary>
/// Keys as Windows sees them, whichever window of the game has the keyboard.
/// </summary>
/// <remarks>
/// Unity hears nothing while an overlay has the keyboard, and a focused overlay reports no key-ups, so the flyout key's
/// hold and release are read from the physical key state instead (GetAsyncKeyState). The same table gives the page
/// the key's KeyboardEvent.code, and lets <see cref="RepressDropped"/> hand Unity back keys it lost while an overlay
/// briefly held the keyboard.
/// </remarks>
internal static class Keys
{
    internal readonly struct Key
    {
        internal Key(KeyCode unity, int vk, string code)
        {
            Unity = unity;
            Vk = vk;
            Code = code;
        }

        internal KeyCode Unity { get; }
        internal int Vk { get; }
        internal string Code { get; }
    }

    private static readonly Dictionary<KeyCode, Key> Table = Build();

    // The keys a player holds while moving, leaning, aiming down a scope and such: the ones worth handing back.
    private static readonly List<Key> GameKeys = new();

    private static Dictionary<KeyCode, Key> Build()
    {
        var table = new Dictionary<KeyCode, Key>();
        void Add(KeyCode unity, int vk, string code) => table[unity] = new Key(unity, vk, code);
        for (int i = 0; i < 26; i++)
            Add(KeyCode.A + i, 0x41 + i, "Key" + (char)('A' + i));
        for (int i = 0; i < 10; i++)
        {
            Add(KeyCode.Alpha0 + i, 0x30 + i, "Digit" + i);
            Add(KeyCode.Keypad0 + i, 0x60 + i, "Numpad" + i);
        }

        for (int i = 0; i < 15; i++)
            Add(KeyCode.F1 + i, 0x70 + i, "F" + (i + 1));
        Add(KeyCode.KeypadPeriod, 0x6E, "NumpadDecimal");
        Add(KeyCode.KeypadDivide, 0x6F, "NumpadDivide");
        Add(KeyCode.KeypadMultiply, 0x6A, "NumpadMultiply");
        Add(KeyCode.KeypadMinus, 0x6D, "NumpadSubtract");
        Add(KeyCode.KeypadPlus, 0x6B, "NumpadAdd");
        Add(KeyCode.Space, 0x20, "Space");
        Add(KeyCode.Tab, 0x09, "Tab");
        Add(KeyCode.Return, 0x0D, "Enter");
        Add(KeyCode.Escape, 0x1B, "Escape");
        Add(KeyCode.Backspace, 0x08, "Backspace");
        Add(KeyCode.CapsLock, 0x14, "CapsLock");
        Add(KeyCode.BackQuote, 0xC0, "Backquote");
        Add(KeyCode.Minus, 0xBD, "Minus");
        Add(KeyCode.Equals, 0xBB, "Equal");
        Add(KeyCode.LeftBracket, 0xDB, "BracketLeft");
        Add(KeyCode.RightBracket, 0xDD, "BracketRight");
        Add(KeyCode.Backslash, 0xDC, "Backslash");
        Add(KeyCode.Semicolon, 0xBA, "Semicolon");
        Add(KeyCode.Quote, 0xDE, "Quote");
        Add(KeyCode.Comma, 0xBC, "Comma");
        Add(KeyCode.Period, 0xBE, "Period");
        Add(KeyCode.Slash, 0xBF, "Slash");
        Add(KeyCode.Insert, 0x2D, "Insert");
        Add(KeyCode.Delete, 0x2E, "Delete");
        Add(KeyCode.Home, 0x24, "Home");
        Add(KeyCode.End, 0x23, "End");
        Add(KeyCode.PageUp, 0x21, "PageUp");
        Add(KeyCode.PageDown, 0x22, "PageDown");
        Add(KeyCode.UpArrow, 0x26, "ArrowUp");
        Add(KeyCode.DownArrow, 0x28, "ArrowDown");
        Add(KeyCode.LeftArrow, 0x25, "ArrowLeft");
        Add(KeyCode.RightArrow, 0x27, "ArrowRight");
        Add(KeyCode.LeftShift, 0xA0, "ShiftLeft");
        Add(KeyCode.RightShift, 0xA1, "ShiftRight");
        Add(KeyCode.LeftControl, 0xA2, "ControlLeft");
        Add(KeyCode.RightControl, 0xA3, "ControlRight");
        Add(KeyCode.LeftAlt, 0xA4, "AltLeft");
        Add(KeyCode.RightAlt, 0xA5, "AltRight");
        // Mouse buttons can be the flyout key too; they have no KeyboardEvent.code, and are never pressed again.
        Add(KeyCode.Mouse2, 0x04, null);
        Add(KeyCode.Mouse3, 0x05, null);
        Add(KeyCode.Mouse4, 0x06, null);
        return table;
    }

    static Keys()
    {
        foreach (Key key in Table.Values)
        {
            if (
                key.Code != null
                && key.Unity != KeyCode.Escape
                && key.Unity != KeyCode.CapsLock
                && key.Unity != KeyCode.Tab
            )
                GameKeys.Add(key);
        }
    }

    internal static bool TryGet(KeyCode unity, out Key key) => Table.TryGetValue(unity, out key);

    /// <summary>Whether the key is down right now, by the physical state; Unity's own when the key isn't in the table.</summary>
    internal static bool Held(KeyCode unity) =>
        Table.TryGetValue(unity, out Key key)
            ? (GetAsyncKeyState(key.Vk) & 0x8000) != 0
            : UnityEngine.Input.GetKey(unity);

    /// <summary>
    /// The shortcut's main key and all its modifiers are down, and, for a new press, Alt is not unless the shortcut
    /// names it.
    /// </summary>
    /// <remarks>
    /// Alt + the key is usually someone else's shortcut (Satellite's own "Open the map" is Alt+M). A press already
    /// going on keeps counting when Alt comes down (free look during a peek). Shift and Ctrl held on top never count
    /// against it: the player may be sprinting or walking slowly while peeking.
    /// </remarks>
    internal static bool Held(KeyboardShortcut shortcut, bool alreadyHeld = false)
    {
        if (shortcut.MainKey == KeyCode.None || !Held(shortcut.MainKey))
            return false;
        bool altNamed = false;
        foreach (KeyCode modifier in shortcut.Modifiers)
        {
            if (!Held(modifier))
                return false;
            altNamed |= modifier == KeyCode.LeftAlt || modifier == KeyCode.RightAlt;
        }

        return alreadyHeld || altNamed || (GetAsyncKeyState(VK_MENU) & 0x8000) == 0;
    }

    private const int VK_MENU = 0x12;

    /// <summary>The shortcut as the page's adapter matches it: KeyboardEvent.code plus modifier flags.</summary>
    internal static string PageJson(KeyboardShortcut shortcut)
    {
        string code = TryGet(shortcut.MainKey, out Key key) ? key.Code : null;
        bool ctrl = false,
            shift = false,
            alt = false;
        foreach (KeyCode modifier in shortcut.Modifiers)
        {
            ctrl |= modifier == KeyCode.LeftControl || modifier == KeyCode.RightControl;
            shift |= modifier == KeyCode.LeftShift || modifier == KeyCode.RightShift;
            alt |= modifier == KeyCode.LeftAlt || modifier == KeyCode.RightAlt;
        }

        return "{\"code\":"
            + (code == null ? "null" : "\"" + code + "\"")
            + ",\"ctrl\":"
            + Bool(ctrl)
            + ",\"shift\":"
            + Bool(shift)
            + ",\"alt\":"
            + Bool(alt)
            + "}";
    }

    private static string Bool(bool value) => value ? "true" : "false";

    /// <summary>
    /// Presses again every key that is physically down but that Unity no longer counts as held, except the ones given.
    /// </summary>
    /// <remarks>
    /// When another window takes the keyboard, Unity may forget the keys held at the time, and once the game has it
    /// back nothing presses them again: a player walking with W held would stop. A synthetic key-down (SendInput, by
    /// scan code) makes Unity count the key as held again; the real key-up follows when the player lets go. Keys Unity
    /// still holds are left alone, so nothing is pressed twice.
    /// </remarks>
    /// <returns>The keys pressed again, for the log; empty when none were.</returns>
    internal static List<KeyCode> RepressDropped(ICollection<KeyCode> except, ISet<KeyCode> already)
    {
        var pressed = new List<KeyCode>();
        foreach (Key key in GameKeys)
        {
            if (except.Contains(key.Unity) || already.Contains(key.Unity))
                continue;
            if ((GetAsyncKeyState(key.Vk) & 0x8000) == 0 || UnityEngine.Input.GetKey(key.Unity))
                continue;
            if (SendKeyDown(key.Vk))
            {
                pressed.Add(key.Unity);
                already.Add(key.Unity);
            }
        }

        return pressed;
    }

    /// <summary>The keys that are physically down, of those the game uses, for the log.</summary>
    internal static List<KeyCode> PhysicallyHeld()
    {
        var held = new List<KeyCode>();
        foreach (Key key in GameKeys)
        {
            if ((GetAsyncKeyState(key.Vk) & 0x8000) != 0)
                held.Add(key.Unity);
        }

        return held;
    }

    /// <summary>The keys Unity counts as held, of those the game uses, for the log.</summary>
    internal static List<KeyCode> UnityHeld()
    {
        var held = new List<KeyCode>();
        foreach (Key key in GameKeys)
        {
            if (UnityEngine.Input.GetKey(key.Unity))
                held.Add(key.Unity);
        }

        return held;
    }

    private static bool SendKeyDown(int vk)
    {
        uint scan = MapVirtualKey((uint)vk, MAPVK_VK_TO_VSC_EX);
        if (scan == 0)
            return false;
        uint flags = KEYEVENTF_SCANCODE;
        if ((scan & 0xFF00) == 0xE000 || (scan & 0xFF00) == 0xE100)
            flags |= KEYEVENTF_EXTENDEDKEY;
        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = 0,
                    wScan = (ushort)(scan & 0xFF),
                    dwFlags = flags,
                    dwExtraInfo = new IntPtr(ExtraInfo),
                },
            },
        };
        return SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>()) == 1;
    }

    // Marks the key-downs this mod sends, should anything want to tell them from the player's own.
    private const int ExtraInfo = 0x5A7E0001;

    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_SCANCODE = 0x0008;
    private const uint MAPVK_VK_TO_VSC_EX = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    // As large as its largest member, MOUSEINPUT, or SendInput rejects the size.
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public MOUSEINPUT mi;

        [FieldOffset(0)]
        public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vk);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint mapType);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);
}
