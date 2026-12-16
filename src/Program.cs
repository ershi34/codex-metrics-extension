using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace CodexMetrics
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            NativeWindow.EnableDpiAwareness();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string home = Environment.GetEnvironmentVariable("CODEX_HOME");
            if (String.IsNullOrWhiteSpace(home))
                home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
            if (args.Length > 0 && (args[0] == "--diagnose" || args[0] == "--snapshot"))
            {
                using (MetricsReader reader = new MetricsReader(home))
                {
                    if (args[0] == "--diagnose" && args.Length == 2) reader.SelectedThreadId = args[1];
                    IntPtr host = NativeWindow.FindCodexWindow();
                    DockPosition dock = ComposerTracker.MeasureWithTimeout(host, 3000);
                    MetricSnapshot metrics = reader.Read();
                    if (args[0] == "--snapshot" && args.Length == 2)
                    {
                        using (Bitmap bitmap = MetricsStrip.Draw(metrics, dock.Scale, false))
                            bitmap.Save(args[1], ImageFormat.Png);
                    }
                    NativeWindow.AttachParentConsole();
                    Console.WriteLine(new JavaScriptSerializer().Serialize(new {
                        WindowFound = host != IntPtr.Zero, WindowHandle = host.ToInt64(),
                        DockSource = dock.Source, X = dock.X, Y = dock.Y,
                        DpiScale = dock.Scale, AvailableWidth = dock.AvailableWidth,
                        ThreadId = metrics.ThreadId, InputTokens = metrics.InputTokens,
                        CachedInputTokens = metrics.CachedInputTokens, OutputTokens = metrics.OutputTokens,
                        TokensPerSecond = metrics.TokensPerSecond, CacheHitPercent = metrics.CacheHitPercent,
                        Status = metrics.Status
                    }));
                }
                return 0;
            }
            bool created;
            using (Mutex instance = new Mutex(true, "Local\\CodexMetricsExtension", out created))
            {
                if (!created) return 0;
                using (MetricsContext context = new MetricsContext(home)) Application.Run(context);
            }
            return 0;
        }
    }

    internal sealed class MetricsContext : ApplicationContext
    {
        private readonly MetricsStrip strip = new MetricsStrip();
        private readonly NotifyIcon tray = new NotifyIcon();
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        private readonly ComposerTracker tracker = new ComposerTracker();
        private readonly object gate = new object();
        private readonly string codexHome;
        private MetricSnapshot latest = new MetricSnapshot { Status = "等待模型统计" };
        private volatile bool stopped;
        private bool paused;
        private volatile string selectedThread;
        private int ticks;
        private int renderedWidth;
        private float renderedScale;
        private string renderedKey;
        private bool renderedDark;

        public MetricsContext(string home)
        {
            codexHome = home;
            ContextMenuStrip menu = new ContextMenuStrip();
            ToolStripMenuItem pauseItem = new ToolStripMenuItem("暂停显示");
            pauseItem.Click += delegate { paused = !paused; pauseItem.Text = paused ? "恢复显示" : "暂停显示"; };
            menu.Items.Add(pauseItem);
            ToolStripMenuItem conversations = new ToolStripMenuItem("选择统计会话");
            conversations.DropDownItems.Add("加载会话…");
            conversations.DropDownOpening += delegate
            {
                conversations.DropDownItems.Clear();
                var automatic = new ToolStripMenuItem("自动跟随（不可用时取最近会话）");
                automatic.Checked = String.IsNullOrEmpty(selectedThread);
                automatic.Click += delegate { selectedThread = null; };
                conversations.DropDownItems.Add(automatic);
                foreach (var choice in MetricsReader.ListRecentThreads(codexHome))
                {
                    string id = choice.Key;
                    var item = new ToolStripMenuItem(String.IsNullOrEmpty(choice.Value) ? id : choice.Value);
                    item.Checked = selectedThread == id;
                    item.Click += delegate { selectedThread = id; };
                    conversations.DropDownItems.Add(item);
                }
            };
            menu.Items.Add(conversations);
            menu.Items.Add("退出", null, delegate { ExitThread(); });
            tray.Icon = SystemIcons.Information;
            tray.Text = "Codex Metrics · 等待模型统计";
            tray.ContextMenuStrip = menu;
            tray.Visible = true;
            Thread readerThread = new Thread(ReadMetrics) { IsBackground = true, Name = "CodexMetrics.Reader" };
            readerThread.Start();
            tracker.Start();
            timer.Interval = 250;
            timer.Tick += Tick;
            timer.Start();
        }

        private void ReadMetrics()
        {
            using (MetricsReader reader = new MetricsReader(codexHome))
            {
                while (!stopped)
                {
                    MetricSnapshot value;
                    try { reader.SelectedThreadId = selectedThread; value = reader.Read(); }
                    catch (Exception ex) { value = new MetricSnapshot { Status = "统计暂不可用：" + ex.GetType().Name }; }
                    lock (gate) latest = value;
                    Thread.Sleep(1000);
                }
            }
        }

        private void Tick(object sender, EventArgs args)
        {
            IntPtr host = tracker.Host;
            if (++ticks % 4 == 0 || host == IntPtr.Zero || !NativeWindow.IsWindow(host))
            {
                host = NativeWindow.FindCodexWindow();
                tracker.Host = host;
            }
            if (paused || host == IntPtr.Zero || NativeWindow.IsIconic(host) || !NativeWindow.IsWindowVisible(host)
                || NativeWindow.GetForegroundWindow() != host)
            { strip.Hide(); return; }
            DockPosition position = tracker.Latest;
            if (position.Host != host || position.Source == "none")
                position = NativeWindow.FallbackDock(host);
            position = position.FollowHost(host);
            MetricSnapshot metrics;
            lock (gate) metrics = latest;
            string key = MetricsStrip.TextFor(metrics);
            bool dark = NativeWindow.IsDarkBackground(position.X, position.Y);
            if (renderedKey != key || renderedScale != position.Scale || renderedDark != dark || !strip.Visible)
            {
                using (Bitmap bitmap = MetricsStrip.Draw(metrics, position.Scale, dark))
                {
                    renderedWidth = bitmap.Width;
                    strip.SetImage(bitmap);
                }
                renderedKey = key; renderedScale = position.Scale; renderedDark = dark;
            }
            if (position.AvailableWidth < renderedWidth) { strip.Hide(); return; }
            strip.MoveWithoutActivation(position.X + position.AvailableWidth - renderedWidth, position.Y);
            string status = String.IsNullOrEmpty(metrics.Status) ? key : metrics.Status;
            tray.Text = ("Codex Metrics · " + status).Substring(0, Math.Min(63, 16 + status.Length));
        }

        protected override void ExitThreadCore()
        {
            stopped = true; timer.Stop(); tracker.Dispose();
            tray.Visible = false; tray.Dispose(); strip.Dispose(); timer.Dispose();
            base.ExitThreadCore();
        }
    }

    internal sealed class MetricsStrip : Form
    {
        public MetricsStrip()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Name = "CodexMetricsStrip";
            Text = "Codex Metrics";
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x08000000 | 0x00000080 | 0x00000020 | 0x00080000; return cp; }
        }
        public static string TextFor(MetricSnapshot data)
        {
            string speed = data.TokensPerSecond.HasValue && data.TokensPerSecond.Value > 0
                ? data.TokensPerSecond.Value.ToString("0.#", CultureInfo.InvariantCulture) : "—";
            string cache = data.CacheHitPercent.HasValue
                ? data.CacheHitPercent.Value.ToString("0", CultureInfo.InvariantCulture) + "%" : "—";
            string source = data.Status == "recent" ? "最近会话 · " : data.Status == "selected" ? "已选会话 · " : "";
            return source + speed + " tok/s    缓存命中 " + cache;
        }
        public static Bitmap Draw(MetricSnapshot data, float scale, bool dark)
        {
            string text = TextFor(data);
            using (Font font = new Font("Segoe UI", 12 * scale, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                SizeF size;
                using (Bitmap measure = new Bitmap(1, 1))
                using (Graphics graphics = Graphics.FromImage(measure)) size = graphics.MeasureString(text, font);
                Bitmap image = new Bitmap((int)Math.Ceiling(size.Width + 28 * scale), (int)Math.Ceiling(25 * scale), PixelFormat.Format32bppArgb);
                using (Graphics graphics = Graphics.FromImage(image))
                using (Brush brush = new SolidBrush(dark ? Color.FromArgb(137, 215, 225) : Color.FromArgb(77, 101, 113)))
                using (Pen pen = new Pen(((SolidBrush)brush).Color, Math.Max(1, scale)))
                {
                    graphics.Clear(Color.Transparent);
                    graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    graphics.DrawArc(pen, 3 * scale, 6 * scale, 13 * scale, 13 * scale, 140, 260);
                    graphics.DrawLine(pen, 9 * scale, 13 * scale, 13 * scale, 9 * scale);
                    graphics.DrawString(text, font, brush, 23 * scale, (image.Height - size.Height) / 2);
                }
                return image;
            }
        }
        public void SetImage(Bitmap image)
        {
            Size = image.Size;
            NativeWindow.SetLayeredImage(Handle, image);
        }
        public void MoveWithoutActivation(int x, int y)
        {
            if (!Visible) Show();
            NativeWindow.SetWindowPos(Handle, new IntPtr(-1), x, y, 0, 0, 0x0001 | 0x0010 | 0x0040);
        }
    }
}
