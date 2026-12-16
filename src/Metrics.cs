using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace CodexMetrics
{
    public sealed class MetricSnapshot
    {
        public string ThreadId;
        public long InputTokens, CachedInputTokens, OutputTokens;
        public double? TokensPerSecond, CacheHitPercent;
        public string Status;
    }

    // Reads Codex's existing files and its conversation-selection broadcast.
    // Neither the database nor the history is ever opened for writing.
    public sealed class MetricsReader : IDisposable
    {
        private readonly string home;
        public string SelectedThreadId;
        private readonly SelectionFollower follower;
        private string currentPath;
        private long offset;
        private readonly MemoryStream pending = new MemoryStream();
        private RolloutMetrics metrics = new RolloutMetrics();

        public MetricsReader(string codexHome)
        {
            home = codexHome;
            follower = new SelectionFollower();
        }

        public static List<KeyValuePair<string, string>> ListRecentThreads(string codexHome)
        {
            var choices = new List<KeyValuePair<string, string>>();
            try
            {
                using (var db = new ReadOnlySqlite(Path.Combine(codexHome, "state_5.sqlite")))
                    foreach (var row in db.Query("SELECT id, substr(title, 1, 40) FROM threads WHERE archived = 0 AND source NOT LIKE '%subagent%' ORDER BY recency_at_ms DESC LIMIT 12", null))
                        choices.Add(new KeyValuePair<string, string>(row[0], row[1]));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (InvalidOperationException) { }
            return choices;
        }

        public MetricSnapshot Read()
        {
            string chosen = SelectedThreadId;
            bool selected = !String.IsNullOrEmpty(chosen);
            string id = selected ? chosen : follower.ThreadId;
            bool exactSelection = selected || follower.HasSelection;
            if (exactSelection && String.IsNullOrEmpty(id))
                return new MetricSnapshot { Status = "waiting" };
            string path = null;
            try
            {
                using (var db = new ReadOnlySqlite(Path.Combine(home, "state_5.sqlite")))
                {
                    var rows = db.Query(exactSelection
                        ? "SELECT id, rollout_path FROM threads WHERE id = ? LIMIT 1"
                        : "SELECT id, rollout_path FROM threads WHERE archived = 0 AND source NOT LIKE '%subagent%' ORDER BY recency_at_ms DESC LIMIT 1", exactSelection ? id : null);
                    if (rows.Count > 0) { id = rows[0][0]; path = rows[0][1]; }
                }
                if (String.IsNullOrEmpty(path))
                    return new MetricSnapshot { ThreadId = id, Status = "waiting" };
                if (path != currentPath)
                {
                    currentPath = path; offset = 0; pending.SetLength(0);
                    metrics = new RolloutMetrics();
                }
                if (!File.Exists(path))
                    return new MetricSnapshot { ThreadId = id, Status = File.Exists(path + ".zst") ? "compressed" : "waiting" };
                ReadAppended(path);
                var result = metrics.Snapshot();
                result.ThreadId = id;
                result.Status = selected ? "selected" : exactSelection ? "current" : "recent";
                return result;
            }
            catch (IOException) { return new MetricSnapshot { ThreadId = id, Status = "unavailable" }; }
            catch (UnauthorizedAccessException) { return new MetricSnapshot { ThreadId = id, Status = "unavailable" }; }
            catch (InvalidOperationException) { return new MetricSnapshot { ThreadId = id, Status = "unavailable" }; }
        }

        private void ReadAppended(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (stream.Length < offset)
                {
                    offset = 0; pending.SetLength(0); metrics = new RolloutMetrics();
                }
                stream.Position = offset;
                long left = Math.Min(stream.Length - offset, 8 * 1024 * 1024);
                var bytes = new byte[65536];
                while (left > 0)
                {
                    int read = stream.Read(bytes, 0, (int)Math.Min(bytes.Length, left));
                    if (read == 0) break;
                    offset += read; left -= read;
                    int start = 0;
                    for (int i = 0; i < read; i++)
                    {
                        if (bytes[i] != 10) continue;
                        pending.Write(bytes, start, i - start);
                        metrics.ProcessLine(Encoding.UTF8.GetString(pending.GetBuffer(), 0, (int)pending.Length));
                        pending.SetLength(0); start = i + 1;
                    }
                    pending.Write(bytes, start, read - start);
                }
            }
        }

        public void Dispose() { follower.Dispose(); pending.Dispose(); }
    }

    internal sealed class RolloutMetrics
    {
        private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue };
        private readonly List<long[]> windows = new List<long[]>();
        private string turnId;
        private long input, cached, output, baselineOutput, turnOutput;
        private double? speed;
        private bool hasTurnUsage;

        public void ProcessLine(string line)
        {
            // Large message/tool records do not need JSON deserialization.
            if (line.IndexOf("token_usage_record", StringComparison.Ordinal) < 0 &&
                line.IndexOf("token_count", StringComparison.Ordinal) < 0 &&
                line.IndexOf("item_completed", StringComparison.Ordinal) < 0 &&
                line.IndexOf("task_started", StringComparison.Ordinal) < 0 &&
                line.IndexOf("task_complete", StringComparison.Ordinal) < 0) return;
            try
            {
                var root = json.DeserializeObject(line) as Dictionary<string, object>;
                var payload = Object(root, "payload");
                if (payload == null) return;
                string type = Text(root, "type");
                if (type == "token_usage_record")
                {
                    EnsureTurn(Text(payload, "turn_id"));
                    ApplyTotals(Object(payload, "thread_token_usage"));
                    var turn = Object(payload, "turn_token_usage");
                    if (turn != null) { hasTurnUsage = true; turnOutput = Number(turn, "output_tokens"); }
                    else if (!hasTurnUsage) turnOutput = Math.Max(0, output - baselineOutput);
                    Measure(); return;
                }
                if (type != "event_msg") return;
                string eventType = Text(payload, "type");
                if (eventType == "task_started") { EnsureTurn(Text(payload, "turn_id")); return; }
                if (eventType == "token_count")
                {
                    var info = Object(payload, "info");
                    ApplyTotals(Object(info, "total_token_usage"));
                    if (!hasTurnUsage) turnOutput = Math.Max(0, output - baselineOutput);
                    Measure(); return;
                }
                if (eventType == "item_completed")
                {
                    var item = Object(payload, "item");
                    string itemType = Text(item, "type");
                    if (!String.Equals(itemType, "Reasoning", StringComparison.OrdinalIgnoreCase) &&
                        !String.Equals(itemType, "AgentMessage", StringComparison.OrdinalIgnoreCase)) return;
                    EnsureTurn(Text(payload, "turn_id"));
                    long start = Number(payload, "started_at_ms"), end = Number(payload, "completed_at_ms");
                    if (start > 0 && end > start) windows.Add(new long[] { start, end });
                    // Usage normally follows the item. If it arrived first, fill the missing sample.
                    if (!speed.HasValue) Measure();
                }
                if (eventType == "task_complete") Measure();
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (FormatException) { }
            catch (OverflowException) { }
        }

        private void EnsureTurn(string id)
        {
            if (String.IsNullOrEmpty(id) || id == turnId) return;
            turnId = id; baselineOutput = output; turnOutput = 0;
            windows.Clear(); speed = null; hasTurnUsage = false;
        }

        private void ApplyTotals(Dictionary<string, object> totals)
        {
            if (totals == null) return;
            input = Number(totals, "input_tokens"); cached = Number(totals, "cached_input_tokens");
            output = Number(totals, "output_tokens");
        }

        private void Measure()
        {
            long milliseconds = UnionMilliseconds(windows);
            if (milliseconds <= 0 || turnOutput <= 0) return;
            double candidate = 1000.0 * turnOutput / milliseconds;
            speed = candidate > 0 && candidate <= 100000 ? (double?)candidate : null;
        }

        public MetricSnapshot Snapshot()
        {
            return new MetricSnapshot { InputTokens = input, CachedInputTokens = cached, OutputTokens = output,
                TokensPerSecond = speed, CacheHitPercent = CachePercent(input, cached) };
        }

        internal static double? CachePercent(long input, long cached)
        {
            return input > 0 && cached >= 0 && cached <= input ? (double?)(100.0 * cached / input) : null;
        }

        internal static long UnionMilliseconds(List<long[]> intervals)
        {
            if (intervals.Count == 0) return 0;
            var sorted = new List<long[]>(intervals);
            sorted.Sort(delegate(long[] a, long[] b) { return a[0].CompareTo(b[0]); });
            long start = sorted[0][0], end = sorted[0][1], sum = 0;
            for (int i = 1; i < sorted.Count; i++)
            {
                if (sorted[i][0] <= end) end = Math.Max(end, sorted[i][1]);
                else { sum += end - start; start = sorted[i][0]; end = sorted[i][1]; }
            }
            return sum + end - start;
        }

        private static Dictionary<string, object> Object(Dictionary<string, object> obj, string key)
        { object value; return obj != null && obj.TryGetValue(key, out value) ? value as Dictionary<string, object> : null; }
        private static string Text(Dictionary<string, object> obj, string key)
        { object value; return obj != null && obj.TryGetValue(key, out value) ? value as string : null; }
        private static long Number(Dictionary<string, object> obj, string key)
        { object value; return obj != null && obj.TryGetValue(key, out value) && value != null ? Convert.ToInt64(value) : 0; }
    }

    internal sealed class SelectionFollower : IDisposable
    {
        private readonly ManualResetEvent stop = new ManualResetEvent(false);
        private NamedPipeClientStream pipe;
        private volatile string threadId;
        private volatile bool hasSelection;
        public string ThreadId { get { return threadId; } }
        public bool HasSelection { get { return hasSelection; } }

        public SelectionFollower()
        {
            var thread = new Thread(Listen); thread.IsBackground = true; thread.Name = "Codex selection"; thread.Start();
        }

        private void Listen()
        {
            var json = new JavaScriptSerializer();
            while (!stop.WaitOne(0))
            {
                try
                {
                    using (var connection = new NamedPipeClientStream(".", "codex-ipc", PipeDirection.InOut, PipeOptions.Asynchronous))
                    {
                        pipe = connection; connection.Connect(1000);
                        string init = json.Serialize(new { type = "request", requestId = Guid.NewGuid().ToString(),
                            sourceClientId = "codex-metrics-extension", version = 0, method = "initialize",
                            @params = new { clientType = "codex-metrics-extension" } });
                        var bytes = Encoding.UTF8.GetBytes(init);
                        var length = BitConverter.GetBytes(bytes.Length);
                        connection.Write(length, 0, length.Length); connection.Write(bytes, 0, bytes.Length); connection.Flush();
                        var reader = new BinaryReader(connection, Encoding.UTF8);
                        while (!stop.WaitOne(0))
                        {
                            int size = reader.ReadInt32();
                            if (size <= 0 || size > 8 * 1024 * 1024) break;
                            byte[] message = reader.ReadBytes(size);
                            if (message.Length != size) break;
                            var frame = json.DeserializeObject(Encoding.UTF8.GetString(message)) as Dictionary<string, object>;
                            object method, parameters, value;
                            if (frame == null || !frame.TryGetValue("method", out method) ||
                                (string)method != "thread-stream-following-changed" || !frame.TryGetValue("params", out parameters)) continue;
                            var payload = parameters as Dictionary<string, object>;
                            if (payload != null && payload.TryGetValue("conversationId", out value))
                            {
                                threadId = value as string; hasSelection = true;
                            }
                        }
                    }
                }
                catch (IOException) { }
                catch (TimeoutException) { }
                catch (UnauthorizedAccessException) { }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
                catch (ArgumentException) { }
                finally { pipe = null; hasSelection = false; threadId = null; }
                stop.WaitOne(5000);
            }
        }

        public void Dispose()
        {
            stop.Set(); var active = pipe; if (active != null) active.Dispose();
        }
    }

    internal sealed class ReadOnlySqlite : IDisposable
    {
        private IntPtr database;
        public ReadOnlySqlite(string path)
        {
            if (!File.Exists(path) || sqlite3_open_v2(Utf8(path), out database, 1, IntPtr.Zero) != 0)
            { Dispose(); throw new InvalidOperationException("Codex database is unavailable."); }
            sqlite3_busy_timeout(database, 150);
        }

        public List<string[]> Query(string sql, string parameter)
        {
            var rows = new List<string[]>(); IntPtr statement;
            if (sqlite3_prepare_v2(database, Utf8(sql), -1, out statement, IntPtr.Zero) != 0)
                throw new InvalidOperationException("Codex database schema is unsupported.");
            try
            {
                if (parameter != null)
                {
                    byte[] encoded = Utf8(parameter);
                    sqlite3_bind_text(statement, 1, encoded, encoded.Length - 1, new IntPtr(-1));
                }
                while (sqlite3_step(statement) == 100)
                {
                    int count = sqlite3_column_count(statement); var row = new string[count];
                    for (int i = 0; i < count; i++)
                    {
                        IntPtr text = sqlite3_column_text(statement, i);
                        int length = sqlite3_column_bytes(statement, i);
                        if (text == IntPtr.Zero) continue;
                        byte[] bytes = new byte[length]; Marshal.Copy(text, bytes, 0, length); row[i] = Encoding.UTF8.GetString(bytes);
                    }
                    rows.Add(row);
                }
            }
            finally { sqlite3_finalize(statement); }
            return rows;
        }

        private static byte[] Utf8(string value) { return Encoding.UTF8.GetBytes(value + "\0"); }
        public void Dispose() { if (database != IntPtr.Zero) { sqlite3_close(database); database = IntPtr.Zero; } }
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_open_v2(byte[] path, out IntPtr db, int flags, IntPtr vfs);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_busy_timeout(IntPtr db, int milliseconds);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int bytes, out IntPtr statement, IntPtr tail);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_text(IntPtr statement, int index, byte[] value, int bytes, IntPtr destructor);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_step(IntPtr statement);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_column_count(IntPtr statement);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sqlite3_column_text(IntPtr statement, int column);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_column_bytes(IntPtr statement, int column);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_finalize(IntPtr statement);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_close(IntPtr db);
    }
}
