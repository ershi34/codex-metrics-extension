using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace CodexMetrics.Tests
{
    public static class MetricsTests
    {
        private static int assertions;
        [STAThread]
        public static int Main()
        {
            Check(!RolloutMetrics.CachePercent(0, 0).HasValue, "zero denominator is unknown");
            Check(!RolloutMetrics.CachePercent(10, 12).HasValue, "invalid cached subset is unknown");
            Equal(83, RolloutMetrics.CachePercent(1000, 830).Value, "cache ratio");
            Check(RolloutMetrics.UnionMilliseconds(new List<long[]> { new long[] { 10, 5010 }, new long[] { 4010, 10010 }, new long[] { 20010, 22010 } }) == 12000, "overlapping model windows are unioned; tool gaps remain excluded");
            var metrics = new RolloutMetrics();
            Feed(metrics, "event_msg", new { type = "task_started", turn_id = "a" });
            Feed(metrics, "event_msg", new { type = "item_completed", turn_id = "a", started_at_ms = 1000, completed_at_ms = 6000, item = new { type = "Reasoning" } });
            Feed(metrics, "event_msg", new { type = "item_completed", turn_id = "a", started_at_ms = 5000, completed_at_ms = 11000, item = new { type = "AgentMessage" } });
            Feed(metrics, "event_msg", new { type = "item_completed", turn_id = "a", started_at_ms = 11000, completed_at_ms = 1011000, item = new { type = "CommandExecution" } });
            object totals = new { input_tokens = 1000, cached_input_tokens = 830, output_tokens = 2000, reasoning_output_tokens = 800 };
            var usage = new { turn_id = "a", thread_token_usage = totals, turn_token_usage = totals };
            Feed(metrics, "token_usage_record", usage);
            Feed(metrics, "event_msg", new { type = "token_count", info = new { total_token_usage = totals } });
            Feed(metrics, "token_usage_record", usage);
            Equal(200, metrics.Snapshot().TokensPerSecond.Value, "model-only speed uses official output once, including reasoning subset once");
            Equal(83, metrics.Snapshot().CacheHitPercent.Value, "modern and legacy duplicates replace totals");
            Check(metrics.Snapshot().OutputTokens == 2000 && metrics.Snapshot().InputTokens == 1000, "duplicated carriers do not sum");
            Feed(metrics, "event_msg", new { type = "task_started", turn_id = "b" });
            Check(!metrics.Snapshot().TokensPerSecond.HasValue, "new turn clears previous throughput");
            Feed(metrics, "event_msg", new { type = "item_completed", turn_id = "b", started_at_ms = 2000000, completed_at_ms = 2001000, item = new { type = "AgentMessage" } });
            Feed(metrics, "event_msg", new { type = "token_count", info = new { total_token_usage = new { input_tokens = 1500, cached_input_tokens = 830, output_tokens = 2100 } } });
            Equal(100, metrics.Snapshot().TokensPerSecond.Value, "legacy carrier uses per-turn cumulative difference");
            metrics.ProcessLine("{\"type\":\"token_usage_record\",garbage");
            Check(metrics.Snapshot().OutputTokens == 2100, "malformed record leaves reading intact");
            using (var strip = new MetricsStrip())
            {
                using (var image = MetricsStrip.Draw(new MetricSnapshot(), 1, false)) strip.SetImage(image);
                strip.MoveWithoutActivation(-10000, -10000);
                Check(strip.Visible && NativeWindow.IsWindowVisible(strip.Handle), "native and managed visibility agree");
                strip.Hide();
                Check(!NativeWindow.IsWindowVisible(strip.Handle), "background hide really hides native overlay");
            }
            Console.WriteLine("PASS: " + assertions + " assertions.");
            return 0;
        }
        private static void Feed(RolloutMetrics target, string type, object payload)
        { target.ProcessLine(new JavaScriptSerializer().Serialize(new { type = type, payload = payload })); }
        private static void Check(bool condition, string message)
        { if (!condition) throw new Exception(message); assertions++; }
        private static void Equal(double expected, double actual, string message)
        { Check(Math.Abs(expected - actual) < 0.000001, message + ": expected " + expected + ", got " + actual); }
    }
}
