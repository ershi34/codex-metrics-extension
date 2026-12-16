using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;

namespace CodexMetrics
{
    internal sealed class DockPosition
    {
        public IntPtr Host;
        public string Source = "none";
        public int X, Y, AvailableWidth, HostLeft, HostTop;
        public float Scale = 1;
        public DockPosition FollowHost(IntPtr host)
        {
            NativeWindow.Rect r;
            if (!NativeWindow.GetWindowRect(host, out r)) return this;
            return new DockPosition { Host = Host, Source = Source, X = X + r.Left - HostLeft,
                Y = Y + r.Top - HostTop, AvailableWidth = AvailableWidth, Scale = Scale, HostLeft = r.Left, HostTop = r.Top };
        }
    }

    internal sealed class ComposerTracker : IDisposable
    {
        private readonly object gate = new object();
        private IntPtr host;
        private DockPosition latest = new DockPosition();
        private volatile bool stopped;
        public IntPtr Host { get { lock (gate) return host; } set { lock (gate) host = value; } }
        public DockPosition Latest { get { lock (gate) return latest; } }
        public void Start()
        {
            Thread worker = new Thread(delegate()
            {
                while (!stopped)
                {
                    IntPtr current = Host;
                    DockPosition result = Measure(current);
                    lock (gate) latest = result;
                    Thread.Sleep(1000);
                }
            }) { IsBackground = true, Name = "CodexMetrics.Composer" };
            worker.SetApartmentState(ApartmentState.MTA); worker.Start();
        }
        public void Dispose() { stopped = true; }
        public static DockPosition MeasureWithTimeout(IntPtr host, int timeout)
        {
            DockPosition result = NativeWindow.FallbackDock(host);
            Thread worker = new Thread(delegate() { result = Measure(host); }) { IsBackground = true };
            worker.SetApartmentState(ApartmentState.MTA); worker.Start();
            worker.Join(timeout); return result;
        }
        private static DockPosition Measure(IntPtr host)
        {
            DockPosition fallback = NativeWindow.FallbackDock(host);
            if (host == IntPtr.Zero) return fallback;
            try
            {
                AutomationElement root = AutomationElement.FromHandle(host);
                AutomationElement editor = root.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ClassNameProperty, "ProseMirror"));
                if (editor == null) return fallback;
                AutomationElement composer = TreeWalker.ControlViewWalker.GetParent(editor);
                if (composer == null) return fallback;
                System.Windows.Rect card = composer.Current.BoundingRectangle;
                System.Windows.Rect editorRect = editor.Current.BoundingRectangle;
                if (card.IsEmpty || card.Width < 300 * fallback.Scale || card.Height < editorRect.Height) return fallback;
                AutomationElementCollection buttons = composer.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
                double left = card.Left + 150 * fallback.Scale, right = card.Right - 180 * fallback.Scale;
                double centerY = card.Bottom - 22 * fallback.Scale;
                foreach (AutomationElement button in buttons)
                {
                    System.Windows.Rect r = button.Current.BoundingRectangle;
                    if (r.IsEmpty || r.Top < editorRect.Bottom - 3 * fallback.Scale) continue;
                    string name = button.Current.Name ?? "";
                    if (name.IndexOf("访问", StringComparison.Ordinal) >= 0 || name.IndexOf("权限", StringComparison.Ordinal) >= 0
                        || name.IndexOf("access", StringComparison.OrdinalIgnoreCase) >= 0)
                        left = Math.Max(left, r.Right + 12 * fallback.Scale);
                    object pattern;
                    if (r.Left > card.Left + card.Width / 2 && button.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out pattern))
                    { right = r.Left - 12 * fallback.Scale; centerY = r.Top + r.Height / 2; }
                    if (name.IndexOf("上下文", StringComparison.Ordinal) >= 0 || name.IndexOf("Context usage", StringComparison.OrdinalIgnoreCase) >= 0)
                    { right = Math.Min(right, r.Left - 10 * fallback.Scale); centerY = r.Top + r.Height / 2; }
                }
                return new DockPosition { Host = host, Source = "uia-composer", X = (int)left,
                    Y = (int)(centerY - 12.5 * fallback.Scale), AvailableWidth = Math.Max(0, (int)(right - left)),
                    HostLeft = fallback.HostLeft, HostTop = fallback.HostTop, Scale = fallback.Scale };
            }
            catch (ElementNotAvailableException) { return fallback; }
            catch (InvalidOperationException) { return fallback; }
            catch (System.Runtime.InteropServices.COMException) { return fallback; }
        }
    }

    internal static class NativeWindow
    {
        [StructLayout(LayoutKind.Sequential)] internal struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; public Point(int x, int y) { X=x; Y=y; } }
        [StructLayout(LayoutKind.Sequential)] private struct Size { public int Width, Height; public Size(int w, int h) { Width=w; Height=h; } }
        [StructLayout(LayoutKind.Sequential, Pack=1)] private struct Blend { public byte Operation, Flags, Alpha, Format; }
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out Rect rect);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr context);
        [DllImport("kernel32.dll")] private static extern bool AttachConsole(uint processId);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
        [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr dc, int x, int y);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("user32.dll", SetLastError=true)] private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr destinationDc, IntPtr destinationPoint, ref Size size, IntPtr sourceDc, ref Point source, int colorKey, ref Blend blend, int flags);

        public static void EnableDpiAwareness()
        { try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch (EntryPointNotFoundException) { } }
        public static void AttachParentConsole() { AttachConsole(0xffffffff); }
        public static IntPtr FindCodexWindow()
        {
            IntPtr foreground = GetForegroundWindow(), best = IntPtr.Zero;
            long area = 0;
            foreach (Process process in Process.GetProcesses())
            {
                using (process)
                {
                    try
                    {
                        string name = process.ProcessName;
                        if (!name.Equals("ChatGPT", StringComparison.OrdinalIgnoreCase) && !name.Equals("Codex", StringComparison.OrdinalIgnoreCase)) continue;
                        IntPtr window = process.MainWindowHandle;
                        if (window == IntPtr.Zero || !IsWindowVisible(window)) continue;
                        string path = process.MainModule.FileName;
                        if (path.IndexOf("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase) < 0
                            && path.IndexOf("\\Codex\\", StringComparison.OrdinalIgnoreCase) < 0 && !name.Equals("Codex", StringComparison.OrdinalIgnoreCase)) continue;
                        Rect rect;
                        if (!GetWindowRect(window, out rect)) continue;
                        long candidateArea = (long)(rect.Right - rect.Left) * (rect.Bottom - rect.Top);
                        if (candidateArea < 200000) continue;
                        if (window == foreground) return window;
                        if (candidateArea > area) { best = window; area = candidateArea; }
                    }
                    catch (System.ComponentModel.Win32Exception) { }
                    catch (InvalidOperationException) { }
                }
            }
            return best;
        }
        public static DockPosition FallbackDock(IntPtr host)
        {
            Rect rect;
            if (host == IntPtr.Zero || !GetWindowRect(host, out rect)) return new DockPosition();
            float scale = 1;
            try { scale = Math.Max(1, GetDpiForWindow(host) / 96f); } catch (EntryPointNotFoundException) { }
            int left = rect.Left + (int)(370 * scale);
            int right = Math.Min(rect.Right - (int)(340 * scale), rect.Left + (int)((rect.Right - rect.Left) * 0.58));
            return new DockPosition { Host = host, Source = "window-fallback", Scale = scale, HostLeft = rect.Left, HostTop = rect.Top,
                X = left, Y = rect.Bottom - (int)(49 * scale), AvailableWidth = Math.Max(0, right - left) };
        }
        public static bool IsDarkBackground(int x, int y)
        {
            IntPtr dc = GetDC(IntPtr.Zero);
            try { uint c = GetPixel(dc, x, y - 2); return ((c & 255) + ((c >> 8) & 255) + ((c >> 16) & 255)) < 384; }
            finally { ReleaseDC(IntPtr.Zero, dc); }
        }
        public static void SetLayeredImage(IntPtr window, Bitmap bitmap)
        {
            IntPtr screen = GetDC(IntPtr.Zero), memory = CreateCompatibleDC(screen);
            IntPtr handle = bitmap.GetHbitmap(Color.FromArgb(0)), previous = SelectObject(memory, handle);
            try
            {
                Size size = new Size(bitmap.Width, bitmap.Height);
                Point source = new Point(0, 0);
                Blend blend = new Blend { Operation = 0, Flags = 0, Alpha = 255, Format = 1 };
                if (!UpdateLayeredWindow(window, screen, IntPtr.Zero, ref size, memory, ref source, 0, ref blend, 2))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            }
            finally { SelectObject(memory, previous); DeleteObject(handle); DeleteDC(memory); ReleaseDC(IntPtr.Zero, screen); }
        }
    }
}
