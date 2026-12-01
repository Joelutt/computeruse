using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;

internal static class Desktop
{
    internal delegate bool WindowVisitor(IntPtr handle, IntPtr context);
    [DllImport("user32")] static extern bool EnumWindows(WindowVisitor visit, IntPtr context);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32")] static extern bool IsIconic(IntPtr handle);
    [DllImport("user32", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr handle, StringBuilder title, int size);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr handle, out uint pid);
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr handle, out Bounds rect);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr handle, uint attribute, out Bounds rect, int size);
    [DllImport("user32")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr handle);
    [DllImport("user32")] static extern bool ShowWindowAsync(IntPtr handle, int command);
    [DllImport("user32")] static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32")] static extern IntPtr GetAncestor(IntPtr handle, uint kind);
    [DllImport("user32")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32")] static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32")] static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32")] static extern IntPtr GetThreadDesktop(uint id);
    [DllImport("kernel32")] static extern uint GetCurrentThreadId();
    [DllImport("user32", CharSet=CharSet.Unicode)]
    static extern bool GetUserObjectInformation(IntPtr obj, int index, StringBuilder text, int bytes, out int needed);
    [StructLayout(LayoutKind.Sequential)] struct Bounds { public int left, top, right, bottom; }

    static string DesktopName(IntPtr desktop)
    {
        var name = new StringBuilder(256);
        int needed;
        return GetUserObjectInformation(desktop, 2, name, name.Capacity * 2, out needed) ? name.ToString() : null;
    }

    internal static bool IsInteractive()
    {
        if (!Environment.UserInteractive) return false;
        var input = OpenInputDesktop(0, false, 1);
        if (input == IntPtr.Zero) return false;
        try {
            string name = DesktopName(input);
            return name != null && name == DesktopName(GetThreadDesktop(GetCurrentThreadId()));
        }
        finally { CloseDesktop(input); }
    }

    internal static void Prepare()
    {
        // All pixel coordinates in the CLI are physical pixels, including on mixed-DPI monitors.
        if (SetThreadDpiAwarenessContext(new IntPtr(-4)) == IntPtr.Zero)
            throw new ApplicationException("Per-monitor DPI awareness is unavailable. Use a current Windows 10/11 desktop.");
    }

    internal static string Id(IntPtr window)
    {
        uint pid;
        GetWindowThreadProcessId(window, out pid);
        return pid.ToString(CultureInfo.InvariantCulture) + ":" + window.ToInt64().ToString("X");
    }

    internal static IntPtr Resolve(string id)
    {
        var parts = id.Split(':');
        long value;
        if (parts.Length == 2 && long.TryParse(parts[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value)) {
            var window = new IntPtr(value);
            if (window != IntPtr.Zero && IsWindowVisible(window) && Id(window).Equals(id, StringComparison.OrdinalIgnoreCase))
                return window;
        }
        throw new ActionFault("WINDOW_STALE", "Window ID is invalid or stale. Run windows again.");
    }

    internal static object List()
    {
        var windows = new List<object>();
        var foreground = GetForegroundWindow();
        EnumWindows(delegate(IntPtr h, IntPtr unused) {
            if (!IsWindowVisible(h)) return true;
            var title = new StringBuilder(1024);
            if (GetWindowText(h, title, title.Capacity) > 0)
                windows.Add(new { id = Id(h), title = title.ToString(), foreground = h == foreground, minimized = IsIconic(h) });
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    internal static void CheckFocus(IntPtr h)
    {
        if (h != GetForegroundWindow() || IsIconic(h))
            throw new ActionFault("FOCUS_CHANGED", "Target is not the foreground window. Inspect windows, then focus the target.");
    }

    internal static void Focus(IntPtr h)
    {
        if (IsIconic(h)) {
            ShowWindowAsync(h, 9); // SW_RESTORE
            for (int i = 0; i < 20 && IsIconic(h); i++) Thread.Sleep(25);
        }
        if (h != GetForegroundWindow()) SetForegroundWindow(h);
        for (int i = 0; i < 20 && h != GetForegroundWindow(); i++) Thread.Sleep(25);
        CheckFocus(h);
    }

    internal static Rectangle Frame(IntPtr h)
    {
        Bounds rect;
        if (!GetWindowRect(h, out rect) || IsIconic(h)) throw new ApplicationException("Window has no visible frame.");
        var frame = Rectangle.Intersect(Rectangle.FromLTRB(rect.left, rect.top, rect.right, rect.bottom),
                                        SystemInformation.VirtualScreen);
        if (frame.Width <= 0 || frame.Height <= 0) throw new ApplicationException("Window is outside the desktop.");
        return frame;
    }

    internal static Rectangle HintFrame(IntPtr h)
    {
        var fallback = Frame(h);
        Bounds rect;
        // DWM's visible bounds omit the invisible resize margins included in GetWindowRect.
        if (DwmGetWindowAttribute(h, 9, out rect, Marshal.SizeOf(typeof(Bounds))) != 0) return fallback;
        var visible = Rectangle.Intersect(Rectangle.FromLTRB(rect.left, rect.top, rect.right, rect.bottom), fallback);
        return visible.Width > 0 && visible.Height > 0 ? visible : fallback;
    }

    internal static Point Hit(IntPtr h, int x, int y)
    {
        CheckFocus(h);
        var frame = Frame(h);
        if (x < 0 || y < 0 || x >= frame.Width || y >= frame.Height)
            throw new ArgumentException("Coordinates outside the window image.");
        var point = new Point(frame.Left + x, frame.Top + y);
        if (GetAncestor(WindowFromPoint(point), 2) != h)
            throw new ActionFault("POINT_COVERED", "Another window covers this point. Refresh the window list and screenshot.");
        return point;
    }

    internal static object Screenshot(IntPtr h, string path)
    {
        CheckFocus(h);
        var frame = Frame(h);
        path = Path.GetFullPath(path);
        using (var bitmap = new Bitmap(frame.Width, frame.Height)) {
            using (var g = Graphics.FromImage(bitmap))
                g.CopyFromScreen(frame.Location, Point.Empty, frame.Size);
            CheckFocus(h);
            if (frame != Frame(h)) throw new ApplicationException("Window moved during screenshot. Try again.");
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                bitmap.Save(stream, ImageFormat.Png);
        }
        return new { path, width = frame.Width, height = frame.Height };
    }

    // A semantic marker, never a mouse action. All points are physical screen pixels.
    sealed class RowMatch {
        internal AutomationElement Row, Anchor, Target, Left;
        internal Point Point;
        internal int Count, Ordinal;
    }
    static Rectangle VisibleBox(AutomationElement e, Rectangle clip)
    {
        if (e.Current.IsOffscreen || e.Current.IsPassword) return Rectangle.Empty;
        var b = e.Current.BoundingRectangle;
        if (b.IsEmpty || b.Width <= 0 || b.Height <= 0) return Rectangle.Empty;
        return Rectangle.Intersect(clip, Rectangle.FromLTRB((int)Math.Ceiling(b.Left), (int)Math.Ceiling(b.Top), (int)Math.Floor(b.Right), (int)Math.Floor(b.Bottom)));
    }
    static bool ContainsNode(AutomationElement parent, AutomationElement child)
    {
        for (int i = 0; child != null && i < 64; i++, child = TreeWalker.RawViewWalker.GetParent(child))
            if (Automation.Compare(parent, child)) return true;
        return false;
    }
    static List<AutomationElement> Exact(AutomationElement root, string name)
    {
        var found = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, name));
        var result = new List<AutomationElement>();
        foreach (AutomationElement e in found) if (!e.Current.IsPassword) result.Add(e);
        return result;
    }
    static bool RowContainer(ControlType t) {
        return t == ControlType.Group || t == ControlType.DataItem || t == ControlType.ListItem || t == ControlType.Custom;
    }
    static Point Center(Rectangle b) { return new Point(b.Left + b.Width / 2, b.Top + b.Height / 2); }
    static bool HasArea(Rectangle b) { return b.Width > 0 && b.Height > 0; }
    static RowMatch FindRow(IntPtr h, string anchor, string label, string left)
    {
        CheckFocus(h);
        var root = AutomationElement.FromHandle(h); var frame = Frame(h);
        var a = Exact(root, anchor).FindAll(e => HasArea(VisibleBox(e, frame)));
        if (a.Count != 1) throw new ActionFault("ROW_NOT_UNIQUE", "Expected one visible exact row anchor; found " + a.Count + ". No input sent.");
        var all = Exact(root, label);
        var visible = all.FindAll(e => HasArea(VisibleBox(e, frame)));
        var boxes = visible.ConvertAll(e => Center(VisibleBox(e, frame)));
        var walker = TreeWalker.ControlViewWalker;
        var row = a[0];
        for (int depth = 0; depth < 16; depth++) {
            row = walker.GetParent(row);
            if (row == null || Automation.Compare(root,row) || row.Current.ControlType == ControlType.Document || row.Current.ControlType == ControlType.Window) break;
            if (!RowContainer(row.Current.ControlType)) continue;
            var labels = all.FindAll(e => ContainsNode(row,e));
            if (labels.Count == 0) continue;
            if (labels.Count != 1) throw new ActionFault("ROW_NOT_UNIQUE", "The anchor's group contains multiple matching labels; refusing to guess.");
            var target = labels[0]; var b = VisibleBox(target, frame);
            if (!HasArea(b)) throw new ApplicationException("The matched label is not visible.");
            var p = Center(b); var ac = VisibleBox(a[0], frame);
            // Generic UIA groups need local visual corroboration, not just a common list ancestor.
            if (!HasArea(ac) || Math.Abs(Center(ac).Y - p.Y) > Math.Max(28, 2 * Math.Max(ac.Height,b.Height))) throw new ApplicationException("Anchor and label do not share a visible row band.");
            var evidence = Exact(row,left).FindAll(e => {
                var n = VisibleBox(e,frame);
                return HasArea(n) && n.Right <= b.Left + 2 && b.Left - n.Right <= Math.Max(32, b.Height*2) && Math.Min(n.Bottom,b.Bottom) > Math.Max(n.Top,b.Top);
            });
            if (evidence.Count != 1) throw new ActionFault("ROW_NOT_UNIQUE", "The expected left neighbor did not uniquely match this label.");
            int ordinal = 1 + boxes.FindAll(q => q.Y < p.Y || (q.Y == p.Y && q.X < p.X)).Count;
            CheckFocus(h);
            return new RowMatch { Row=row, Anchor=a[0], Target=target, Left=evidence[0], Point=p, Count=visible.Count, Ordinal=ordinal };
        }
        throw new ApplicationException("No unambiguous local group contains the anchor and target.");
    }
    static void VerifyRowPoint(IntPtr h, RowMatch row)
    {
        var frame=Frame(h); var p=row.Point;
        Hit(h, p.X-frame.Left, p.Y-frame.Top);
        var hit=AutomationElement.FromPoint(new System.Windows.Point(p.X,p.Y));
        if (!ContainsNode(row.Target,hit)) throw new ActionFault("ROW_HIT_MISMATCH", "UI Automation hit-test did not reach the selected label. No input sent.");
        CheckFocus(h);
    }
    static void RowArgs(string anchor, string label, string left) {
        foreach (var s in new[]{anchor,label,left}) if (String.IsNullOrWhiteSpace(s) || s.Length>180) throw new ArgumentException("Use a nonempty exact text of at most 180 characters.");
    }
    static bool SameRow(RowMatch a, RowMatch b) {
        return a.Point == b.Point && Automation.Compare(a.Row,b.Row) && Automation.Compare(a.Anchor,b.Anchor) && Automation.Compare(a.Target,b.Target) && Automation.Compare(a.Left,b.Left);
    }
    internal static void ClickRow(IntPtr h, string anchor, string label, string left, VisualHint hint) {
        RowArgs(anchor,label,left);
        RowClickGuard.Run<RowMatch>(delegate {
            hint.BeforeCapture();
            var r = FindRow(h,anchor,label,left);
            VerifyRowPoint(h,r);
            return r;
        }, delegate(RowMatch r) {
            hint.Aim(r.Point);
            hint.BeforeCapture();
            VerifyRowPoint(h,r);
            Input.IdleModifiers();
            Input.Move(r.Point); // Real hover may reorder the list; the second observation is mandatory.
        }, SameRow, delegate(RowMatch r) {
            if (!r.Target.Current.IsEnabled) throw new ActionFault("TARGET_DISABLED", "Row target is disabled. No click sent.");
            VerifyRowPoint(h,r);
            Input.ClickVerified(r.Point);
            hint.Commit(r.Point,true);
        });
    }
    internal static object MarkRow(IntPtr h, string anchor, string label, string left, VisualHint hint, bool display)
    {
        RowArgs(anchor,label,left);
        var a=FindRow(h,anchor,label,left); VerifyRowPoint(h,a);
        if (display) hint.MarkAim(a.Point);
        var b=FindRow(h,anchor,label,left);
        if (!SameRow(a,b)) throw new ActionFault("TARGET_CHANGED", "The target changed during verification. No input sent.");
        // A layered marker may itself be reported by UIA; take it out of hit testing for this last check.
        if (display) hint.BeforeCapture();
        VerifyRowPoint(h,b);
        if (display) hint.MarkPlaced(b.Point);
        var f=Frame(h);
        return new { action=display ? "mark-row" : "check-row", anchor=anchor, label=label, left=left, visibleMatches=b.Count, visibleOrdinal=b.Ordinal, center=new[]{b.Point.X-f.Left,b.Point.Y-f.Top}, inputSent=false };
    }

    internal static object Inspect(IntPtr h, int limit)
    {
        var frame = Frame(h);
        var walker = TreeWalker.ControlViewWalker;
        var controls = new List<object>();
        var root = AutomationElement.FromHandle(h);
        var node = root;
        int depth = 0;
        while (node != null && controls.Count < limit) {
            var info = node.Current;
            var rect = info.BoundingRectangle;
            var visible = Rectangle.Empty;
            if (!rect.IsEmpty && rect.Width > 0 && rect.Height > 0) {
                visible = Rectangle.Intersect(frame, Rectangle.FromLTRB((int)Math.Ceiling(rect.Left),
                    (int)Math.Ceiling(rect.Top), (int)Math.Floor(rect.Right), (int)Math.Floor(rect.Bottom)));
            }
            controls.Add(new { depth, role = info.ControlType.ProgrammaticName.Replace("ControlType.", ""),
                name = info.IsPassword ? "" : info.Name, automationId = info.AutomationId,
                enabled = info.IsEnabled, focused = info.HasKeyboardFocus, offscreen = info.IsOffscreen,
                center = (visible.Width <= 0 || visible.Height <= 0 || info.IsOffscreen) ? null :
                    new int[] { visible.Left - frame.Left + visible.Width / 2, visible.Top - frame.Top + visible.Height / 2 } });
            var child = walker.GetFirstChild(node);
            if (child != null) { node = child; depth++; continue; }
            while (depth > 0) {
                var sibling = walker.GetNextSibling(node);
                if (sibling != null) { node = sibling; break; }
                node = walker.GetParent(node);
                depth--;
                if (node == null) { depth = 0; break; }
            }
            if (depth == 0) node = null;
        }
        return new { controls, truncated = node != null, width = frame.Width, height = frame.Height };
    }
}
