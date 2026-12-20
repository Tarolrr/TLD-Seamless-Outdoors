using Il2Cpp;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessOutdoors
{
    internal class SnowGround
    {
        // Cells (SnowState.CELL) sampled around a chunk for analysis; APRON of them are kept for the blur.
        // The pad covers EDGE_RAMP_CELLS and SHELTER_REACH, so neighbouring chunks agree on their shared cells.
        public const int PAD = 44, APRON = 8;
        // Debug (Shift+F4): the pad chunks are analysed with now; PAD is the default and what PadCheck compares against.
        internal static int PadNow = PAD;
        // Debug (Ctrl+F4): analysis steps that read neighbouring cells (and so need the pad) switched off, cumulatively:
        // 1 no gap bridging, 2 also no smoothing of the snow edge, 3 also no slope rule and no pad at all: the grid is the apron
        // grid and its arrays are used as they are (no crop copy). 0 is normal.
        internal static int Skip;
        internal const float SHELTER_GAP = 1.5f, SHELTER_REACH = 1f, MAX_CLIMB = 0.8f;
        // Under a big roof's eaves snow comes in this far: the Camp Office's reach about 1 m past its porch floor,
        // and with 1 m the snow just made the floor's edge in places and stopped short of it in others, as a curtain.
        private const float EAVE_REACH = 2f;
        private const float STEP_ON = 0.35f, OVER_RAILS = 1.25f;
        // Snow spilled onto a raised floor keeps the outside surface height,
        // so a floor standing 'rise' above the ground carries that much less snow.
        private const float PORCH_REACH = 2.5f;
        // Gaps up to 0.75 m are bridged; things under about 0.75 m² do not stop the snow.
        private const int GAP_CELLS = 6, SMALL_REGION = 48;
        private const float MIN_RAY_SIZE = 1.5f;
        // Snow slides off slopes steeper than about 50 degrees.
        private const float SLOPE_FULL = 0.8f, SLOPE_NONE = 0.62f;
        // The open terrain holds snow on much steeper ground (full up to 50 degrees) than rocks and the like.
        internal const float TERRAIN_SLOPE_FULL = 0.64f, TERRAIN_SLOPE_NONE = 0.45f;

        private const float OBSTACLE_LOOK_UP = 6f;
        private const int HITS_PER_SLICE = 64;
        private const float EDGE_CAP_SLOPE = 2.5f;
        // Runs a slice at a time: each null yielded is a point where the caller may stop for this frame.
        // The last value yielded is the result (or nothing when the chunk has no terrain under it).
        public static IEnumerator<ChunkGround> Analyse(int chunkX, int chunkZ, int mask, int pad = -1)
        {
            const float cell = SnowState.CELL;
            if (pad < 0) pad = PadNow;
            if (Skip >= 3) pad = APRON;
            int inner = SnowState.BLOCK + 1, pointsPerSide = inner + 2 * pad;
            int firstColumn = chunkX * SnowState.BLOCK - pad, firstRow = chunkZ * SnowState.BLOCK - pad;
            float originX = firstColumn * cell, originZ = firstRow * cell;
            int pointCount = pointsPerSide * pointsPerSide;

            var ground = new float[pointCount];
            var terrain = new float[pointCount];
            var cap = new float[pointCount];
            float lowest = float.MaxValue, highest = float.MinValue;

            for (int row = 0; row < pointsPerSide; row++)
            {
                int rowStart = row * pointsPerSide;
                ModServices.GroundTerrains.CellHeights(firstColumn, firstRow + row, pointsPerSide, ground, rowStart);
                for (int column = 0; column < pointsPerSide; column++)
                {
                    int pointIndex = rowStart + column;
                    cap[pointIndex] = float.MaxValue;
                    float height = ground[pointIndex];
                    terrain[pointIndex] = height;
                    if (!float.IsNaN(height)) { lowest = Math.Min(lowest, height); highest = Math.Max(highest, height); }
                }
                if ((row & 7) == 7) yield return null;
            }
            if (lowest == float.MaxValue) yield break;

            // Snow runs through built things; roofs, floors and walls are not ray-tested per cell.
            // Only huts whose interior is in the same scene are kept clear, below.
            float half = pointsPerSide * cell * 0.5f;
            var colliders = new List<Collider>();
            var hits = Physics.OverlapBox(NewVector(originX + half, (lowest + highest) * 0.5f + OBSTACLE_LOOK_UP, originZ + half), NewVector(half, (highest - lowest) * 0.5f + 8f, half),
                                          Quaternion.identity, mask, QueryTriggerInteraction.Ignore);
            int looked = 0;
            foreach (var collider in hits)
            {
                if (++looked % HITS_PER_SLICE == 0) yield return null;
                if (collider == null || collider.attachedRigidbody != null) continue;
                string type = collider.GetIl2CppType().Name;
                if (type != "TerrainCollider") colliders.Add(collider);
            }
            yield return null;

            // Where the wind leaves the snow deeper or thinner round trees and obstacles (SnowShape), as a factor on
            // its depth; Drift holds that factor less one.
            var drift = new float[pointCount];
            var shaper = ModServices.SnowShape.Build(firstColumn, firstRow, pointsPerSide, mask, drift);
            while (shaper.MoveNext()) yield return null;

            yield return null;
            // Hut walls often have no collider, so the hut's oriented box, drawn in by the eaves, gives the wall line.
            // No snow inside it; ordinary snow outside, eaves included.
            var hutInside = new bool[pointCount];
            var huts = ModServices.GroundBuildings.FindHuts(colliders, mask);
            yield return null;
            foreach (Hut hut in huts)
                for (int pointIndex = 0; pointIndex < pointCount; pointIndex++)
                {
                    float x = originX + (pointIndex % pointsPerSide) * cell, z = originZ + (pointIndex / pointsPerSide) * cell;
                    if (x < hut.MinX || x > hut.MaxX || z < hut.MinZ || z > hut.MaxZ) continue;
                    float localX, localZ;
                    hut.ToLocal(x, z, out localX, out localZ);
                    if (Math.Abs(localX) > hut.HalfWidth || Math.Abs(localZ) > hut.HalfDepth) continue;
                    if (float.IsNaN(hut.Floor)) hutInside[pointIndex] = true;
                    else if (!float.IsNaN(ground[pointIndex])) cap[pointIndex] = Math.Min(cap[pointIndex], Math.Max(0f, hut.Floor - ground[pointIndex] - 0.1f));
                }

            for (int pointIndex = 0; pointIndex < pointCount; pointIndex++)
                if (hutInside[pointIndex]) ground[pointIndex] = float.NaN;

            var inward = new float[pointCount];
            var step = new float[pointCount];
            for (int pointIndex = 0; pointIndex < pointCount; pointIndex++) inward[pointIndex] = -1f;
            yield return null;
            if (Skip < 1) CloseThinGaps(pointsPerSide, ground, cap, inward, step);

            // Round a building the snow lies at its full depth right up to where it stops (a wall, a threshold, a
            // floor): no ramp or fade down towards it. Only steep ground holds less.
            var taper = new float[pointsPerSide * pointsPerSide];
            for (int row = 0; row < pointsPerSide; row++)
                for (int column = 0; column < pointsPerSide; column++)
                {
                    int pointIndex = row * pointsPerSide + column;
                    if (float.IsNaN(ground[pointIndex])) continue;
                    float open = ModServices.GroundBuildings.Mouth(originX + column * cell, originZ + row * cell, ground[pointIndex]);
                    taper[pointIndex] = (Skip >= 3 ? 1f : SlopeFactor(ground, terrain, pointsPerSide, column, row, cell)) * open;
                    // Held down too, or the smoothing of deep snow would fill hollows right before the mouth.
                    if (open < 1f) cap[pointIndex] = Math.Min(cap[pointIndex], open * EDGE_CAP_SLOPE);
                }

            yield return null;
            var field = BuildField(pointsPerSide, originX, originZ, ground, huts);
            yield return null;

            // Crop to the chunk and its apron.
            int resultSide = inner + 2 * APRON, trim = pad - APRON;
            // With no pad the analysis grid is the result grid: its arrays are handed over, not copied.
            if (trim == 0)
            {
                yield return new ChunkGround
                {
                    PointsPerSide = resultSide, FirstColumn = chunkX * SnowState.BLOCK - APRON, FirstRow = chunkZ * SnowState.BLOCK - APRON,
                    Ground = ground, Cap = cap, Taper = taper, Field = field, Drift = drift, Inward = inward, Rise = step, Colliders = colliders,
                };
                yield break;
            }
            var result = new ChunkGround
            {
                PointsPerSide = resultSide, FirstColumn = chunkX * SnowState.BLOCK - APRON, FirstRow = chunkZ * SnowState.BLOCK - APRON,
                Ground = new float[resultSide * resultSide], Cap = new float[resultSide * resultSide], Taper = new float[resultSide * resultSide],
                Field = new float[resultSide * resultSide], Drift = new float[resultSide * resultSide], Inward = new float[resultSide * resultSide], Rise = new float[resultSide * resultSide],
                Colliders = colliders,
            };
            for (int row = 0; row < resultSide; row++)
                for (int column = 0; column < resultSide; column++)
                {
                    int sourceIndex = (row + trim) * pointsPerSide + (column + trim), targetIndex = row * resultSide + column;
                    result.Ground[targetIndex] = ground[sourceIndex]; result.Cap[targetIndex] = cap[sourceIndex]; result.Taper[targetIndex] = taper[sourceIndex];
                    result.Field[targetIndex] = field[sourceIndex]; result.Drift[targetIndex] = drift[sourceIndex]; result.Inward[targetIndex] = inward[sourceIndex]; result.Rise[targetIndex] = step[sourceIndex];
                }
            yield return result;
        }

        private const float WALL_FIELD_CELLS = 2.5f;
        // Places the snow edge between grid points: snow +1, none -1, smoothed twice; near huts, distance to the wall.
        // The sign always stays with its own cell.
        private static float[] BuildField(int pointsPerSide, float originX, float originZ, float[] ground, List<Hut> huts)
        {
            const float cell = SnowState.CELL, LEAST = 0.02f;
            int pointCount = pointsPerSide * pointsPerSide;
            var field = new float[pointCount];
            var scratch = new float[pointCount];
            for (int pointIndex = 0; pointIndex < pointCount; pointIndex++) field[pointIndex] = float.IsNaN(ground[pointIndex]) ? -1f : 1f;
            for (int pass = 0; pass < (Skip >= 2 ? 0 : 2); pass++)
                for (int axis = 0; axis < 2; axis++)
                {
                    int step = axis == 0 ? 1 : pointsPerSide;
                    for (int pointIndex = 0; pointIndex < pointCount; pointIndex++)
                    {
                        int position = axis == 0 ? pointIndex % pointsPerSide : pointIndex / pointsPerSide;
                        float before = position > 0 ? field[pointIndex - step] : field[pointIndex], after = position < pointsPerSide - 1 ? field[pointIndex + step] : field[pointIndex];
                        scratch[pointIndex] = 0.25f * before + 0.5f * field[pointIndex] + 0.25f * after;
                    }
                    var swap = field; field = scratch; scratch = swap;
                }
            foreach (Hut hut in huts)
                for (int pointIndex = 0; pointIndex < pointCount; pointIndex++)
                {
                    if (!float.IsNaN(hut.Floor)) break;
                    float x = originX + (pointIndex % pointsPerSide) * cell, z = originZ + (pointIndex / pointsPerSide) * cell;
                    if (x < hut.MinX || x > hut.MaxX || z < hut.MinZ || z > hut.MaxZ) continue;
                    float localX, localZ;
                    hut.ToLocal(x, z, out localX, out localZ);
                    // Outside the box: how far out from the nearest wall; inside: how far in (negative).
                    float outsideX = Math.Abs(localX) - hut.HalfWidth, outsideZ = Math.Abs(localZ) - hut.HalfDepth;
                    float distance = outsideX > 0f || outsideZ > 0f ? (float)Math.Sqrt(Math.Max(outsideX, 0f) * Math.Max(outsideX, 0f) + Math.Max(outsideZ, 0f) * Math.Max(outsideZ, 0f)) : Math.Max(outsideX, outsideZ);
                    if (Math.Abs(distance) < WALL_FIELD_CELLS * cell) field[pointIndex] = distance / cell;
                }
            for (int pointIndex = 0; pointIndex < pointCount; pointIndex++)
                field[pointIndex] = float.IsNaN(ground[pointIndex]) ? Math.Min(field[pointIndex], -LEAST) : Math.Max(field[pointIndex], LEAST);
            return field;
        }

        // Rocks, cliffs, logs and trees (the game's TRN_ art, which brings its own snow): the snow lies
        // through them, so a low rock is buried and a tall one stands out of it, never sits in a pit.
        internal readonly Dictionary<IntPtr, bool> m_Natural = new Dictionary<IntPtr, bool>();

        private static bool Has(float[] heights, int pointIndex) => pointIndex >= 0 && pointIndex < heights.Length && !float.IsNaN(heights[pointIndex]);

        // A step onto something built is not a slope: snow lies on both sides and the surface blur joins them.
        private const float STEP = 0.25f;

        private static float SlopeFactor(float[] heights, float[] terrain, int pointsPerSide, int column, int row, float cell)
        {
            int pointIndex = row * pointsPerSide + column;
            float height = heights[pointIndex];
            Func<int, bool> joins = other => Has(heights, other) && (Math.Abs(heights[other] - height) <= STEP || (heights[other] == terrain[other] && height == terrain[pointIndex]));
            float leftHeight = column > 0 && joins(pointIndex - 1) ? heights[pointIndex - 1] : height, rightHeight = column < pointsPerSide - 1 && joins(pointIndex + 1) ? heights[pointIndex + 1] : height;
            float lowerHeight = row > 0 && joins(pointIndex - pointsPerSide) ? heights[pointIndex - pointsPerSide] : height, upperHeight = row < pointsPerSide - 1 && joins(pointIndex + pointsPerSide) ? heights[pointIndex + pointsPerSide] : height;
            float offsetX = leftHeight - rightHeight, offsetZ = lowerHeight - upperHeight, normalHeight = 2f * cell;
            float normalY = normalHeight / (float)Math.Sqrt(offsetX * offsetX + normalHeight * normalHeight + offsetZ * offsetZ);
            bool onTerrain = height == terrain[pointIndex];
            float none = onTerrain ? TERRAIN_SLOPE_NONE : SLOPE_NONE, full = onTerrain ? TERRAIN_SLOPE_FULL : SLOPE_FULL;
            return SnowMath.Smooth((normalY - none) / (full - none));
        }

        internal const float HutEaves = GroundBuildings.HUT_EAVES;

        // Posts and railings leave gaps a cell or two wide; bridged, the snow runs on around them as one drift
        // instead of two separate edges pinned to the ground. Wider gaps (a house) stay open.
        private static void CloseThinGaps(int pointsPerSide, float[] ground, float[] cap, float[] inward, float[] step)
        {
            var original = (float[])ground.Clone();
            for (int pointIndex = 0; pointIndex < ground.Length; pointIndex++)
            {
                if (!float.IsNaN(ground[pointIndex])) continue;
                int column = pointIndex % pointsPerSide, row = pointIndex / pointsPerSide;
                float groundSum = 0f, lowestCap = float.MaxValue, inwardSum = 0f; int ways = 0, porch = -1, between = 0;
                for (int axis = 0; axis < 2; axis++)
                {
                    int stride = axis == 0 ? 1 : pointsPerSide, position = axis == 0 ? column : row;
                    int beforeIndex = -1, afterIndex = -1, beforeDistance = 0, afterDistance = 0;
                    for (int reach = 1; reach <= GAP_CELLS && position - reach >= 0; reach++) if (!float.IsNaN(original[pointIndex - reach * stride])) { beforeIndex = pointIndex - reach * stride; beforeDistance = reach; break; }
                    for (int reach = 1; reach <= GAP_CELLS && position + reach < pointsPerSide; reach++) if (!float.IsNaN(original[pointIndex + reach * stride])) { afterIndex = pointIndex + reach * stride; afterDistance = reach; break; }
                    if (beforeIndex < 0 || afterIndex < 0 || beforeDistance + afterDistance > GAP_CELLS + 1 || Math.Abs(original[beforeIndex] - original[afterIndex]) > MAX_CLIMB) continue;
                    float share = (float)beforeDistance / (beforeDistance + afterDistance);
                    groundSum += original[beforeIndex] + (original[afterIndex] - original[beforeIndex]) * share;
                    lowestCap = Math.Min(lowestCap, Math.Min(cap[beforeIndex], cap[afterIndex]));
                    if (inward[beforeIndex] >= 0f) porch = beforeIndex;
                    if (inward[afterIndex] >= 0f) porch = afterIndex;
                    if (inward[beforeIndex] >= 0f && inward[afterIndex] >= 0f) { inwardSum += (inward[beforeIndex] + inward[afterIndex]) * 0.5f; between++; }
                    ways++;
                }
                if (ways == 0) continue;
                ground[pointIndex] = groundSum / ways;
                cap[pointIndex] = lowestCap;
                // A gap beside porch snow counts as the porch's edge; a gap within it takes the depth of both sides,
                // so the outside depth never stands on the planks.
                if (porch >= 0) { ground[pointIndex] = original[porch]; inward[pointIndex] = between > 0 ? inwardSum / between : 0f; step[pointIndex] = step[porch]; }
            }
        }

        internal static Vector3 NewVector(float x, float y, float z) { var vector = default(Vector3); vector.x = x; vector.y = y; vector.z = z; return vector; }
    }
}
