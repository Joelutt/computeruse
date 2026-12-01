using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

// The helper only paints; it never focuses a window or sends input.
internal sealed class VisualHint : IDisposable
{
    const int GlideMs = 440, RippleMs = 700, IdleMs = 30000, PacketSize = 21;
    const byte Frame = 1, AimPoint = 2, PlacePoint = 3, ClickPoint = 4,
        PreviewFrame = 5, PreviewPoint = 6, Hide = 7, End = 8;
    static readonly Color Blue = Color.FromArgb(23, 96, 238), Edge = Color.FromArgb(66, 166, 255);
    static readonly int Session = Process.GetCurrentProcess().SessionId;
    static readonly SecurityIdentifier User = CurrentUser();
    static readonly string Channel = MakeChannel();
    readonly IntPtr target;
    readonly uint owner;
    readonly bool enabled;
    bool pending;
    bool triedStart;

    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32", SetLastError = true)] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32", SetLastError = true)] static extern bool SetLayeredWindowAttributes(IntPtr h, uint colorKey, byte alpha, uint flags);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcess(string app, StringBuilder command, IntPtr processSecurity, IntPtr threadSecurity,
        bool inheritHandles, uint flags, IntPtr environment, string directory, ref Startup startup, out Child child);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr handle);
    [StructLayout(LayoutKind.Sequential)] struct Startup {
        internal int Size;
        internal IntPtr Reserved, DesktopName, Title;
        internal int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        internal short Show, ReservedSize;
        internal IntPtr ReservedBytes, Stdin, Stdout, Stderr;
    }
    [StructLayout(LayoutKind.Sequential)] struct Child { internal IntPtr Process, Thread; internal uint ProcessId, ThreadId; }
    [DllImport("user32")] static extern bool SystemParametersInfo(uint action, uint param, out int value, uint flags);
    [DllImport("user32", SetLastError = true)] static extern bool UpdateLayeredWindow(IntPtr window, IntPtr dest, ref Point point, ref Size size, IntPtr source, ref Point origin, uint key, ref Blend blend, uint flags);
    [DllImport("gdi32")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32")] static extern bool DeleteObject(IntPtr handle);
    [DllImport("gdi32")] static extern IntPtr SelectObject(IntPtr dc, IntPtr handle);
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct Blend { public byte Operation, Flags, Alpha, Format; }

    static SecurityIdentifier CurrentUser()
    {
        using (var identity = WindowsIdentity.GetCurrent()) return identity.User;
    }

    static string MakeChannel()
    {
        using (var sha = SHA256.Create()) {
            var key = User.Value + ":" + Assembly.GetExecutingAssembly().Location.ToUpperInvariant();
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(key));
            return "WindowsComputerUse.Visual." + Session.ToString(CultureInfo.InvariantCulture) + "." + BitConverter.ToString(hash, 0, 16).Replace("-", "");
        }
    }

    internal VisualHint(IntPtr target, bool force = false)
    {
        this.target = target;
        GetWindowThreadProcessId(target, out owner);
        // Prefer the portable setting; accept older installations' opt-out for compatibility.
        var setting = Environment.GetEnvironmentVariable("COMPUTER_USE_HINTS") ?? Environment.GetEnvironmentVariable("DSH_COMPUTER_USE_HINTS");
        enabled = force || !String.Equals(setting, "off", StringComparison.OrdinalIgnoreCase);
    }

    static byte Exchange(byte op, IntPtr hwnd, uint pid, Point point, int timeout)
    {
        try {
            using (var pipe = new NamedPipeClientStream(".", Channel, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification)) {
                pipe.Connect(timeout);
                var data = new byte[PacketSize];
                data[0] = op;
                Buffer.BlockCopy(BitConverter.GetBytes(hwnd.ToInt64()), 0, data, 1, 8);
                Buffer.BlockCopy(BitConverter.GetBytes(pid), 0, data, 9, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(point.X), 0, data, 13, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(point.Y), 0, data, 17, 4);
                var write = pipe.WriteAsync(data, 0, data.Length);
                if (!write.Wait(180)) return 0;
                var response = new byte[1];
                var read = pipe.ReadAsync(response, 0, 1);
                return read.Wait(250) && read.Result == 1 ? response[0] : (byte)0;
            }
        }
        catch (IOException) { return 0; }
        catch (TimeoutException) { return 0; }
        catch (InvalidOperationException) { return 0; }
        catch (UnauthorizedAccessException) { return 0; }
        catch (AggregateException) { return 0; }
    }

    byte Send(byte op, Point point, bool start)
    {
        if (!enabled || owner == 0 || (start && Desktop.GetForegroundWindow() != target)) return 0;
        var result = Exchange(op, target, owner, point, 35);
        if (result != 0 || !start || triedStart) return result;
        triedStart = true;
        try {
            var executable = Assembly.GetExecutingAssembly().Location;
            var command = new StringBuilder("\"" + executable + "\" --visual-helper");
            var startup = new Startup { Size = Marshal.SizeOf(typeof(Startup)) };
            Child child;
            // Do not inherit console or pipe handles: the caller must return while the cue is visible.
            if (!CreateProcess(executable, command, IntPtr.Zero, IntPtr.Zero, false, 0x08000000,
                IntPtr.Zero, null, ref startup, out child)) return 0;
            CloseHandle(child.Thread);
            CloseHandle(child.Process);
            return Exchange(op, target, owner, point, 600);
        }
        catch (System.ComponentModel.Win32Exception) { return 0; }
        catch (InvalidOperationException) { return 0; }
        catch (IOException) { return 0; }
    }

    internal void Show() { Send(Frame, Point.Empty, true); }
    internal void BeforeCapture() { Send(Hide, Point.Empty, false); }
    internal bool Preview(Point? point) { return Send(point.HasValue ? PreviewPoint : PreviewFrame, point.GetValueOrDefault(), true) != 0; }
    internal static void Stop() { Exchange(End, IntPtr.Zero, 0, Point.Empty, 35); }

    internal void MarkAim(Point point)
    {
        var result = Send(AimPoint, point, true);
        if (result == 0) throw new ApplicationException("Unable to display the verified row marker.");
        pending = true;
        if (result == 2) Thread.Sleep(GlideMs);
    }
    internal void MarkPlaced(Point point)
    {
        if (Send(PlacePoint, point, false) == 0) throw new ApplicationException("Row marker placement not acknowledged.");
        pending = false;
    }

    internal void Aim(Point point)
    {
        var result = Send(AimPoint, point, true);
        pending = result != 0;
        if (result == 2) Thread.Sleep(GlideMs);
    }

    internal void Commit(Point point, bool clicked)
    {
        pending = false;
        Send(clicked ? ClickPoint : PlacePoint, point, false);
    }

    public void Dispose()
    {
        // A failed input must not leave an apparent click at its unconfirmed aim point.
        if (pending) Send(End, Point.Empty, false);
    }

    internal static int RunHelper()
    {
        try {
            using (var singleton = new Mutex(false, @"Local\" + Channel)) {
                bool held;
                try { held = singleton.WaitOne(0); } catch (AbandonedMutexException) { held = true; }
                if (!held) return 0;
                try {
                    Desktop.Prepare();
                    if (!Desktop.IsInteractive()) return 1;
                    using (var overlay = new Overlay()) Application.Run(overlay);
                    return 0;
                }
                finally { singleton.ReleaseMutex(); }
            }
        }
        catch { return 1; }
    }

    sealed class Request
    {
        internal readonly byte Op;
        internal readonly IntPtr Target;
        internal readonly uint Owner;
        internal readonly Point Point;
        internal readonly Stopwatch Age = Stopwatch.StartNew();
        internal readonly TaskCompletionSource<byte> Reply = new TaskCompletionSource<byte>();
        internal Request(byte[] data)
        {
            Op = data[0]; Target = new IntPtr(BitConverter.ToInt64(data, 1)); Owner = BitConverter.ToUInt32(data, 9);
            Point = new Point(BitConverter.ToInt32(data, 13), BitConverter.ToInt32(data, 17));
        }
    }

    sealed class Overlay : ApplicationContext
    {
        readonly ConcurrentQueue<Request> queue = new ConcurrentQueue<Request>();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 15 };
        readonly Stopwatch time = Stopwatch.StartNew();
        readonly Pane[] edge = { new Pane(Edge), new Pane(Edge), new Pane(Edge), new Pane(Edge) };
        readonly Marker marker = new Marker();
        IntPtr target;
        uint owner;
        Rectangle frame, screen;
        Point? at, from;
        long moved, clicked = -1, expires = 1800, checkedAt;
        bool previewPulse, painted;
        readonly bool animations;

        internal Overlay()
        {
            int value;
            animations = !SystemParametersInfo(0x1042, 0, out value, 0) || value != 0;
            new Thread(Receive) { IsBackground = true }.Start();
            timer.Tick += Tick;
            timer.Start();
        }

        void Receive()
        {
            var acl = new PipeSecurity();
            acl.SetAccessRuleProtection(true, false);
            acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
            acl.AddAccessRule(new PipeAccessRule(User, PipeAccessRights.FullControl, AccessControlType.Allow));
            while (true) {
                try {
                    using (var pipe = new NamedPipeServerStream(Channel, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 128, 128, acl)) {
                        pipe.WaitForConnection();
                        var data = new byte[PacketSize];
                        var readClock = Stopwatch.StartNew();
                        for (int offset = 0; offset < data.Length;) {
                            var read = pipe.ReadAsync(data, offset, data.Length - offset);
                            if (!read.Wait(Math.Max(0, 180 - (int)readClock.ElapsedMilliseconds)) || read.Result == 0) break;
                            offset += read.Result;
                            if (offset == data.Length) {
                                var request = new Request(data);
                                queue.Enqueue(request);
                                if (request.Reply.Task.Wait(180)) {
                                    var reply = new[] { request.Reply.Task.Result };
                                    pipe.WriteAsync(reply, 0, 1).Wait(150);
                                }
                            }
                        }
                    }
                }
                catch (IOException) { Thread.Sleep(20); }
                catch (UnauthorizedAccessException) { return; }
                catch (AggregateException) { Thread.Sleep(20); }
                catch (OverflowException) { }
            }
        }

        void Tick(object sender, EventArgs args)
        {
            var now = time.ElapsedMilliseconds;
            try {
                if (target != IntPtr.Zero && !IsTarget(target, owner)) Clear(now);
                if (target != IntPtr.Zero && now - checkedAt >= 55) {
                    checkedAt = now;
                    var current = Desktop.HintFrame(target);
                    var monitor = (at.HasValue ? Screen.FromPoint(at.Value) : Screen.FromHandle(target)).Bounds;
                    if (current != frame || (!screen.IsEmpty && monitor != screen)) {
                        ClearMarker();
                        frame = current;
                        ShowEdges(Screen.FromHandle(target).Bounds);
                    }
                }
                Request message;
                while (queue.TryDequeue(out message)) {
                    byte result = 0;
                    try { if (message.Age.ElapsedMilliseconds < 170) result = Apply(message, now); }
                    catch (ExternalException) { Clear(now); }
                    catch (ApplicationException) { Clear(now); }
                    catch (InvalidOperationException) { Clear(now); }
                    catch (ArgumentException) { Clear(now); }
                    finally { message.Reply.TrySetResult(result); }
                }
                if (now >= expires) {
                    if (target == IntPtr.Zero) { ExitThread(); return; }
                    Clear(now);
                }
                DrawMarker(now);
            }
            catch (ExternalException) { Clear(now); }
            catch (ApplicationException) { Clear(now); }
            catch (InvalidOperationException) { Clear(now); }
            catch (ArgumentException) { Clear(now); }
        }

        static bool IsTarget(IntPtr hwnd, uint pid)
        {
            if (hwnd == IntPtr.Zero || pid == 0 || Desktop.GetForegroundWindow() != hwnd) return false;
            uint current;
            return GetWindowThreadProcessId(hwnd, out current) != 0 && pid == current;
        }

        byte Apply(Request r, long now)
        {
            if (r.Op == End) {
                if (r.Target == IntPtr.Zero || r.Target == target && r.Owner == owner) Clear(now);
                return 1;
            }
            if (r.Op < Frame || r.Op > Hide || !IsTarget(r.Target, r.Owner)) return 0;
            if (r.Op == Hide) {
                if (r.Target == target && r.Owner == owner) {
                    foreach (var pane in edge) pane.Hide();
                    marker.Hide(); painted = false; screen = Rectangle.Empty;
                }
                return 1;
            }
            var bounds = Desktop.HintFrame(r.Target);
            bool hasPoint = r.Op == AimPoint || r.Op == PlacePoint || r.Op == ClickPoint || r.Op == PreviewPoint;
            if (hasPoint && (!Desktop.Frame(r.Target).Contains(r.Point) || !Screen.FromPoint(r.Point).Bounds.Contains(r.Point))) return 0;
            if (target != r.Target || owner != r.Owner || frame != bounds || r.Op == PreviewFrame || r.Op == PreviewPoint) ClearMarker();
            target = r.Target; owner = r.Owner; frame = bounds;
            expires = now + (r.Op == PreviewFrame || r.Op == PreviewPoint ? 1200 : IdleMs);
            ShowEdges((hasPoint ? Screen.FromPoint(r.Point) : at.HasValue ? Screen.FromPoint(at.Value) : Screen.FromHandle(target)).Bounds);
            if (!hasPoint) return 1;
            if (r.Op == AimPoint || r.Op == PreviewPoint) {
                ClearRipple();
                from = at ?? new Point(Math.Max(screen.Left, Math.Min(screen.Right - 1, r.Point.X + (r.Point.X - screen.Left > 48 ? -38 : 38))),
                    Math.Max(screen.Top, Math.Min(screen.Bottom - 1, r.Point.Y + (r.Point.Y - screen.Top > 48 ? -26 : 26))));
                if (!animations || from == r.Point || !screen.Contains(from.Value)) from = null;
                moved = now;
                previewPulse = r.Op == PreviewPoint;
            } else {
                from = null;
                previewPulse = false;
                if (r.Op == ClickPoint) clicked = now;
            }
            at = r.Point; painted = false;
            DrawMarker(now);
            return r.Op == AimPoint && from.HasValue ? (byte)2 : (byte)1;
        }

        void ShowEdges(Rectangle bounds)
        {
            if (screen == bounds && edge[0].Visible) return;
            const int t = 3;
            edge[0].Display(new Rectangle(bounds.Left, bounds.Top, bounds.Width, t));
            edge[1].Display(new Rectangle(bounds.Left, bounds.Bottom - t, bounds.Width, t));
            edge[2].Display(new Rectangle(bounds.Left, bounds.Top + t, t, bounds.Height - t * 2));
            edge[3].Display(new Rectangle(bounds.Right - t, bounds.Top + t, t, bounds.Height - t * 2));
            screen = bounds;
        }

        void DrawMarker(long now)
        {
            if (!at.HasValue || screen.IsEmpty) return;
            var point = at.Value;
            if (from.HasValue) {
                var progress = Math.Min(1, (now - moved) / (double)GlideMs);
                var t = 1 - Math.Pow(1 - progress, 3);
                point = new Point((int)Math.Round(from.Value.X + (point.X - from.Value.X) * t),
                    (int)Math.Round(from.Value.Y + (point.Y - from.Value.Y) * t));
                if (progress == 1) from = null;
            }
            if (previewPulse && !from.HasValue) { clicked = now; previewPulse = false; }
            if (painted && !from.HasValue && clicked < 0 && point == marker.Position) return;
            float pulse = clicked < 0 ? -1 : (now - clicked) / (float)(animations ? RippleMs : 240);
            if (pulse >= 1) { clicked = -1; pulse = -1; }
            marker.Draw(point, screen, pulse, animations);
            painted = true;
        }

        void ClearRipple() { clicked = -1; previewPulse = false; }
        void ClearMarker() { at = from = null; ClearRipple(); marker.Hide(); painted = false; }
        void Clear(long now)
        {
            ClearMarker();
            foreach (var pane in edge) pane.Hide();
            target = IntPtr.Zero; owner = 0; screen = Rectangle.Empty;
            expires = now + 1500;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { timer.Dispose(); marker.Dispose(); foreach (var pane in edge) pane.Dispose(); }
            base.Dispose(disposing);
        }
    }

    class Pane : Form
    {
        internal Pane(Color color)
        {
            AutoScaleMode = AutoScaleMode.None; StartPosition = FormStartPosition.Manual;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; BackColor = color;
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= 0x80000 | 0x20 | 0x08000000 | 0x80; return cp; }
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0084) { m.Result = new IntPtr(-1); return; } // HTTRANSPARENT
            if (m.Msg == 0x0021) { m.Result = new IntPtr(3); return; }  // MA_NOACTIVATE
            if (m.Msg == 0x02e0) { m.Result = IntPtr.Zero; return; }  // no DPI rectangle virtualization
            base.WndProc(ref m);
        }
        internal void Display(Rectangle area, bool opaque = true)
        {
            if (!Visible) {
                Bounds = area;
                if (opaque && !SetLayeredWindowAttributes(Handle, 0, 255, 2))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                Show();
            }
            if (!SetWindowPos(Handle, new IntPtr(-1), area.X, area.Y, area.Width, area.Height, 0x0210))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    sealed class Marker : Pane
    {
        const int Radius = 34;
        internal Point Position;
        internal Marker() : base(Color.Black) { }
        internal void Draw(Point point, Rectangle screen, float pulse, bool animations)
        {
            var area = Rectangle.Intersect(screen, new Rectangle(point.X - Radius, point.Y - Radius, Radius * 2, Radius * 2));
            if (area.IsEmpty) { Hide(); return; }
            Position = point;
            var x = point.X - area.X; var y = point.Y - area.Y;
            using (var bitmap = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppPArgb)) {
                using (var g = Graphics.FromImage(bitmap)) {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    if (pulse >= 0) {
                        var radius = animations ? 4.6f + (29.3f - 4.6f) * (1 - (1 - pulse) * (1 - pulse)) : 13;
                        var alpha = animations ? Math.Min(1, (1 - pulse) / .65f) : .9f;
                        using (var fill = new SolidBrush(Color.FromArgb((int)(48 * alpha), 79, 150, 255)))
                        using (var pen = new Pen(Color.FromArgb((int)(255 * alpha), 120, 183, 255), 2)) {
                            var oval = new RectangleF(x - radius, y - radius, radius * 2, radius * 2);
                            g.FillEllipse(fill, oval); g.DrawEllipse(pen, oval);
                        }
                    }
                    var triangle = new[] { new PointF(x, y), new PointF(x + 15, y + 6.5f), new PointF(x + 6.5f, y + 15) };
                    using (var fill = new SolidBrush(Blue))
                    using (var outline = new Pen(Color.White, 1.7f) { LineJoin = LineJoin.Round }) {
                        g.FillPolygon(fill, triangle); g.DrawPolygon(outline, triangle);
                    }
                }
                var dc = CreateCompatibleDC(IntPtr.Zero);
                if (dc == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                IntPtr dib = IntPtr.Zero, old = IntPtr.Zero;
                try {
                    dib = bitmap.GetHbitmap(Color.FromArgb(0)); old = SelectObject(dc, dib);
                    var corner = area.Location; var size = area.Size; var origin = Point.Empty;
                    var blend = new Blend { Alpha = 255, Format = 1 };
                    // Position the topmost layered window without activating it.
                    Display(area, false);
                    if (!UpdateLayeredWindow(Handle, IntPtr.Zero, ref corner, ref size, dc, ref origin, 0, ref blend, 2))
                        throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                }
                finally {
                    if (old != IntPtr.Zero) SelectObject(dc, old);
                    if (dib != IntPtr.Zero) DeleteObject(dib);
                    DeleteDC(dc);
                }
            }
        }
    }
}
