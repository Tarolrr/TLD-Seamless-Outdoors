using Il2Cpp;
using MelonLoader;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using UnityEngine;

namespace SeamlessOutdoors
{
    // F4 (debug keys): analyses the 3 x 3 chunks round the player with the usual pad and with smaller ones, then
    //  - compares each smaller pad with the usual one, and
    //  - compares neighbouring chunks on the cells they share (the property the pad exists for), for every pad,
    // and logs what was in range (cells with no ground, cap-limited, porch), so a zero can be told from "nothing there",
    // and two controls that must show a difference. Runs a few ms a frame and logs each analysis before it starts: if the
    // game stops, the last line names the chunk and pad. F4 again while it runs cancels it.
    internal static class PadCheck
    {
        private static readonly int[] Pads = { 8, 12, 16, 20, 24, 32 };
        private const double FRAME_MS = 6.0;
        private const float UNLIMITED = 1e30f;

        private static bool s_Running;
        private static int s_Mask, s_CentreX, s_CentreZ, s_Chunk, s_Slot;     // slot 0: the usual pad, 1..: Pads
        private static IEnumerator<ChunkGround> s_Job;
        private static ChunkGround s_Result;
        private static Stopwatch s_Timer;
        private static ChunkGround[][] s_Results;
        private static double[] s_Milliseconds;

        private static int PadOf(int slot) => slot == 0 ? SnowGround.PAD : Pads[slot - 1];

        // Ctrl+F4: the analysis steps that read neighbouring cells switched off, one more each press, then back to normal;
        // all ground snow is built again. With all three off (3) the pad is needed for nothing but the blur's apron, so with
        // Shift+F4 at 8 this is the cheapest analysis there could be.
        private static readonly string[] SkipText = { "normal", "no gap bridging", "no gap bridging, no snow-edge smoothing", "PAD removed: apron-only grid, no crop copy, no gap bridging, no snow-edge smoothing, no slope rule" };
        public static void CycleSkip()
        {
            if (!ModServices.SnowWorld.Active) { MelonLogger.Msg("[PADCHECK] not in a snowy region."); return; }
            SnowGround.Skip = (SnowGround.Skip + 1) % SkipText.Length;
            MelonLogger.Msg($"[PADCHECK] analysis level {SnowGround.Skip} ({SkipText[SnowGround.Skip]}), pad {(SnowGround.Skip >= 3 ? "none" : SnowGround.PadNow.ToString())}: ground snow is being built again.");
            ModServices.SnowWorld.RebuildAllGround();
        }

        // Shift+F4: the pad the game itself builds its chunks with, to see a seam with your own eyes. All ground snow
        // is built again (the snow round you drops out and comes back over a few seconds). Back to the default on restart.
        private static readonly int[] LivePads = { SnowGround.PAD, 24, 16, 12, 8 };
        public static void CyclePad()
        {
            if (!ModServices.SnowWorld.Active) { MelonLogger.Msg("[PADCHECK] not in a snowy region."); return; }
            int next = 0;
            for (int index = 0; index < LivePads.Length; index++) if (LivePads[index] == SnowGround.PadNow) next = (index + 1) % LivePads.Length;
            SnowGround.PadNow = LivePads[next];
            MelonLogger.Msg($"[PADCHECK] live pad {SnowGround.PadNow}{(SnowGround.PadNow == SnowGround.PAD ? " (the default)" : "")}: ground snow is being built again.");
            ModServices.SnowWorld.RebuildAllGround();
        }

        public static void Start()
        {
            if (s_Running) { s_Running = false; s_Job = null; s_Results = null; MelonLogger.Msg("[PADCHECK] cancelled."); return; }
            Transform player = GameManager.GetPlayerTransform();
            if (player == null || !ModServices.SnowWorld.Active) { MelonLogger.Msg("[PADCHECK] not in a snowy region."); return; }
            s_Mask = ModServices.SnowWorld.Mask;
            s_CentreX = SnowMath.FloorDiv(SnowState.Cell(player.position.x), SnowState.BLOCK);
            s_CentreZ = SnowMath.FloorDiv(SnowState.Cell(player.position.z), SnowState.BLOCK);
            s_Results = new ChunkGround[9][];
            for (int chunk = 0; chunk < 9; chunk++) s_Results[chunk] = new ChunkGround[Pads.Length + 1];
            s_Milliseconds = new double[Pads.Length + 1];
            s_Chunk = 0; s_Slot = 0; s_Job = null;
            s_Running = true;
            string level = SnowGround.Skip == 0 ? "" : (SnowGround.Skip >= 3 ? " (steps switched off, pad ignored: not the normal analysis!)" : " (steps switched off: not the normal analysis!)");
            MelonLogger.Msg($"[PADCHECK] started round chunk {s_CentreX},{s_CentreZ}, 9 chunks x {Pads.Length + 1} pads, analysis level {SnowGround.Skip}{level}.");
        }

        public static void Update()
        {
            if (!s_Running) return;
            var frame = Stopwatch.StartNew();
            while (s_Running && frame.Elapsed.TotalMilliseconds < FRAME_MS)
            {
                int chunkX = s_CentreX + s_Chunk % 3 - 1, chunkZ = s_CentreZ + s_Chunk / 3 - 1;
                if (s_Job == null)
                {
                    MelonLogger.Msg($"[PADCHECK] chunk {chunkX},{chunkZ} pad {PadOf(s_Slot)} ...");
                    s_Job = SnowGround.Analyse(chunkX, chunkZ, s_Mask, PadOf(s_Slot));
                    s_Result = null;
                    s_Timer = Stopwatch.StartNew();
                    continue;
                }
                s_Timer.Start();
                bool more = s_Job.MoveNext();
                s_Timer.Stop();
                if (more) { if (s_Job.Current != null) s_Result = s_Job.Current; continue; }
                s_Job = null;
                s_Milliseconds[s_Slot] += s_Timer.Elapsed.TotalMilliseconds;
                s_Results[s_Chunk][s_Slot] = s_Result;
                // No terrain under the chunk: nothing to compare, the other pads are skipped.
                if (s_Result == null && s_Slot == 0) { NextChunk(); continue; }
                if (++s_Slot > Pads.Length) NextChunk();
            }
        }

        private static void NextChunk()
        {
            s_Slot = 0;
            if (++s_Chunk < 9) return;
            s_Running = false;
            try { Report(); }
            catch (Exception exception) { MelonLogger.Warning("[PADCHECK] report failed: " + exception); }
            s_Results = null;
        }

        private static void Report()
        {
            int chunks = 0;
            for (int chunk = 0; chunk < 9; chunk++) if (s_Results[chunk][0] != null) chunks++;
            var text = new StringBuilder($"[PADCHECK] {chunks} chunks analysed. Columns: max difference in ground, cap, taper, field, drift, inward.");

            // What lay in range: counted in the usual pad's results, over the cells two neighbours share.
            var coverage = new int[5];
            for (int slot = 0; slot <= Pads.Length; slot++)
            {
                var worstVersus = new double[6]; var worstSeam = new double[6];
                int versusMismatch = 0, seamMismatch = 0, seamCells = 0;
                for (int chunk = 0; chunk < 9; chunk++)
                {
                    ChunkGround reference = s_Results[chunk][0], mine = s_Results[chunk][slot];
                    if (reference == null) continue;
                    if (slot > 0) versusMismatch += mine == null ? reference.Ground.Length : Compare(reference, mine, worstVersus);
                    // Neighbours to the right and below, within the 3 x 3.
                    for (int direction = 0; direction < 2; direction++)
                    {
                        if (direction == 0 && chunk % 3 == 2) continue;
                        if (direction == 1 && chunk / 3 == 2) continue;
                        int other = chunk + (direction == 0 ? 1 : 3);
                        ChunkGround first = mine, second = s_Results[other][slot];
                        if (first == null || second == null) continue;
                        var counts = new int[5];
                        Seam(first, second, 0, worstSeam, counts);
                        seamCells += counts[0]; seamMismatch += counts[4];
                        if (slot == 0) for (int index = 0; index < 4; index++) coverage[index] += counts[index];
                    }
                }
                if (slot == 0)
                    text.Append($"\n  seams of the usual pad {SnowGround.PAD}: {seamCells} cells shared by neighbours, {seamMismatch} valid in one only; max {Show(worstSeam)}"
                              + $"\n  pad {SnowGround.PAD} took {s_Milliseconds[0]:F0} ms for {chunks} chunks");
                else
                    text.Append($"\n  pad {PadOf(slot),2}: {s_Milliseconds[slot]:F0} ms | against {SnowGround.PAD}: {versusMismatch} valid in one only, max {Show(worstVersus)} | seams: {seamMismatch} valid in one only, max {Show(worstSeam)}");
            }

            // Were the cases in range? Of the cells the neighbours share (where the pad matters): how many had no ground, etc.
            text.Append($"\n  in the shared cells: {coverage[1]} without ground (huts, vehicles, cave mouths), {coverage[2]} with a cap (floors, eaves), {coverage[3]} on a porch, out of {coverage[0]}.");
            if (coverage[1] + coverage[2] + coverage[3] == 0)
                text.Append("\n  >> NOTHING of that kind lay across a seam here: zeros say nothing about gaps, huts or porches. Stand where one chunk edge crosses a hut, a car or a cave mouth.");
            else
                text.Append("\n  >> cases were across seams: a pad that is too small can show here.");

            // Controls: these must show a difference, or the comparisons are not looking at anything.
            ChunkGround centre = s_Results[4][0], right = s_Results[5][0];
            if (centre != null)
            {
                var tweaked = new ChunkGround
                {
                    PointsPerSide = centre.PointsPerSide, FirstColumn = centre.FirstColumn, FirstRow = centre.FirstRow,
                    Ground = (float[])centre.Ground.Clone(), Cap = centre.Cap, Taper = centre.Taper, Field = centre.Field,
                    Drift = centre.Drift, Inward = centre.Inward, Rise = centre.Rise, Colliders = centre.Colliders,
                };
                int cell = tweaked.Ground.Length / 2;
                while (cell < tweaked.Ground.Length - 1 && float.IsNaN(tweaked.Ground[cell])) cell++;
                tweaked.Ground[cell] += 0.001f;
                var worstTweak = new double[6];
                Compare(centre, tweaked, worstTweak);
                text.Append($"\n  control A, one cell raised 1 mm: comparison sees {worstTweak[0]:G3} m (must be 0.001){(Math.Abs(worstTweak[0] - 0.001) < 0.0005 ? "" : "  << BROKEN")}");
            }
            if (centre != null && right != null)
            {
                var worstShift = new double[6];
                var counts = new int[5];
                Seam(centre, right, 1, worstShift, counts);
                text.Append($"\n  control B, neighbour read one cell off: ground differs by up to {worstShift[0]:G3} m over {counts[0]} cells (must be above 0 on sloping ground){(worstShift[0] > 0 ? "" : "  << BROKEN or flat")}");
            }
            MelonLogger.Msg(text.ToString());
        }

        private static string Show(double[] worst) => $"{worst[0]:G3} {worst[1]:G3} {worst[2]:G3} {worst[3]:G3} {worst[4]:G3} {worst[5]:G3}";

        // Largest difference per array between two analyses of the same chunk (NaN against NaN is no difference);
        // returns the cells with ground in one result only.
        private static int Compare(ChunkGround first, ChunkGround second, double[] worst)
        {
            if (first.Ground.Length != second.Ground.Length) return first.Ground.Length;
            int mismatched = 0;
            float[][] a = { first.Ground, first.Cap, first.Taper, first.Field, first.Drift, first.Inward };
            float[][] b = { second.Ground, second.Cap, second.Taper, second.Field, second.Drift, second.Inward };
            for (int array = 0; array < a.Length; array++)
                for (int index = 0; index < a[array].Length; index++)
                    mismatched += Difference(a[array][index], b[array][index], array, worst);
            return mismatched;
        }

        // The cells two chunks' grids share, world cell for world cell (the second read 'shift' cells along x, a control).
        // counts: cells, without ground, with a cap, on a porch, ground in one only.
        private static void Seam(ChunkGround first, ChunkGround second, int shift, double[] worst, int[] counts)
        {
            int firstColumn = Math.Max(first.FirstColumn, second.FirstColumn - shift), lastColumn = Math.Min(first.FirstColumn + first.PointsPerSide, second.FirstColumn + second.PointsPerSide - shift);
            int firstRow = Math.Max(first.FirstRow, second.FirstRow), lastRow = Math.Min(first.FirstRow + first.PointsPerSide, second.FirstRow + second.PointsPerSide);
            float[][] a = { first.Ground, first.Cap, first.Taper, first.Field, first.Drift, first.Inward };
            float[][] b = { second.Ground, second.Cap, second.Taper, second.Field, second.Drift, second.Inward };
            for (int row = firstRow; row < lastRow; row++)
                for (int column = firstColumn; column < lastColumn; column++)
                {
                    int indexFirst = (row - first.FirstRow) * first.PointsPerSide + (column - first.FirstColumn);
                    int indexSecond = (row - second.FirstRow) * second.PointsPerSide + (column + shift - second.FirstColumn);
                    counts[0]++;
                    if (float.IsNaN(first.Ground[indexFirst])) counts[1]++;
                    if (first.Cap[indexFirst] < UNLIMITED) counts[2]++;
                    if (first.Inward[indexFirst] >= 0f) counts[3]++;
                    for (int array = 0; array < a.Length; array++) counts[4] += Difference(a[array][indexFirst], b[array][indexSecond], array, worst);
                }
        }

        // Records the difference in 'worst'; returns 1 when only one side has ground (ground array only).
        private static int Difference(float left, float right, int array, double[] worst)
        {
            bool leftNaN = float.IsNaN(left), rightNaN = float.IsNaN(right);
            if (leftNaN || rightNaN) return leftNaN != rightNaN && array == 0 ? 1 : 0;
            // The cap is float.MaxValue where nothing limits the snow: equal is equal.
            if (left == right) return 0;
            worst[array] = Math.Max(worst[array], Math.Abs((double)left - right));
            return 0;
        }
    }
}
