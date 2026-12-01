using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal static class Input
{
    [StructLayout(LayoutKind.Sequential)]
    struct MouseData { public int x, y, data; public uint flags, time; public UIntPtr extra; }
    [StructLayout(LayoutKind.Sequential)]
    struct KeyData { public ushort key, scan; public uint flags, time; public UIntPtr extra; }
    [StructLayout(LayoutKind.Explicit)]
    struct Payload { [FieldOffset(0)] public MouseData mouse; [FieldOffset(0)] public KeyData key; }
    [StructLayout(LayoutKind.Sequential)]
    struct Event { public uint type; public Payload data; }
    [DllImport("user32", SetLastError=true)]
    static extern uint SendInput(uint count, Event[] events, int eventSize);
    [DllImport("user32", SetLastError=true)] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32")] static extern bool GetCursorPos(out Point point);
    [DllImport("user32")] static extern short GetAsyncKeyState(int key);

    static Event Mouse(uint flags, int data)
    {
        return new Event { data = new Payload { mouse = new MouseData { flags = flags, data = data } } };
    }

    static Event Key(ushort key, ushort scan, uint flags)
    {
        return new Event { type = 1, data = new Payload { key = new KeyData { key = key, scan = scan, flags = flags } } };
    }

    internal static readonly InputReceipt Receipt = new InputReceipt();
    static void Send(params Event[] events)
    {
        int size = Marshal.SizeOf(typeof(Event));
        Receipt.InFlight = true;
        uint sent = SendInput((uint)events.Length, events, size);
        Receipt.Record(sent, events.Length);
    }

    internal static void ClickVerified(Point expected)
    {
        IdleModifiers();
        Point actual;
        if (!GetCursorPos(out actual) || actual != expected) throw new ActionFault("POINTER_CHANGED", "Pointer moved after row verification. No click sent.");
        Send(Mouse(2, 0), Mouse(4, 0));
        Receipt.Complete = true;
    }

    internal static void IdleModifiers()
    {
        foreach (int vk in new[] { 0x10, 0x11, 0x12, 0x5b, 0x5c, 1, 2 })
            if ((GetAsyncKeyState(vk) & 0x8000) != 0)
                throw new ActionFault("INPUT_BUSY", "A modifier key or mouse button is held. Wait for it to be released.");
    }

    internal static void Move(Point expected)
    {
        Receipt.PointerMayHaveMoved = true;
        if (!SetCursorPos(expected.X, expected.Y)) throw new Win32Exception(Marshal.GetLastWin32Error());
        Point actual;
        if (!GetCursorPos(out actual) || actual != expected) throw new ApplicationException("Cursor did not reach target.");
    }

    static Point Aim(IntPtr window, int x, int y, VisualHint hint)
    {
        var p = Desktop.Hit(window, x, y);
        hint.Aim(p);
        IdleModifiers();
        if (Desktop.Hit(window, x, y) != p) throw new ApplicationException("Window moved. Refresh the screenshot.");
        Move(p);
        if (Desktop.Hit(window, x, y) != p) throw new ApplicationException("Window moved. Refresh the screenshot.");
        return p;
    }

    internal static void Click(IntPtr window, int x, int y, string kind, VisualHint hint)
    {
        if (kind != "left" && kind != "right" && kind != "double") throw new ArgumentException("Use left, right or double.");
        var point = Aim(window, x, y, hint);
        var down = Mouse(kind == "right" ? 8u : 2u, 0);
        var up = Mouse(kind == "right" ? 16u : 4u, 0);
        if (kind == "double") Send(down, up, down, up);
        else Send(down, up);
        Receipt.Complete = true;
        hint.Commit(point, true);
    }

    internal static void Scroll(IntPtr window, int x, int y, int steps, VisualHint hint)
    {
        var point = Aim(window, x, y, hint);
        Send(Mouse(0x0800, steps * 120));
        Receipt.Complete = true;
        hint.Commit(point, false);
    }

    internal static void Drag(IntPtr window, int x, int y, int endX, int endY, VisualHint hint)
    {
        var end = Desktop.Hit(window, endX, endY);
        var start = Desktop.Hit(window, x, y);
        Aim(window, x, y, hint);
        Send(Mouse(2, 0));
        try {
            for (int step = 1; step <= 18; step++) {
                int nextX = x + (endX - x) * step / 18;
                int nextY = y + (endY - y) * step / 18;
                var point = Desktop.Hit(window, nextX, nextY);
                if (point.X != start.X + (end.X - start.X) * step / 18 ||
                    point.Y != start.Y + (end.Y - start.Y) * step / 18)
                    throw new ApplicationException("Window moved while dragging.");
                if (Desktop.Hit(window, nextX, nextY) != point)
                    throw new ApplicationException("Window moved while dragging.");
                Move(point);
                Thread.Sleep(12);
            }
        }
        finally { Send(Mouse(4, 0)); }
        Receipt.Complete = true;
        hint.Commit(end, false);
    }

    static ushort ParseKey(string value)
    {
        switch (value.ToUpperInvariant()) {
            case "CTRL": return 0x11;
            case "ALT": return 0x12;
            case "SHIFT": return 0x10;
            case "WIN": return 0x5b;
            case "ESC": return 0x1b;
            case "BACKSPACE": return 0x08;
        }
        Keys parsed;
        if (value.Length == 1 && value[0] >= '0' && value[0] <= '9') return value[0];
        if (value.Length == 0 || !Char.IsLetter(value[0]) || value.IndexOf(',') >= 0 ||
            !Enum.TryParse<Keys>(value, true, out parsed) || !Enum.IsDefined(typeof(Keys), parsed) ||
            (int)parsed < 8 || (int)parsed > 254)
            throw new ArgumentException("Unknown key: " + value);
        return (ushort)parsed;
    }

    static uint Extended(ushort key)
    {
        return (key >= 0x21 && key <= 0x2e) || key == 0x5b || key == 0x5c ||
            key == 0x6f || key == 0xa3 || key == 0xa5 ? 1u : 0u;
    }

    internal static void Chord(IntPtr window, string chord, VisualHint hint)
    {
        var parts = chord.Split('+');
        if (parts.Length > 5) throw new ArgumentException("Use one key or one modifier chord.");
        var events = new List<Event>();
        var keys = new List<ushort>();
        foreach (var part in parts) {
            ushort key = ParseKey(part.Trim());
            if (keys.Contains(key)) throw new ArgumentException("Repeated key in chord.");
            keys.Add(key);
            events.Add(Key(key, 0, Extended(key)));
        }
        keys.Reverse();
        foreach (ushort key in keys) events.Add(Key(key, 0, Extended(key) | 2));
        hint.Show();
        Desktop.CheckFocus(window);
        IdleModifiers();
        Send(events.ToArray());
        Receipt.Complete = true;
    }

    internal static void Text(IntPtr window, string text, VisualHint hint)
    {
        if (text.Length == 0) throw new ArgumentException("Empty input text.");
        // Navigation and submit keys are separate actions. Keep typing confined to the focused field.
        foreach (char ch in text)
            if (Char.IsControl(ch)) throw new ArgumentException("Use key Enter or key Tab separately for control characters.");
        hint.Show();
        IdleModifiers();
        for (int offset = 0; offset < text.Length;) {
            int count = Math.Min(32, text.Length - offset);
            if (offset + count < text.Length && Char.IsHighSurrogate(text[offset + count - 1])) count--;
            var events = new List<Event>();
            for (int i = offset; i < offset + count; i++) {
                events.Add(Key(0, text[i], 4));
                events.Add(Key(0, text[i], 6));
            }
            Desktop.CheckFocus(window);
            Send(events.ToArray());
            offset += count;
        }
        Receipt.Complete = true;
    }
}
