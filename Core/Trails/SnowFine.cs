using Il2Cpp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace SeamlessOutdoors
{
    // Footstep detail at 3 cm: trails are stamped into SnowFineState and drawn as 2 m patches laid on the
    // coarse snow surface (whose quads under them are hidden). Only blocks someone walked through exist.
    internal class SnowFine
    {
        internal const int SIDE_CELLS = SnowFineState.BLOCK;
        internal const float CELL = SnowFineState.CELL, BLOCK_METRES = SIDE_CELLS * CELL;
        private const double BUDGET_MS = 2.0;
        private const float NEAR_REDRAW = 3f;
        // The patches about the feet get this much a frame (the nearest is always redrawn), the rest BUDGET_MS.
        private const double NEAR_BUDGET_MS = 3.0;
        // How far a chunk's changed points reach into the surface read from it: one coarse cell, and one fine.
        private const float SURFACE_REACH = SnowState.CELL + CELL;
        private readonly SnowUpload m_Upload = new SnowUpload();
        private readonly List<TrailPatch> m_Near = new List<TrailPatch>();
        private readonly List<int> m_Triangles = new List<int>(SIDE_CELLS * SIDE_CELLS * 6 + 4 * SIDE_CELLS * 12);

        private readonly Dictionary<long, TrailPatch> m_Patches = new Dictionary<long, TrailPatch>();
        private readonly HashSet<long> m_Recut = new HashSet<long>();
        private float m_ScanAt;

        public int Count => m_Patches.Count;
        internal void ProfileQueues(out int add, out int redraw)
        {
            add = m_ToAdd.Count;
            redraw = 0;
            foreach (var patch in m_Patches.Values) if (patch.Dirty) redraw++;
        }
        public double RebuildMsTotal; public int RebuildCount;

        private static int BlockOf(float worldCoordinate) => (int)Math.Floor(worldCoordinate / BLOCK_METRES);

        // A drawn trail patch covers this point: the coarse mesh leaves it out.
        public bool Drawn(float x, float z)
        {
            TrailPatch patch;
            return m_Patches.TryGetValue(SnowMath.Key(BlockOf(x), BlockOf(z)), out patch) && patch.Object != null;
        }

        // Trodden here (drawn or not).
        public static bool HasTrail(float x, float z) => ModServices.SnowFineState.Has(BlockOf(x), BlockOf(z));

        // A coarse chunk was redrawn where x0..x1, z0..z1 (metres) changed: the patches lying there follow.
        public void SurfaceChanged(int chunkX, int chunkZ, float minX, float minZ, float maxX, float maxZ)
        {
            int patchesPerChunk = (int)Math.Round(SnowState.BLOCK * SnowState.CELL / BLOCK_METRES);
            // The patches whose ring reaches there read it too: looked at again when next redrawn.
            minX -= SURFACE_REACH; minZ -= SURFACE_REACH; maxX += SURFACE_REACH; maxZ += SURFACE_REACH;
            int firstBlockX = Math.Max(chunkX * patchesPerChunk - 1, (int)Math.Floor(minX / BLOCK_METRES)), lastBlockX = Math.Min((chunkX + 1) * patchesPerChunk, (int)Math.Floor(maxX / BLOCK_METRES));
            int firstBlockZ = Math.Max(chunkZ * patchesPerChunk - 1, (int)Math.Floor(minZ / BLOCK_METRES)), lastBlockZ = Math.Min((chunkZ + 1) * patchesPerChunk, (int)Math.Floor(maxZ / BLOCK_METRES));
            for (int blockZ = firstBlockZ; blockZ <= lastBlockZ; blockZ++)
                for (int blockX = firstBlockX; blockX <= lastBlockX; blockX++)
                {
                    TrailPatch patch;
                    if (!m_Patches.TryGetValue(SnowMath.Key(blockX, blockZ), out patch)) continue;
                    int firstColumn = Math.Max(-1, (int)Math.Floor(minX / CELL) - blockX * SIDE_CELLS), lastColumn = Math.Min(SIDE_CELLS + 1, (int)Math.Ceiling(maxX / CELL) - blockX * SIDE_CELLS);
                    int firstRow = Math.Max(-1, (int)Math.Floor(minZ / CELL) - blockZ * SIDE_CELLS), lastRow = Math.Min(SIDE_CELLS + 1, (int)Math.Ceiling(maxZ / CELL) - blockZ * SIDE_CELLS);
                    if (firstColumn > lastColumn || firstRow > lastRow) continue;
                    patch.StaleI0 = Math.Min(patch.StaleI0, firstColumn); patch.StaleI1 = Math.Max(patch.StaleI1, lastColumn);
                    patch.StaleJ0 = Math.Min(patch.StaleJ0, firstRow); patch.StaleJ1 = Math.Max(patch.StaleJ1, lastRow);
                    if (blockX >= chunkX * patchesPerChunk && blockX < (chunkX + 1) * patchesPerChunk && blockZ >= chunkZ * patchesPerChunk && blockZ < (chunkZ + 1) * patchesPerChunk) Due(patch);
                }
        }

        // The drawn trail surface at a point (as its triangles run), and the ground under it.
        public bool Surface(float x, float z, out float surface, out float ground)
        {
            surface = ground = 0f;
            int blockX = BlockOf(x), blockZ = BlockOf(z);
            TrailPatch patch;
            if (!m_Patches.TryGetValue(SnowMath.Key(blockX, blockZ), out patch) || patch.SurfaceHeights == null) return false;
            float fractionX = x / CELL - blockX * SIDE_CELLS, fractionZ = z / CELL - blockZ * SIDE_CELLS;
            int column = Math.Max(0, Math.Min(SIDE_CELLS - 1, (int)fractionX)), row = Math.Max(0, Math.Min(SIDE_CELLS - 1, (int)fractionZ)), pointsPerSide = SIDE_CELLS + 1, pointIndex = row * pointsPerSide + column;
            fractionX -= column; fractionZ -= row;
            float height00 = patch.Heights[pointIndex], height10 = patch.Heights[pointIndex + 1], height01 = patch.Heights[pointIndex + pointsPerSide], height11 = patch.Heights[pointIndex + pointsPerSide + 1];
            if (float.IsNaN(height00) || float.IsNaN(height10) || float.IsNaN(height01) || float.IsNaN(height11)) return false;
            if (((blockX * SIDE_CELLS + column + blockZ * SIDE_CELLS + row) & 1) == 0)
                surface = fractionX + fractionZ <= 1f ? height00 + (height10 - height00) * fractionX + (height01 - height00) * fractionZ : height11 + (height01 - height11) * (1f - fractionX) + (height10 - height11) * (1f - fractionZ);
            else
                surface = fractionZ >= fractionX ? height00 + (height11 - height01) * fractionX + (height01 - height00) * fractionZ : height00 + (height10 - height00) * fractionX + (height11 - height10) * fractionZ;
            ground = patch.Ground[(row + 1) * (pointsPerSide + 2) + column + 1];
            return true;
        }

        private static void Due(TrailPatch patch)
        {
            if (patch.Dirty) return;
            patch.Dirty = true;
            patch.Since = Time.realtimeSinceStartup;
        }

        internal void Touch(int fineColumn, int fineRow)
        {
            int blockX = SnowMath.FloorDiv(fineColumn, SIDE_CELLS), blockZ = SnowMath.FloorDiv(fineRow, SIDE_CELLS);
            int localColumn = fineColumn - blockX * SIDE_CELLS, localRow = fineRow - blockZ * SIDE_CELLS, edge = SMOOTH_PAD + 1;
            // A patch reads its neighbours' cells this far in for its smoothing and shared edge.
            for (int offsetZ = -1; offsetZ <= 1; offsetZ++)
                for (int offsetX = -1; offsetX <= 1; offsetX++)
                {
                    if (offsetX == -1 && localColumn > edge) continue;
                    if (offsetX == 1 && localColumn < SIDE_CELLS - 1 - edge) continue;
                    if (offsetZ == -1 && localRow > edge) continue;
                    if (offsetZ == 1 && localRow < SIDE_CELLS - 1 - edge) continue;
                    TrailPatch patch;
                    if (m_Patches.TryGetValue(SnowMath.Key(blockX + offsetX, blockZ + offsetZ), out patch)) Due(patch);
                }
        }

        public bool Pending
        {
            get
            {
                if (m_ToAdd.Count > 0) return true;
                foreach (TrailPatch patch in m_Patches.Values) if (patch.Dirty) return true;
                return false;
            }
        }

        public void Update(Vector3 player, bool mayBuild)
        {
            float real = Time.realtimeSinceStartup;
            if (real >= m_ScanAt) { m_ScanAt = real + 0.5f; Scan(player); }
            AddWaiting();

            // Patches near the feet are always redrawn this frame.
            // Farther ones share the budget, longest waiting first.
            m_Watch.Restart();
            m_Waiting.Clear(); m_Near.Clear();
            foreach (TrailPatch patch in m_Patches.Values)
            {
                if (!patch.Dirty) continue;
                float offsetX = (patch.BlockX + 0.5f) * BLOCK_METRES - player.x, offsetZ = (patch.BlockZ + 0.5f) * BLOCK_METRES - player.z;
                patch.Away = offsetX * offsetX + offsetZ * offsetZ;
                if (patch.Away <= NEAR_REDRAW * NEAR_REDRAW) m_Near.Add(patch);
                else m_Waiting.Add(patch);
            }
            // Nearest first; what is left of them waits a frame (in front of the far ones next time round).
            m_Near.Sort(m_Nearest);
            for (int index = 0; index < m_Near.Count && (index == 0 || ModServices.SnowWorld.Priming || m_Watch.Elapsed.TotalMilliseconds < NEAR_BUDGET_MS); index++)
                Redraw(m_Near[index], true);
            var watch = m_Watch;
            watch.Restart();
            m_Waiting.Sort(m_Oldest);
            for (int index = 0; index < m_Waiting.Count && (index == 0 || ModServices.SnowWorld.Priming || watch.Elapsed.TotalMilliseconds < BUDGET_MS); index++)
                Redraw(m_Waiting[index], false);

            foreach (long key in m_Recut)
            {
                SnowChunk chunk = ModServices.SnowWorld.ChunkAt((int)(key >> 32), (int)(uint)key);
                if (chunk != null)
                {
                    long operationStart = SnowProfiler.Start();
                    chunk.Retriangulate();
                    SnowProfiler.Operation(9, operationStart);
                }
            }
            m_Recut.Clear();
        }

        private readonly List<TrailPatch> m_Waiting = new List<TrailPatch>();
        private readonly Comparison<TrailPatch> m_Oldest = (first, second) => first.Since.CompareTo(second.Since);
        private readonly Comparison<TrailPatch> m_Nearest = (first, second) => first.Away.CompareTo(second.Away);
        private readonly Stopwatch m_Watch = new Stopwatch(), m_One = new Stopwatch();

        private void Redraw(TrailPatch patch, bool near)
        {
            m_One.Restart();
            long operationStart = SnowProfiler.Start();
            Rebuild(patch);
            SnowProfiler.Operation(near ? 7 : 8, operationStart);
            RebuildMsTotal += m_One.Elapsed.TotalMilliseconds; RebuildCount++;
        }

        private const float PATCH_DROP_MARGIN = 8f;
        private void Scan(Vector3 player)
        {
            m_ToAdd.Clear();
            float radius = SeamlessOutdoorsMod.TrailRadius.Value;
            int patchesPerChunk = (int)Math.Round(SnowState.BLOCK * SnowState.CELL / BLOCK_METRES);
            var gone = new List<long>();
            foreach (var pair in m_Patches)
            {
                TrailPatch patch = pair.Value;
                float offsetX = (patch.BlockX + 0.5f) * BLOCK_METRES - player.x, offsetZ = (patch.BlockZ + 0.5f) * BLOCK_METRES - player.z;
                if (patch.Object == null || offsetX * offsetX + offsetZ * offsetZ > (radius + PATCH_DROP_MARGIN) * (radius + PATCH_DROP_MARGIN)
                    || ModServices.SnowWorld.ChunkAt(SnowMath.FloorDiv(patch.BlockX, patchesPerChunk), SnowMath.FloorDiv(patch.BlockZ, patchesPerChunk)) == null)
                    gone.Add(pair.Key);
            }
            foreach (long key in gone) Remove(key, patchesPerChunk);

            foreach (long key in ModServices.SnowFineState.Keys)
            {
                if (m_Patches.ContainsKey(key)) continue;
                int blockX = (int)(key >> 32), blockZ = (int)(uint)key;
                float offsetX = (blockX + 0.5f) * BLOCK_METRES - player.x, offsetZ = (blockZ + 0.5f) * BLOCK_METRES - player.z;
                if (offsetX * offsetX + offsetZ * offsetZ > radius * radius) continue;
                float distance = offsetX * offsetX + offsetZ * offsetZ;
                m_ToAdd.Add((distance, blockX, blockZ));
            }
            m_ToAdd.Sort((first, second) => second.Item1.CompareTo(first.Item1));         // nearest last: taken from the end
        }

        // Patches are drawn as they are added, a few at a time, to avoid a stall.
        private const double ADD_MS = 5.0;
        private readonly List<(float, int, int)> m_ToAdd = new List<(float, int, int)>();

        private void AddWaiting()
        {
            if (m_ToAdd.Count == 0) return;
            var watch = Stopwatch.StartNew();
            int patchesPerChunk = (int)Math.Round(SnowState.BLOCK * SnowState.CELL / BLOCK_METRES);
            while (m_ToAdd.Count > 0 && (ModServices.SnowWorld.Priming || watch.Elapsed.TotalMilliseconds < ADD_MS))
            {
                var next = m_ToAdd[m_ToAdd.Count - 1];
                m_ToAdd.RemoveAt(m_ToAdd.Count - 1);
                long operationStart = SnowProfiler.Start();
                Add(next.Item2, next.Item3, patchesPerChunk);
                SnowProfiler.Operation(6, operationStart);
            }
        }

        internal void Add(int blockX, int blockZ, int patchesPerChunk)
        {
            int chunkX = SnowMath.FloorDiv(blockX, patchesPerChunk), chunkZ = SnowMath.FloorDiv(blockZ, patchesPerChunk);
            if (m_Patches.ContainsKey(SnowMath.Key(blockX, blockZ)) || ModServices.SnowWorld.ChunkAt(chunkX, chunkZ) == null) return;
            TrailPatch patch = new TrailPatch { BlockX = blockX, BlockZ = blockZ, Heights = new float[(SIDE_CELLS + 1) * (SIDE_CELLS + 1)], Vertices = new Vector3[VertexCount], Normals = new Vector3[VertexCount] };
            TerrainSnow look = ModServices.SnowMaterial.ForRegion(SnowGround.NewVector((blockX + 0.5f) * BLOCK_METRES, 0f, (blockZ + 0.5f) * BLOCK_METRES));
            patch.Object = new GameObject($"SeamlessOutdoors_Trail_{blockX}_{blockZ}");
            patch.Mesh = new Mesh { name = patch.Object.name };
            patch.Mesh.MarkDynamic();
            patch.Look = look;
            patch.TextureCoords = new Vector2[VertexCount];
            Rebuild(patch);
            patch.Object.AddComponent<MeshFilter>().sharedMesh = patch.Mesh;
            var renderer = patch.Object.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = look.Material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = true;
            m_Patches[SnowMath.Key(blockX, blockZ)] = patch;
            m_Recut.Add(SnowMath.Key(chunkX, chunkZ));
        }

        private void Remove(long key, int patchesPerChunk)
        {
            TrailPatch patch = m_Patches[key];
            if (patch.Object != null) UnityEngine.Object.Destroy(patch.Object);
            if (patch.Mesh != null) UnityEngine.Object.Destroy(patch.Mesh);
            m_Patches.Remove(key);
            m_Recut.Add(SnowMath.Key(SnowMath.FloorDiv(patch.BlockX, patchesPerChunk), SnowMath.FloorDiv(patch.BlockZ, patchesPerChunk)));
        }

        // What the steps took out, read with a margin and smoothed (drawing only; the record keeps the stamps):
        // the same values on both sides of a block edge, so neighbouring patches still meet.
        internal const int SMOOTH_PAD = 9, SMOOTH_PASSES = 3;
        private float[] m_Removed, m_RemovedScratch;

        private void ReadRemoved(TrailPatch patch)
        {
            int side = SIDE_CELLS + 1 + 2 * SMOOTH_PAD;
            if (m_Removed == null) { m_Removed = new float[side * side]; m_RemovedScratch = new float[side * side]; }
            int firstColumn = patch.BlockX * SIDE_CELLS - SMOOTH_PAD, firstRow = patch.BlockZ * SIDE_CELLS - SMOOTH_PAD;
            Smoothed(firstColumn, firstRow, side, side, ref m_Removed, ref m_RemovedScratch);
            if (!ModServices.SnowDeck.Overlaps(firstColumn * CELL, firstRow * CELL, (firstColumn + side) * CELL, (firstRow + side) * CELL)) return;
            for (int row = 0; row < side; row++)
                for (int column = 0; column < side; column++)
                {
                    int pointIndex = row * side + column;
                    if (m_Removed[pointIndex] <= 0f) continue;
                    float x = (firstColumn + column) * CELL, z = (firstRow + row) * CELL, surface, ground;
                    if (SurfaceAnywhere(x, z, out surface, out ground) && ModServices.SnowDeck.HighOver(x, z, surface)) m_Removed[pointIndex] = 0f;
                }
        }

        // The steps over a box of fine cells, smoothed as they are drawn.
        internal static void Smoothed(int firstColumn, int firstRow, int width, int height, ref float[] values, ref float[] spare)
        {
            ModServices.SnowFineState.Read(firstColumn, firstRow, width, height, values);
            for (int pass = 0; pass < SMOOTH_PASSES; pass++)
                for (int axis = 0; axis < 2; axis++)
                {
                    int step = axis == 0 ? 1 : width;
                    for (int row = 0; row < height; row++)
                        for (int column = 0; column < width; column++)
                        {
                            int pointIndex = row * width + column, position = axis == 0 ? column : row, last = axis == 0 ? width - 1 : height - 1;
                            float before = position > 0 ? values[pointIndex - step] : values[pointIndex], after = position < last ? values[pointIndex + step] : values[pointIndex];
                            spare[pointIndex] = 0.25f * before + 0.5f * values[pointIndex] + 0.25f * after;
                        }
                    float[] swap = values; values = spare; spare = swap;
                }
        }

        // The coarse surface at any point, from whichever chunk holds it.
        internal static bool SurfaceAnywhere(float x, float z, out float surface, out float ground)
        {
            surface = ground = 0f;
            SnowChunk chunk = ModServices.SnowWorld.ChunkAt(SnowMath.FloorDiv(SnowState.Cell(x), SnowState.BLOCK), SnowMath.FloorDiv(SnowState.Cell(z), SnowState.BLOCK));
            return chunk != null && chunk.SurfaceAt(x, z, out surface, out ground);
        }

        private const float SKIRT = 0.06f;
        private float[] m_Heights;

        // Vertex order: the grid, a skirt under each edge (bottom, top, left, right) to close gaps,
        // then one point under every grid point for the face closing the snow's edge.
        private int VertexCount => (SIDE_CELLS + 1) * (SIDE_CELLS + 1) + 4 * (SIDE_CELLS + 1) + (SIDE_CELLS + 1) * (SIDE_CELLS + 1);
        private int FaceStart => (SIDE_CELLS + 1) * (SIDE_CELLS + 1) + 4 * (SIDE_CELLS + 1);
        private const float FACE_UNDER = 0.15f;
        private const int INWARD_STEPS = 8;     // two coarse cells
        private const float FLOOR_SKIN = 0.025f;
        private const float THIN = 0.03f, UNDER = 0.04f;     // trodden thinner than this it goes under the ground
        // Shallow snow keeps this skin when trodden; the ground opens as the snow around grows past these heights.
        private const float SHALLOW_SKIN = 0.012f, OPENS_FROM = 0.10f, OPENS_OVER = 0.10f;
        private const float EDGE_BAND = 2f;     // in coarse cells from the edge: all of it up to 1, none past this

        // A point just outside the snow's edge, next to one inside, is drawn onto the edge, so the patch ends on the
        // same smooth line as the coarse mesh instead of in 3 cm stairs. Fills the point's place.
        private static void Place(TrailPatch patch, SnowChunk chunk, int column, int row, ref float x, ref float z, out float field)
        {
            field = chunk != null ? chunk.FieldAt(x, z) : 1f;
            int pointIndex = row * (SIDE_CELLS + 1) + column;
            patch.OnEdge[pointIndex] = false; patch.InwardX[pointIndex] = 0; patch.InwardZ[pointIndex] = 0; patch.ByEdge[pointIndex] = 0f;
            if (chunk == null) { patch.PlaceX[pointIndex] = x; patch.PlaceZ[pointIndex] = z; return; }
            const float HALF_CELL = CELL * 0.5f;
            float slopeX = (chunk.FieldAt(x + HALF_CELL, z) - chunk.FieldAt(x - HALF_CELL, z)) / CELL, slopeZ = (chunk.FieldAt(x, z + HALF_CELL) - chunk.FieldAt(x, z - HALF_CELL)) / CELL;
            float slopeSquared = slopeX * slopeX + slopeZ * slopeZ;
            // Chosen by distance alone, not by quad, so points on a quad's side do not stand up as teeth.
            if (slopeSquared > 1f) patch.ByEdge[pointIndex] = SnowMath.Smooth(Math.Max(0f, Math.Min(1f, EDGE_BAND - field)));
            if (field <= 0f && slopeSquared > 1e-6f)
            {
                bool near = false;
                for (int offsetZ = -1; offsetZ <= 1 && !near; offsetZ++)
                    for (int offsetX = -1; offsetX <= 1 && !near; offsetX++)
                        near = chunk.FieldAt(x + offsetX * CELL, z + offsetZ * CELL) > 0f;
                if (near)
                {
                    float move = (0.002f - field) / slopeSquared;
                    x += Math.Max(-CELL * 1.5f, Math.Min(CELL * 1.5f, slopeX * move));
                    z += Math.Max(-CELL * 1.5f, Math.Min(CELL * 1.5f, slopeZ * move));
                    patch.OnEdge[pointIndex] = true;
                    field = 0.002f;
                }
            }
            patch.PlaceX[pointIndex] = x; patch.PlaceZ[pointIndex] = z;
            if (slopeSquared > 1e-6f)
            {
                float inverseLength = INWARD_STEPS / (float)Math.Sqrt(slopeSquared);
                patch.InwardX[pointIndex] = (sbyte)Math.Round(slopeX * inverseLength); patch.InwardZ[pointIndex] = (sbyte)Math.Round(slopeZ * inverseLength);
            }
        }

        private static int BorderIndex(int side, int position)
        {
            int pointsPerSide = SIDE_CELLS + 1;
            switch (side)
            {
                case 0: return position;
                case 1: return (pointsPerSide - 1) * pointsPerSide + position;
                case 2: return position * pointsPerSide;
                default: return position * pointsPerSide + pointsPerSide - 1;
            }
        }

        private const float CARVED_BLEND_DEPTH = 0.03f;
        private const float EDGE_FACE_DROP = 0.02f;
        private void Rebuild(TrailPatch patch)
        {
            int pointsPerSide = SIDE_CELLS + 1, ringedSide = pointsPerSide + 2, smoothSide = SIDE_CELLS + 1 + 2 * SMOOTH_PAD, patchesPerChunk = (int)Math.Round(SnowState.BLOCK * SnowState.CELL / BLOCK_METRES);
            SnowChunk chunk = ModServices.SnowWorld.ChunkAt(SnowMath.FloorDiv(patch.BlockX, patchesPerChunk), SnowMath.FloorDiv(patch.BlockZ, patchesPerChunk));
            long lap = SnowProfiler.Start();
            ReadRemoved(patch);
            SnowProfiler.Lap(31, ref lap);
            if (m_Heights == null) m_Heights = new float[ringedSide * ringedSide];
            // Fresh: the surface read again from the chunks (all of it, or the part a chunk changed); retri: which
            // quads there are worked out again (only when a point came or went off the snow).
            bool fresh = patch.Stale || patch.SurfaceHeights == null, partial = !fresh && patch.StaleI0 <= patch.StaleI1, retri = fresh;
            if (patch.SurfaceHeights == null)
            {
                patch.SurfaceHeights = new float[ringedSide * ringedSide]; patch.Ground = new float[ringedSide * ringedSide]; patch.Coarse = new Vector3[pointsPerSide * pointsPerSide]; patch.CoarseState = new byte[pointsPerSide * pointsPerSide];
                patch.PlaceX = new float[pointsPerSide * pointsPerSide]; patch.PlaceZ = new float[pointsPerSide * pointsPerSide]; patch.OnEdge = new bool[pointsPerSide * pointsPerSide]; patch.InwardX = new sbyte[pointsPerSide * pointsPerSide]; patch.InwardZ = new sbyte[pointsPerSide * pointsPerSide]; patch.ByEdge = new float[pointsPerSide * pointsPerSide];
            }
            if (fresh || partial)
            {
                int firstColumn = fresh ? -1 : Math.Max(-1, patch.StaleI0), lastColumn = fresh ? pointsPerSide : Math.Min(pointsPerSide, patch.StaleI1);
                int firstRow = fresh ? -1 : Math.Max(-1, patch.StaleJ0), lastRow = fresh ? pointsPerSide : Math.Min(pointsPerSide, patch.StaleJ1);
                for (int row = firstRow; row <= lastRow; row++)
                    for (int column = firstColumn; column <= lastColumn; column++)
                    {
                        float x = (patch.BlockX * SIDE_CELLS + column) * CELL, z = (patch.BlockZ * SIDE_CELLS + row) * CELL, surface, ground;
                        int ringedIndex = (row + 1) * ringedSide + (column + 1);
                        bool inside = column >= 0 && row >= 0 && column < pointsPerSide && row < pointsPerSide;
                        if (inside) { patch.PlaceX[row * pointsPerSide + column] = x; patch.PlaceZ[row * pointsPerSide + column] = z; }
                        bool isCovered;
                        if (inside && chunk != null)
                        {
                            float field;
                            Place(patch, chunk, column, row, ref x, ref z, out field);
                            surface = ground = 0f;
                            isCovered = field > 0f && (chunk.EdgeSurfaceAt(x, z, out surface, out ground) || chunk.SurfaceAt(x, z, out surface, out ground));
                        }
                        else isCovered = SurfaceAnywhere(x, z, out surface, out ground);
                        if (!fresh && isCovered == float.IsNaN(patch.SurfaceHeights[ringedIndex])) retri = true;
                        patch.SurfaceHeights[ringedIndex] = isCovered ? surface : float.NaN;
                        patch.Ground[ringedIndex] = ground;
                        if (inside) patch.CoarseState[row * pointsPerSide + column] = 0;
                    }
                patch.Stale = false;
                patch.StaleI0 = patch.StaleJ0 = int.MaxValue; patch.StaleI1 = patch.StaleJ1 = int.MinValue;
            }

            SnowProfiler.Lap(32, ref lap);
            // Heights over the patch and a one-cell ring around it, so edge normals see their neighbours.
            float low = float.MaxValue;
            for (int row = -1; row <= pointsPerSide; row++)
                for (int column = -1; column <= pointsPerSide; column++)
                {
                    int ringedIndex = (row + 1) * ringedSide + (column + 1);
                    float surface = patch.SurfaceHeights[ringedIndex], ground = patch.Ground[ringedIndex];
                    bool inside = column >= 0 && row >= 0 && column < pointsPerSide && row < pointsPerSide;
                    if (float.IsNaN(surface)) { m_Heights[ringedIndex] = float.NaN; if (inside) patch.Heights[row * pointsPerSide + column] = float.NaN; continue; }
                    float removed = m_Removed[(row + SMOOTH_PAD) * smoothSide + (column + SMOOTH_PAD)];
                    // Snow at the edge sinks with the most trodden snow further in, leaving no thin ridge along walls.
                    float own = removed;
                    bool borrowed = inside && patch.ByEdge[row * pointsPerSide + column] > 0f;
                    if (borrowed)
                    {
                        float most = removed;
                        for (int step = 1; step <= INWARD_STEPS; step++)
                        {
                            int sourceColumn = Math.Max(0, Math.Min(smoothSide - 1, column + SMOOTH_PAD + patch.InwardX[row * pointsPerSide + column] * step / INWARD_STEPS));
                            int sourceRow = Math.Max(0, Math.Min(smoothSide - 1, row + SMOOTH_PAD + patch.InwardZ[row * pointsPerSide + column] * step / INWARD_STEPS));
                            most = Math.Max(most, m_Removed[sourceRow * smoothSide + sourceColumn]);
                        }
                        removed += (most - removed) * patch.ByEdge[row * pointsPerSide + column];
                    }
                    float height = surface - removed;
                    // Borrowed, it stops at the trodden floor's skin, never digging a moat along the wall.
                    if (borrowed && removed > own) height = Math.Max(height, Math.Min(surface - own, ground + FLOOR_SKIN));
                    // A floor dug to the ground goes just under the terrain, so the two do not flicker through.
                    // In shallow snow it stays just over it: the terrain's own colour would show as patches.
                    if (removed > 0f && height < ground + THIN)
                    {
                        float opened = SnowMath.Smooth((surface - ground - OPENS_FROM) / OPENS_OVER);
                        float floor = SHALLOW_SKIN - (SHALLOW_SKIN + UNDER) * opened;
                        height = Math.Min(surface, ground + floor + Math.Max(0f, height - ground) * (THIN - floor) / THIN);
                    }
                    m_Heights[ringedIndex] = height;
                    if (inside) { patch.Heights[row * pointsPerSide + column] = height; low = Math.Min(low, height); }
                }

            SnowProfiler.Lap(33, ref lap);
            var triangles = m_Triangles;
            triangles.Clear();
            for (int row = 0; row < pointsPerSide; row++)
                for (int column = 0; column < pointsPerSide; column++)
                {
                    int pointIndex = row * pointsPerSide + column, ringedIndex = (row + 1) * ringedSide + (column + 1);
                    float height = patch.Heights[pointIndex];
                    var vertex = default(Vector3);
                    vertex.x = patch.PlaceX[pointIndex]; vertex.z = patch.PlaceZ[pointIndex]; vertex.y = float.IsNaN(height) ? low : height;
                    patch.Vertices[pointIndex] = vertex;
                    if (float.IsNaN(height))
                    {
                        var upward = default(Vector3); upward.y = 1f; patch.Normals[pointIndex] = upward;
                        var flat = default(Vector2);
                        flat.x = (vertex.x - patch.Look.OriginX) / patch.Look.TileX; flat.y = (vertex.z - patch.Look.OriginZ) / patch.Look.TileZ;
                        patch.TextureCoords[pointIndex] = flat;
                        continue;
                    }

                    float leftHeight = !float.IsNaN(m_Heights[ringedIndex - 1]) ? m_Heights[ringedIndex - 1] : height, rightHeight = !float.IsNaN(m_Heights[ringedIndex + 1]) ? m_Heights[ringedIndex + 1] : height;
                    float lowerHeight = !float.IsNaN(m_Heights[ringedIndex - ringedSide]) ? m_Heights[ringedIndex - ringedSide] : height, upperHeight = !float.IsNaN(m_Heights[ringedIndex + ringedSide]) ? m_Heights[ringedIndex + ringedSide] : height;
                    float normalX = leftHeight - rightHeight, normalY = 2f * CELL, normalZ = lowerHeight - upperHeight;
                    float bendX, bendZ;
                    if (chunk != null && chunk.BendAt(vertex.x, vertex.z, out bendX, out bendZ)) { normalX -= bendX * normalY; normalZ -= bendZ * normalY; }
                    // Where nothing was disturbed, shade exactly as the coarse mesh does, so the edge leaves no line.
                    float carvedShare = SnowMath.Smooth(Math.Abs(patch.SurfaceHeights[ringedIndex] - height) / CARVED_BLEND_DEPTH);
                    if (carvedShare < 1f && patch.CoarseState[pointIndex] == 0)
                    {
                        Vector3 found;
                        found = default(Vector3);
                        bool has = chunk != null && chunk.NormalAt(vertex.x, vertex.z, out found);
                        if (has) patch.Coarse[pointIndex] = found;
                        patch.CoarseState[pointIndex] = (byte)(has ? 1 : 2);
                    }
                    if (carvedShare < 1f && patch.CoarseState[pointIndex] == 1)
                    {
                        Vector3 coarse = patch.Coarse[pointIndex];
                        float detailInverse = 1f / (float)Math.Sqrt(normalX * normalX + normalY * normalY + normalZ * normalZ);
                        normalX = coarse.x + (normalX * detailInverse - coarse.x) * carvedShare; normalY = coarse.y + (normalY * detailInverse - coarse.y) * carvedShare; normalZ = coarse.z + (normalZ * detailInverse - coarse.z) * carvedShare;
                    }
                    float inverseLength = 1f / (float)Math.Sqrt(normalX * normalX + normalY * normalY + normalZ * normalZ);
                    var normal = default(Vector3); normal.x = normalX * inverseLength; normal.y = normalY * inverseLength; normal.z = normalZ * inverseLength;
                    patch.Normals[pointIndex] = normal;
                    // Mapped from above like the coarse mesh, so the texture does not bend round holes.
                    var textureCoord = default(Vector2);
                    textureCoord.x = (vertex.x - patch.Look.OriginX) / patch.Look.TileX;
                    textureCoord.y = (vertex.z - patch.Look.OriginZ) / patch.Look.TileZ;
                    patch.TextureCoords[pointIndex] = textureCoord;
                    // Which quads there are changes only with the surface under them.
                    if (!retri || column == pointsPerSide - 1 || row == pointsPerSide - 1) continue;
                    if (float.IsNaN(patch.Heights[pointIndex + 1]) || float.IsNaN(patch.Heights[pointIndex + pointsPerSide]) || float.IsNaN(patch.Heights[pointIndex + pointsPerSide + 1])) continue;
                    if (((patch.BlockX * SIDE_CELLS + column + patch.BlockZ * SIDE_CELLS + row) & 1) == 0) { triangles.Add(pointIndex); triangles.Add(pointIndex + pointsPerSide); triangles.Add(pointIndex + 1); triangles.Add(pointIndex + 1); triangles.Add(pointIndex + pointsPerSide); triangles.Add(pointIndex + pointsPerSide + 1); }
                    else { triangles.Add(pointIndex); triangles.Add(pointIndex + pointsPerSide); triangles.Add(pointIndex + pointsPerSide + 1); triangles.Add(pointIndex); triangles.Add(pointIndex + pointsPerSide + 1); triangles.Add(pointIndex + 1); }
                }

            SnowProfiler.Lap(34, ref lap);
            // The skirt: each edge vertex again, a few centimetres lower, joined to it both ways round.
            int skirtStart = pointsPerSide * pointsPerSide;
            for (int side = 0; side < 4; side++)
                for (int position = 0; position < pointsPerSide; position++)
                {
                    int borderIndex = BorderIndex(side, position), skirtIndex = skirtStart + side * pointsPerSide + position;
                    var vertex = patch.Vertices[borderIndex]; vertex.y -= SKIRT;
                    patch.Vertices[skirtIndex] = vertex;
                    patch.Normals[skirtIndex] = patch.Normals[borderIndex];
                    patch.TextureCoords[skirtIndex] = patch.TextureCoords[borderIndex];
                    if (!retri || position == pointsPerSide - 1) continue;
                    int nextBorder = BorderIndex(side, position + 1), nextSkirt = skirtIndex + 1;
                    if (float.IsNaN(patch.Heights[borderIndex]) || float.IsNaN(patch.Heights[nextBorder])) continue;
                    triangles.Add(borderIndex); triangles.Add(skirtIndex); triangles.Add(nextBorder); triangles.Add(nextBorder); triangles.Add(skirtIndex); triangles.Add(nextSkirt);
                    triangles.Add(borderIndex); triangles.Add(nextBorder); triangles.Add(skirtIndex); triangles.Add(nextBorder); triangles.Add(nextSkirt); triangles.Add(skirtIndex);
                }

            SnowProfiler.Lap(35, ref lap);
            // Along the snow's edge a face hangs from it into the ground, both ways round.
            int face = FaceStart;
            for (int pointIndex = 0; pointIndex < pointsPerSide * pointsPerSide; pointIndex++)
            {
                var vertex = patch.Vertices[pointIndex];
                if (patch.OnEdge[pointIndex] && !float.IsNaN(patch.Heights[pointIndex]))
                    vertex.y = Math.Min(vertex.y - EDGE_FACE_DROP, patch.Ground[(pointIndex / pointsPerSide + 1) * ringedSide + (pointIndex % pointsPerSide + 1)] - FACE_UNDER);
                patch.Vertices[face + pointIndex] = vertex;
                patch.Normals[face + pointIndex] = patch.Normals[pointIndex];
                patch.TextureCoords[face + pointIndex] = patch.TextureCoords[pointIndex];
            }
            if (retri)
            {
                int count = triangles.Count;
                for (int position = 0; position < count; position += 3)
                    for (int step = 0; step < 3; step++)
                    {
                        int firstVertex = triangles[position + step], borderIndex = triangles[position + (step + 1) % 3];
                        if (firstVertex >= pointsPerSide * pointsPerSide || borderIndex >= pointsPerSide * pointsPerSide || !patch.OnEdge[firstVertex] || !patch.OnEdge[borderIndex]) continue;
                        triangles.Add(firstVertex); triangles.Add(face + firstVertex); triangles.Add(borderIndex); triangles.Add(borderIndex); triangles.Add(face + firstVertex); triangles.Add(face + borderIndex);
                        triangles.Add(firstVertex); triangles.Add(borderIndex); triangles.Add(face + firstVertex); triangles.Add(borderIndex); triangles.Add(face + borderIndex); triangles.Add(face + firstVertex);
                    }
            }

            SnowProfiler.Lap(36, ref lap);
            m_Upload.Vertices(patch.Mesh, patch.Vertices);
            m_Upload.Normals(patch.Mesh, patch.Normals);
            if (retri) m_Upload.TextureCoords(patch.Mesh, patch.TextureCoords);
            if (retri) m_Upload.Triangles(patch.Mesh, triangles);
            patch.Mesh.RecalculateBounds();
            SnowProfiler.Lap(37, ref lap);
            patch.Dirty = false;
        }

        // A stamp asks the depth at every 3 cm cell, and each asking walks the chunk's and the decks' triangles.
        // The surface is only as fine as the coarse cells, so it is asked there and read between.
        internal const int NODE = 4;                 // fine cells to a coarse one

        // Where the walker's feet are: by a deck's height, its snow is walked (SnowDeck), else the ground's.
        internal float m_FeetY;
        internal bool m_OnDeck, m_Plowing;

        public void DropAll()
        {
            int patchesPerChunk = (int)Math.Round(SnowState.BLOCK * SnowState.CELL / BLOCK_METRES);
            foreach (long key in new List<long>(m_Patches.Keys)) Remove(key, patchesPerChunk);
            m_Recut.Clear();
            m_ToAdd.Clear();
        }
    }
}
