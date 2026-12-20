using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Text;
using MelonLoader;
using UnityEngine;

namespace SeamlessOutdoors
{
    // An opt-in sample of main-thread callbacks and their largest snow systems.
    internal static class SnowProfiler
    {
        private const float SAMPLE_SECONDS = 30f;
        private static readonly string[] Names = { "Update total", "LateUpdate total", "Clock", "Snow world total", "Terrain detail", "Near chunks", "Fine trails", "Far layers", "Decks", "Object caps", "Vanilla snow", "Roofs", "Items", "Core and interactions" };
        private static readonly long[] Total = new long[Names.Length], Maximum = new long[Names.Length];
        private static readonly int[] Calls = new int[Names.Length];
        private static readonly List<float> FrameTimes = new List<float>();
        private static float s_Started;
        private const int GraphSize = 300;
        private static readonly float[] GraphFrames = new float[GraphSize], GraphMod = new float[GraphSize];
        private static int s_GraphHead, s_GraphCount;
        private static long s_FrameMod, s_PreviousFrameMod;
        private struct Sample
        {
            public float Frame, Mod, Near, Trails, Far, Caps, Other;
            public float BudgetScale, BudgetP95, BudgetAverage, BudgetTarget, BackgroundBuildBudget, BackgroundRedrawBudget;
            public OpStats Op0, Op1, Op2, Op3, Op4, Op5;
            public OpStats Op6, Op7, Op8, Op9;
            public int BuildBefore, RedrawBefore, CoreBefore, AddBefore, TrailBefore;
            public int BuildAfter, RedrawAfter, CoreAfter, AddAfter, TrailAfter;
        }
        private static readonly Sample[] Graph = new Sample[GraphSize];
        private static readonly List<Sample> Samples = new List<Sample>();
        private static Sample s_Current, s_Previous;
        private static long s_Near, s_Trails, s_Far, s_Caps;
        private struct OpStats { public int Count; public double Sum, Min, Max; }
        private const int OperationKinds = 10;
        private static readonly string[] OperationNames = { "urgent ground step", "urgent mesh step", "urgent redraw", "background ground step", "background mesh step", "background redraw", "trail add (incl rebuild)", "trail near redraw", "trail far redraw", "trail chunk recut" };
        private static readonly OpStats[,] Operations = new OpStats[GraphSize, OperationKinds];
        private static readonly OpStats[] CurrentOperations = new OpStats[OperationKinds];
        private static int s_OpHead, s_OpFrames;
        public static bool Visible { get; set; }
        public static bool Running { get; private set; }
        public static long Start() => Running && !ModServices.SnowWorld.Priming ? Stopwatch.GetTimestamp() : 0;
        public static void Operation(int kind, long start)
        {
            if (start == 0 || !Running) return;
            double ms = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
            var a = CurrentOperations[kind];
            if (a.Count == 0 || ms < a.Min) a.Min = ms;
            if (ms > a.Max) a.Max = ms;
            a.Sum += ms; a.Count++; CurrentOperations[kind] = a;
        }
        private static OpStats RecentOperation(int kind)
        {
            var result = new OpStats();
            for (int i = 0; i < s_OpFrames; i++)
            {
                var a = Operations[i, kind];
                if (a.Count == 0) continue;
                if (result.Count == 0 || a.Min < result.Min) result.Min = a.Min;
                result.Max = Math.Max(result.Max, a.Max); result.Count += a.Count; result.Sum += a.Sum;
            }
            return result;
        }
        public static void End(int section, long start)
        {
            if (start == 0 || !Running) return;
            long elapsed = Stopwatch.GetTimestamp() - start;
            Total[section] += elapsed;
            if (section == 0 || section == 1) s_FrameMod += elapsed;
            if (section == 5) s_Near += elapsed;
            if (section == 6) s_Trails += elapsed;
            if (section == 7) s_Far += elapsed;
            if (section == 9) s_Caps += elapsed;
            if (elapsed > Maximum[section]) Maximum[section] = elapsed;
            Calls[section]++;
        }
        public static void Toggle()
        {
            if (Running) { Report(); return; }
            Array.Clear(Total, 0, Total.Length); Array.Clear(Maximum, 0, Maximum.Length); Array.Clear(Calls, 0, Calls.Length);
            FrameTimes.Clear(); s_Started = Time.realtimeSinceStartup; Running = true;
            Chunks.Clear(); Array.Clear(StageTicks, 0, StageTicks.Length); Array.Clear(StageMax, 0, StageMax.Length); Array.Clear(StageCalls, 0, StageCalls.Length); s_Job = null;
            s_GraphHead = s_GraphCount = 0; s_FrameMod = s_PreviousFrameMod = 0; Visible = true;
            s_Current = s_Previous = default; s_Near = s_Trails = s_Far = s_Caps = 0; Samples.Clear();
            Array.Clear(Operations, 0, Operations.Length); Array.Clear(CurrentOperations, 0, CurrentOperations.Length); s_OpHead = s_OpFrames = 0;
            MelonLogger.Msg("[PROFILE] Started 30-second sample; F6 stops early. Results will appear in MelonLoader/Latest.log.");
        }
        public static void BeginFrame()
        {
            if (!Running) return;
            ModServices.SnowWorld.ProfileQueues(out s_Current.BuildBefore, out s_Current.RedrawBefore, out s_Current.CoreBefore);
            ModServices.SnowFine.ProfileQueues(out s_Current.AddBefore, out s_Current.TrailBefore);
        }
        // The last frames' times, kept while the window is shown or a sample runs (not tied to the adaptive budget).
        private const int RecentSize = 120;
        private static readonly float[] Recent = new float[RecentSize], RecentSorted = new float[RecentSize];
        private static int s_RecentHead, s_RecentCount;
        private static void RecentStats(out float average, out float p95, out float maximum)
        {
            average = p95 = maximum = 0f;
            if (s_RecentCount == 0) return;
            Array.Copy(Recent, RecentSorted, s_RecentCount);
            Array.Sort(RecentSorted, 0, s_RecentCount);
            float sum = 0f;
            for (int i = 0; i < s_RecentCount; i++) sum += RecentSorted[i];
            average = sum / s_RecentCount;
            p95 = RecentSorted[Math.Min(s_RecentCount - 1, (int)(s_RecentCount * 0.95f))];
            maximum = RecentSorted[s_RecentCount - 1];
        }
        public static void Frame()
        {
            if (Visible || Running)
            {
                Recent[s_RecentHead] = Time.unscaledDeltaTime * 1000f;
                s_RecentHead = (s_RecentHead + 1) % RecentSize;
                if (s_RecentCount < RecentSize) s_RecentCount++;
            }
            if (!Running) return;
            s_Current.Op0 = CurrentOperations[0]; s_Current.Op1 = CurrentOperations[1]; s_Current.Op2 = CurrentOperations[2];
            s_Current.Op3 = CurrentOperations[3]; s_Current.Op4 = CurrentOperations[4]; s_Current.Op5 = CurrentOperations[5];
            s_Current.Op6 = CurrentOperations[6]; s_Current.Op7 = CurrentOperations[7]; s_Current.Op8 = CurrentOperations[8]; s_Current.Op9 = CurrentOperations[9];
            for (int i = 0; i < OperationKinds; i++) { Operations[s_OpHead, i] = CurrentOperations[i]; CurrentOperations[i] = default; }
            s_OpHead = (s_OpHead + 1) % GraphSize; if (s_OpFrames < GraphSize) s_OpFrames++;
            FrameTimes.Add(Time.unscaledDeltaTime * 1000f);
            // deltaTime describes the previous frame; align it with the previous frame's callbacks.
            if (FrameTimes.Count > 1)
            {
                GraphFrames[s_GraphHead] = Time.unscaledDeltaTime * 1000f;
                GraphMod[s_GraphHead] = (float)(s_PreviousFrameMod * 1000.0 / Stopwatch.Frequency);
                s_Previous.Frame = GraphFrames[s_GraphHead];
                Graph[s_GraphHead] = s_Previous;
                Samples.Add(s_Previous);
                s_GraphHead = (s_GraphHead + 1) % GraphSize;
                if (s_GraphCount < GraphSize) s_GraphCount++;
            }
            ModServices.SnowWorld.ProfileQueues(out s_Current.BuildAfter, out s_Current.RedrawAfter, out s_Current.CoreAfter);
            ModServices.SnowFine.ProfileQueues(out s_Current.AddAfter, out s_Current.TrailAfter);
            double tickMs = 1000.0 / Stopwatch.Frequency;
            s_Current.Mod = (float)(s_FrameMod * tickMs);
            s_Current.Near = (float)(s_Near * tickMs); s_Current.Trails = (float)(s_Trails * tickMs);
            s_Current.Far = (float)(s_Far * tickMs); s_Current.Caps = (float)(s_Caps * tickMs);
            s_Current.Other = Math.Max(0f, s_Current.Mod - s_Current.Near - s_Current.Trails - s_Current.Far - s_Current.Caps);
            s_Current.BudgetScale = 1f; s_Current.BudgetP95 = 0f; s_Current.BudgetTarget = 0f;
            s_Current.BudgetAverage = 0f;
            s_Current.BackgroundBuildBudget = (float)(2.5 * (ModServices.SnowWorld.Warming ? 2 : 1));
            s_Current.BackgroundRedrawBudget = 1.5f;
            s_Previous = s_Current; s_Current = default; s_Near = s_Trails = s_Far = s_Caps = 0;
            s_PreviousFrameMod = s_FrameMod; s_FrameMod = 0;
            if (Time.realtimeSinceStartup - s_Started >= SAMPLE_SECONDS) Report();
        }

        public static void Draw()
        {
            if (!Visible || Event.current.type != EventType.Repaint) return;
            const float x = 20f, width = 2f, height = 90f, scale = 20f;
            float bottom = Screen.height - 25f;
            var tex = Texture2D.whiteTexture;
            var saved = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.82f);
            GUI.DrawTexture(new Rect(x, bottom - height - 293f, GraphSize * width, height + 293f), tex);
            for (int k = 0; k < s_OpFrames; k++)
            {
                int i = (s_OpHead - s_OpFrames + k + GraphSize) % GraphSize;
                double urgent = 0, background = 0, trails = 0;
                for (int j = 0; j < 3; j++) urgent += Operations[i, j].Sum;
                for (int j = 3; j < 6; j++) background += Operations[i, j].Sum;
                for (int j = 6; j < 10; j++) trails += Operations[i, j].Sum;
                float y = bottom, remaining = height;
                DrawBar(tex, x + k * width, width, ref y, ref remaining, (float)urgent, height, scale, new Color(1f, 0.55f, 0.2f));
                DrawBar(tex, x + k * width, width, ref y, ref remaining, (float)background, height, scale, new Color(0.3f, 0.9f, 1f));
                DrawBar(tex, x + k * width, width, ref y, ref remaining, (float)trails, height, scale, new Color(0.3f, 1f, 0.4f));
            }
            GUI.color = saved;
            double factor = 1.0;
            double warm = ModServices.SnowWorld.Warming ? 2.0 : 1.0;
            var sb = new StringBuilder();
            sb.Append($"Snow budget profiler {(Running ? "RECORDING" : "STOPPED")} | F6 record/stop | F5 show/hide\n");
            RecentStats(out float recentAverage, out float recentP95, out float recentMaximum);
            sb.Append($"Frame, last {s_RecentCount}: average {recentAverage:F2} ms ({(recentAverage > 0f ? 1000f / recentAverage : 0f):F0} FPS), p95 {recentP95:F2} ms, max {recentMaximum:F2} ms\n");
            sb.Append($"Background caps: build {2.5 * warm * factor:F2} ms, redraw {1.5 * factor:F2} ms\n");
            sb.Append("Shared chunk budget 8 ms (warm up to 16); soft limits.\n");
            sb.Append($"Last {s_OpFrames} frames: operation min / avg / max ms (number of calls)\n");
            for (int j = 0; j < OperationKinds; j++)
            {
                var op = RecentOperation(j);
                sb.Append(op.Count > 0 ? $"{OperationNames[j]}: {op.Min:F2} / {op.Sum / op.Count:F2} / {op.Max:F2} ({op.Count})\n" : $"{OperationNames[j]}: no calls\n");
            }
            sb.Append("Bars: urgent orange, background cyan, trail work green; 0-20 ms/frame (clipped).");
            GUI.Label(new Rect(x + 5f, bottom - height - 290f, 595f, 290f), sb.ToString());
        }
        private static void DrawBar(Texture2D tex, float x, float width, ref float bottom, ref float remaining, float ms, float height, float scale, Color color)
        {
            float h = Math.Max(0f, Math.Min(ms * height / scale, remaining));
            if (h <= 0f) return;
            GUI.color = color;
            GUI.DrawTexture(new Rect(x, bottom - h, width, h), tex);
            bottom -= h; remaining -= h;
        }
        // ---- Ground analysis stage by stage. SnowGround.Analyse calls Mark(stage) as each stage starts; the time since the
        // last mark goes to the stage before it. A job's own stage is kept in its ProfiledJob, so a parked job that is
        // resumed later is still booked to the right stage. ----
        internal static readonly string[] StageNames = { "heights (CellHeight)", "overlap box + collider filter", "SnowShape (wind drift)", "FindHuts", "huts cut out", "close thin gaps", "slope + mouth taper", "BuildField", "crop copy", "mesh: Rebuild", "mesh: Retriangulate + components",
            "rebuild full: base surface (BuildBase)", "rebuild full: marks (raw + blur)", "rebuild full: shown depth", "rebuild full: Ceiling", "rebuild full: EnsureBend", "rebuild full: vertices + normals", "rebuild full: edge crossings", "rebuild full: PlaceSkirts", "rebuild full: mesh upload + bounds", "rebuild full: notify trails + decks",
            "rebuild part: base surface (BuildBase)", "rebuild part: marks (raw + blur)", "rebuild part: shown depth", "rebuild part: Ceiling", "rebuild part: EnsureBend", "rebuild part: vertices + normals", "rebuild part: edge crossings", "rebuild part: PlaceSkirts", "rebuild part: mesh upload + bounds", "rebuild part: notify trails + decks",
            "trail patch: read steps + smooth (ReadRemoved)", "trail patch: surface from chunks (Place, SurfaceAt)", "trail patch: heights from removed snow", "trail patch: vertices + normals + quads", "trail patch: skirt", "trail patch: edge face + triangles", "trail patch: mesh upload + bounds" };
        internal const int AnalysisStages = 9;
        internal static readonly string[] CountNames = { "overlap hits", "colliders kept", "huts", "terrain height misses", "new things in SnowShape", "GetHeight calls", "GetHeight ns", "IsHole calls", "IsHole ns", "ice raycasts", "ice raycast ns" };
        private static readonly long[] StageTicks = new long[StageNames.Length], StageMax = new long[StageNames.Length];
        private static readonly int[] StageCalls = new int[StageNames.Length];
        private static readonly List<ChunkRecord> Chunks = new List<ChunkRecord>();
        private static ProfiledJob s_Job;
        private static long s_Mark;
        private struct ChunkRecord
        {
            public int ChunkX, ChunkZ, Slices;
            public bool Partial;
            public float StartedAt;
            public double LatencyMs, ActiveMs;
            public double[] StageMs;
            public int[] Counts;
        }
        internal static long JobBegin(ProfiledJob job)
        {
            long start = Start();
            if (start == 0) { job.Partial = true; return 0; }
            s_Job = job; s_Mark = start;
            return start;
        }
        public static void Mark(int stage)
        {
            if (s_Job == null) return;
            long now = Stopwatch.GetTimestamp();
            if (s_Job.Stage >= 0) s_Job.Ticks[s_Job.Stage] += now - s_Mark;
            s_Mark = now; s_Job.Stage = stage;
        }
        // A call into the game made for the analysis: its number (kind) and time in nanoseconds (kind + 1).
        public static void Interop(int kind, long start)
        {
            if (start == 0 || s_Job == null) return;
            s_Job.Counts[kind]++;
            s_Job.Counts[kind + 1] += (int)((Stopwatch.GetTimestamp() - start) * 1000000000.0 / Stopwatch.Frequency);
        }
        public static void Count(int kind, int number)
        {
            if (s_Job != null) s_Job.Counts[kind] += number;
        }
        internal static void JobEnd(ProfiledJob job, long start, bool finished)
        {
            if (start == 0) return;
            long now = Stopwatch.GetTimestamp();
            if (job.Stage >= 0) job.Ticks[job.Stage] += now - s_Mark;
            job.Active += now - start; job.Slices++; s_Job = null;
            if (!finished) return;
            double tickMs = 1000.0 / Stopwatch.Frequency;
            var record = new ChunkRecord
            {
                ChunkX = job.ChunkX, ChunkZ = job.ChunkZ, Slices = job.Slices, Partial = job.Partial, StartedAt = job.Created - s_Started,
                LatencyMs = (Time.realtimeSinceStartup - job.Created) * 1000.0, ActiveMs = job.Active * tickMs,
                StageMs = new double[AnalysisStages], Counts = (int[])job.Counts.Clone(),
            };
            for (int i = 0; i < AnalysisStages; i++) record.StageMs[i] = job.Ticks[i] * tickMs;
            Chunks.Add(record);
        }
        // The time since the last lap (or the start) goes to a stage, and a new lap begins.
        public static void Lap(int stage, ref long mark)
        {
            if (mark == 0 || !Running) return;
            long now = Stopwatch.GetTimestamp(), elapsed = now - mark;
            mark = now;
            StageTicks[stage] += elapsed; StageCalls[stage]++;
            if (elapsed > StageMax[stage]) StageMax[stage] = elapsed;
        }
        // A step of a chunk's mesh (stages 9 and 10), timed by the caller.
        public static void Stage(int stage, long start)
        {
            if (start == 0 || !Running) return;
            long elapsed = Stopwatch.GetTimestamp() - start;
            StageTicks[stage] += elapsed; StageCalls[stage]++;
            if (elapsed > StageMax[stage]) StageMax[stage] = elapsed;
        }
        private static void WriteChunks()
        {
            try
            {
                string directory = Path.Combine(Environment.CurrentDirectory, "UserData", "SnowProfiles");
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, "chunks-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".csv");
                var text = new StringBuilder("chunk_x,chunk_z,started_s,latency_ms,active_ms,slices,partial");
                for (int i = 0; i < AnalysisStages; i++) text.Append(",stage").Append(i).Append("_ms");
                foreach (string name in CountNames) text.Append(',').Append(name.Replace(' ', '_').Replace("(", "").Replace(")", ""));
                text.Append('\n');
                var inv = CultureInfo.InvariantCulture;
                foreach (var c in Chunks)
                {
                    text.AppendFormat(inv, "{0},{1},{2:F3},{3:F1},{4:F2},{5},{6}", c.ChunkX, c.ChunkZ, c.StartedAt, c.LatencyMs, c.ActiveMs, c.Slices, c.Partial ? 1 : 0);
                    foreach (double ms in c.StageMs) text.AppendFormat(inv, ",{0:F2}", ms);
                    foreach (int n in c.Counts) text.Append(',').Append(n);
                    text.Append('\n');
                }
                File.WriteAllText(path, text.ToString());
                MelonLogger.Msg($"[PROFILE] Per-chunk CSV: {path} ({Chunks.Count} chunks).");
            }
            catch (Exception e) { MelonLogger.Warning("[PROFILE] Could not write per-chunk CSV: " + e.Message); }
        }
        private static void ReportGround()
        {
            double seconds = Math.Max(0.001, Time.realtimeSinceStartup - s_Started), tickMs = 1000.0 / Stopwatch.Frequency;
            var whole = new List<ChunkRecord>();
            foreach (var c in Chunks) if (!c.Partial) whole.Add(c);
            MelonLogger.Msg($"[PROFILE] Ground analysis: {Chunks.Count} chunks finished in {seconds:F1} s ({Chunks.Count / seconds:F2}/s), {whole.Count} measured whole; a chunk is {SnowState.BLOCK * SnowState.CELL:F1} m wide.");
            if (whole.Count > 0)
            {
                var latency = new List<double>(); double active = 0, activeMax = 0; var stageSum = new double[AnalysisStages]; var stageMax = new double[AnalysisStages]; var countSum = new long[CountNames.Length]; long slices = 0;
                foreach (var c in whole)
                {
                    latency.Add(c.LatencyMs); active += c.ActiveMs; activeMax = Math.Max(activeMax, c.ActiveMs); slices += c.Slices;
                    for (int i = 0; i < AnalysisStages; i++) { stageSum[i] += c.StageMs[i]; stageMax[i] = Math.Max(stageMax[i], c.StageMs[i]); }
                    for (int i = 0; i < CountNames.Length; i++) countSum[i] += c.Counts[i];
                }
                latency.Sort();
                int n = whole.Count;
                MelonLogger.Msg($"[PROFILE] Per chunk, from start to done: average {latency.Average():F0} ms, p95 {latency[Math.Min(n - 1, (int)(n * 0.95))]:F0} ms, max {latency[n - 1]:F0} ms. Worked on: {active / n:F1} ms on average, {activeMax:F1} ms at most, {(double)slices / n:F1} slices.");
                for (int i = 0; i < AnalysisStages; i++)
                    MelonLogger.Msg($"[PROFILE]   {StageNames[i]}: {stageSum[i] / n:F2} ms/chunk ({(active > 0 ? 100.0 * stageSum[i] / active : 0):F0}%), {stageMax[i]:F1} ms at most.");
                for (int i = 0; i < CountNames.Length; i++) MelonLogger.Msg($"[PROFILE]   {CountNames[i]}: {(double)countSum[i] / n:F1} per chunk.");
            }
            for (int i = AnalysisStages; i < StageNames.Length; i++)
                if (StageCalls[i] > 0) MelonLogger.Msg($"[PROFILE] {StageNames[i]}: {StageTicks[i] * tickMs / StageCalls[i]:F2} ms per call, {StageMax[i] * tickMs:F2} ms at most, {StageCalls[i]} calls.");
        }
        private static void WriteSamples()
        {
            try
            {
                string directory = Path.Combine(Environment.CurrentDirectory, "UserData", "SnowProfiles");
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, "snow-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".csv");
                var text = new StringBuilder("frame,frame_ms,mod_ms,near_ms,trails_ms,far_ms,caps_ms,other_ms,near_build_before,near_redraw_before,core_before,trail_add_before,trail_redraw_before,near_build_after,near_redraw_after,core_after,trail_add_after,trail_redraw_after,budget_scale,budget_p95_ms,budget_target_ms,background_build_budget_ms,background_redraw_budget_ms");
                text.Append(",budget_avg_ms");
                string[] names = { "urgent_ground", "urgent_mesh", "urgent_redraw", "background_ground", "background_mesh", "background_redraw", "trail_add", "trail_near_redraw", "trail_far_redraw", "trail_chunk_recut" };
                foreach (string name in names) text.Append($",{name}_count,{name}_sum_ms,{name}_min_ms,{name}_max_ms");
                text.Append('\n');
                var inv = CultureInfo.InvariantCulture;
                for (int i = 0; i < Samples.Count; i++)
                {
                    var a = Samples[i];
                    text.AppendFormat(inv, "{0},{1:F3},{2:F3},{3:F3},{4:F3},{5:F3},{6:F3},{7:F3},{8},{9},{10},{11},{12},{13},{14},{15},{16},{17},{18:F3},{19:F3},{20:F3},{21:F3},{22:F3}", i, a.Frame, a.Mod, a.Near, a.Trails, a.Far, a.Caps, a.Other, a.BuildBefore, a.RedrawBefore, a.CoreBefore, a.AddBefore, a.TrailBefore, a.BuildAfter, a.RedrawAfter, a.CoreAfter, a.AddAfter, a.TrailAfter, a.BudgetScale, a.BudgetP95, a.BudgetTarget, a.BackgroundBuildBudget, a.BackgroundRedrawBudget);
                    text.AppendFormat(inv, ",{0:F3}", a.BudgetAverage);
                    foreach (var op in new[] { a.Op0, a.Op1, a.Op2, a.Op3, a.Op4, a.Op5, a.Op6, a.Op7, a.Op8, a.Op9 }) text.AppendFormat(inv, ",{0},{1:F3},{2:F3},{3:F3}", op.Count, op.Sum, op.Min, op.Max);
                    text.Append('\n');
                }
                File.WriteAllText(path, text.ToString());
                MelonLogger.Msg($"[PROFILE] Per-frame CSV: {path} ({Samples.Count} frames). Queues are counts at start/end of mod callbacks; parked build jobs included in missing.");
            }
            catch (Exception e) { MelonLogger.Warning("[PROFILE] Could not write per-frame CSV: " + e.Message); }
        }
        private static void Report()
        {
            Running = false;
            WriteSamples();
            WriteChunks();
            ReportGround();
            for (int i = 0; i < OperationKinds; i++)
            {
                var op = RecentOperation(i);
                if (op.Count > 0) MelonLogger.Msg($"[PROFILE] Last {s_OpFrames} frames, {OperationNames[i]}: {op.Min:F3} / {op.Sum / op.Count:F3} / {op.Max:F3} ms min/avg/max, {op.Count} calls.");
            }
            int frames = FrameTimes.Count;
            float seconds = Time.realtimeSinceStartup - s_Started;
            if (frames == 0) { MelonLogger.Msg("[PROFILE] No frames sampled."); return; }
            float average = FrameTimes.Average();
            FrameTimes.Sort();
            float p95 = FrameTimes[Math.Min(frames - 1, (int)(frames * 0.95f))], p99 = FrameTimes[Math.Min(frames - 1, (int)(frames * 0.99f))];
            double scale = 1000.0 / Stopwatch.Frequency;
            MelonLogger.Msg($"[PROFILE] {seconds:F1} s, {frames} frames; frame time average {average:F2} ms ({1000f / average:F0} FPS), p95 {p95:F2} ms, p99 {p99:F2} ms, max {FrameTimes[frames - 1]:F2} ms. Wall-clock main thread only; frame time includes whole game.");
            MelonLogger.Msg($"[PROFILE] Mod Update + LateUpdate: {(Total[0] + Total[1]) * scale / frames:F3} ms/frame average. Excludes Harmony callbacks, loading, background work and GPU.");
            for (int index = 0; index < Names.Length; index++)
                MelonLogger.Msg($"[PROFILE] {Names[index]}: {Total[index] * scale / frames:F3} ms/frame, {Maximum[index] * scale:F3} ms max call, {Calls[index]} calls.");
            MelonLogger.Msg("[PROFILE] World total includes its named subsections; do not add them together. Samples include profiler overhead.");
        }
    }

    // A ground analysis (SnowGround.Analyse) run with its time booked stage by stage while the profiler records.
    internal sealed class ProfiledJob : System.Collections.Generic.IEnumerator<ChunkGround>
    {
        private readonly System.Collections.Generic.IEnumerator<ChunkGround> m_Inner;
        internal readonly int ChunkX, ChunkZ;
        internal readonly float Created = UnityEngine.Time.realtimeSinceStartup;
        internal readonly long[] Ticks = new long[SnowProfiler.AnalysisStages];
        internal readonly int[] Counts = new int[SnowProfiler.CountNames.Length];
        internal int Stage = -1, Slices;
        internal long Active;
        internal bool Partial;

        public ProfiledJob(int chunkX, int chunkZ, int mask)
        {
            ChunkX = chunkX; ChunkZ = chunkZ;
            m_Inner = SnowGround.Analyse(chunkX, chunkZ, mask);
        }
        public ChunkGround Current => m_Inner.Current;
        object System.Collections.IEnumerator.Current => m_Inner.Current;
        public bool MoveNext()
        {
            long start = SnowProfiler.JobBegin(this);
            bool more = m_Inner.MoveNext();
            // Done when it has no more, or has just handed over its result.
            SnowProfiler.JobEnd(this, start, !more || m_Inner.Current != null);
            return more;
        }
        public void Reset() { }
        public void Dispose() { m_Inner.Dispose(); }
    }
}
