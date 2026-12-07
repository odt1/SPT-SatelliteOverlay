using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using BepInEx.Configuration;
using UnityEngine;

namespace SatelliteOverlay.Client.Controls;

/// <summary>
/// The keys the mod uses: Unity's KeyCode, the Windows virtual key and the page's KeyboardEvent.code of each.
/// </summary>
/// <remarks>
/// The flyout key's hold and release are read from the physical key state (GetAsyncKeyState), the page is told the
/// key's KeyboardEvent.code, and while the flyout is in use the keys in <see cref="Relayed"/> are passed to the page.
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

    // The keyboard keys the flyout passes to the page while it is in use: all with a KeyboardEvent.code but the
    // modifiers (sent as flags with each key) and Caps Lock.
    private static readonly List<Key> RelayedKeys = RelayedFrom(Table);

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
        Add(KeyCode.KeypadEnter, 0x0D, "NumpadEnter");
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
        // Mouse buttons can be the flyout key too; they have no KeyboardEvent.code and never reach the page.
        Add(KeyCode.Mouse2, 0x04, null);
        Add(KeyCode.Mouse3, 0x05, null);
        Add(KeyCode.Mouse4, 0x06, null);
        return table;
    }

    private static List<Key> RelayedFrom(Dictionary<KeyCode, Key> table)
    {
        var relayed = new List<Key>();
        foreach (Key key in table.Values)
        {
            if (key.Code != null && key.Unity != KeyCode.CapsLock && !IsModifier(key.Unity))
                relayed.Add(key);
        }

        return relayed;
    }

    internal static IReadOnlyList<Key> Relayed => RelayedKeys;

    /// <summary>A mouse button: it has no KeyboardEvent.code, so the page never sees it.</summary>
    internal static bool IsMouse(KeyCode unity) => unity >= KeyCode.Mouse0 && unity <= KeyCode.Mouse6;

    /// <summary>
    /// The page's MouseEvent.button for the middle and side buttons (1 middle, 3 back, 4 forward); -1 for anything
    /// else, the left and right buttons included, which the page must keep.
    /// </summary>
    internal static int PageButton(KeyCode unity) =>
        unity switch
        {
            KeyCode.Mouse2 => 1,
            KeyCode.Mouse3 => 3,
            KeyCode.Mouse4 => 4,
            _ => -1,
        };

    /// <summary>The page's name of the key, or null for a mouse button and keys outside the table.</summary>
    internal static string CodeOf(KeyCode unity) => Table.TryGetValue(unity, out Key key) ? key.Code : null;

    internal static bool IsModifier(KeyCode unity) =>
        unity is KeyCode.LeftShift or KeyCode.RightShift or KeyCode.LeftControl or KeyCode.RightControl
            or KeyCode.LeftAlt or KeyCode.RightAlt;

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

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vk);
}
