using Il2Cpp;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessOutdoors
{
    // Depth factor from wind (Tabler 2003): thin wells under conifers, drift rings round rocks, cars and fences,
    // low things buried. Each obstacle is computed in world cells so neighbouring chunks agree.
    internal class SnowShape
    {
        private const float REACH_MAX = 8f, LOWEST_HEIGHT = 0.8f, MAX_HEIGHT = 6f, MAX_WIDTH = 12f, MIN_RISE = 0.15f;
        private const float RING_SHARE = 0.65f, MAX_FACTOR = 3f;
        // An obstacle's footprint is read every FOOT m (two ground cells); its distance field is kept at twice that.
        private const float FOOT_CELL = 0.25f, KEPT_CELL = 0.5f;
        private const int RAYS_PER_SLICE = 48, NEW_PER_SLICE = 8;

        private readonly string[] m_Trees = { "Tree", "Pine", "Spruce", "Fir", "Cedar", "Birch", "Aspen" };

        // By owner (or by a tree's own collider); null: it does nothing to the snow.
        private readonly Dictionary<IntPtr, Obstacle> m_Things = new Dictionary<IntPtr, Obstacle>();
        // The thing each collider belongs to (zero: none).
        private readonly Dictionary<IntPtr, IntPtr> m_ThingOfCollider = new Dictionary<IntPtr, IntPtr>();

        public int Known => m_Things.Count;
        public double BuildMsTotal;

        public void Forget() { m_Things.Clear(); m_ThingOfCollider.Clear(); BuildMsTotal = 0; }

        private const float OBSTACLE_LOOK_HEIGHT = 60f;
        // The detailed chunk's grid of cells.
        public IEnumerator<object> Build(int firstColumn, int firstRow, int pointsPerSide, int mask, float[] drift)
        {
            const float cell = SnowState.CELL;
            float half = pointsPerSide * cell * 0.5f;
            float middleHeight = ModServices.GroundTerrains.CellHeight(firstColumn + pointsPerSide / 2, firstRow + pointsPerSide / 2);
            if (float.IsNaN(middleHeight)) middleHeight = 0f;
            var found = new List<Obstacle>();
            var collect = Collect(SnowGround.NewVector(firstColumn * cell + half, middleHeight, firstRow * cell + half),
                                  SnowGround.NewVector(half + REACH_MAX, OBSTACLE_LOOK_HEIGHT, half + REACH_MAX), mask, found);
            while (collect.MoveNext()) yield return null;
            Apply(found, firstColumn * cell, firstRow * cell, cell, pointsPerSide, drift);
        }

        private const float DRIFT_REACH_HEIGHTS = 10f;
        private const float DRIFT_AMPLITUDE = 0.6f;
        private const float DRIFT_FULL_LENGTH_HEIGHTS = 3f;
        private const float FADE_HEIGHTS = 6f;
        private const float FADE_REACH_SHARE = 0.6f;
        // The things acting in a box, those not yet known worked out (a slice at a time).
        public IEnumerator<object> Collect(Vector3 centre, Vector3 half, int mask, List<Obstacle> into)
        {
            var hits = Physics.OverlapBox(centre, half, Quaternion.identity, mask, QueryTriggerInteraction.Ignore);
            yield return null;
            var taken = new HashSet<IntPtr>();
            int fresh = 0, rays = 0;
            foreach (var collider in hits)
            {
                if (collider == null) continue;
                IntPtr key;
                if (!m_ThingOfCollider.TryGetValue(collider.Pointer, out key))
                {
                    SnowProfiler.Count(4, 1);
                    if (++fresh % NEW_PER_SLICE == 0) { yield return null; if (collider == null) continue; }
                    string type = collider.GetIl2CppType().Name;
                    key = IntPtr.Zero;
                    if (!collider.isTrigger && collider.attachedRigidbody == null && type != "TerrainCollider")
                    {
                        string names = Names(collider.transform);
                        if (type == "CapsuleCollider")
                        {
                            if (IsTree(names)) { key = collider.Pointer; if (!m_Things.ContainsKey(key)) m_Things[key] = Tree(collider, names); }
                        }
                        else if ((type == "MeshCollider" || type == "BoxCollider") && !Skipped(names))
                        {
                            Transform owner = Owner(collider.transform);
                            key = owner.Pointer;
                            if (!m_Things.ContainsKey(key))
                            {
                                var group = Group(owner, mask);
                                Bounds bounds;
                                float height;
                                if (!Measure(group, out bounds, out height)) m_Things[key] = null;
                                else
                                {
                                    var watch = System.Diagnostics.Stopwatch.StartNew();
                                    Obstacle made = new Obstacle();
                                    int minColumn = (int)Math.Floor(bounds.min.x / FOOT_CELL), maxColumn = (int)Math.Ceiling(bounds.max.x / FOOT_CELL);
                                    int minRow = (int)Math.Floor(bounds.min.z / FOOT_CELL), maxRow = (int)Math.Ceiling(bounds.max.z / FOOT_CELL);
                                    float reach = Math.Min(DRIFT_REACH_HEIGHTS * height, REACH_MAX);
                                    int margin = (int)Math.Ceiling(reach / FOOT_CELL) + 1;
                                    // The window starts on a KEPT line, so its kept samples are world-anchored.
                                    int windowColumn = (minColumn - margin) & ~1, windowRow = (minRow - margin) & ~1, windowWidth = maxColumn + margin - windowColumn + 2, windowDepth = maxRow + margin - windowRow + 2;
                                    var source = new bool[windowWidth * windowDepth];
                                    bool any = false;
                                    int per = (int)Math.Round(FOOT_CELL / SnowState.CELL);
                                    for (int z = minRow; z <= maxRow; z++)
                                        for (int x = minColumn; x <= maxColumn; x++)
                                        {
                                            float ground = ModServices.GroundTerrains.CellHeight(x * per, z * per);
                                            if (float.IsNaN(ground)) continue;
                                            var from = SnowGround.NewVector(x * FOOT_CELL, bounds.max.y + 0.2f, z * FOOT_CELL);
                                            foreach (var part in group)
                                            {
                                                if (++rays % RAYS_PER_SLICE == 0) { watch.Stop(); yield return null; watch.Start(); }
                                                RaycastHit hit;
                                                if (part != null && part.Raycast(new Ray(from, Vector3.down), out hit, bounds.size.y + 0.4f) && hit.point.y - ground > MIN_RISE)
                                                { source[(z - windowRow) * windowWidth + (x - windowColumn)] = true; any = true; break; }
                                            }
                                        }
                                    if (any)
                                    {
                                        var fine = Distance(source, windowWidth, windowDepth, margin + 1);
                                        made.Columns = windowWidth / 2; made.Rows = windowDepth / 2;
                                        made.Distance = new float[made.Columns * made.Rows];
                                        for (int row = 0; row < made.Rows; row++)
                                            for (int column = 0; column < made.Columns; column++)
                                            {
                                                int fineIndex = row * 2 * windowWidth + column * 2;
                                                made.Distance[row * made.Columns + column] = Math.Min(Math.Min(fine[fineIndex], fine[fineIndex + 1]), Math.Min(fine[fineIndex + windowWidth], fine[fineIndex + windowWidth + 1])) * FOOT_CELL;
                                            }
                                        made.MinX = windowColumn * FOOT_CELL; made.MinZ = windowRow * FOOT_CELL;
                                        made.MaxX = made.MinX + (made.Columns - 1) * KEPT_CELL; made.MaxZ = made.MinZ + (made.Rows - 1) * KEPT_CELL;
                                        // A short body never builds a full drift; a long one (a fence, a car's side) does.
                                        float length = Math.Max(bounds.size.x, bounds.size.z);
                                        made.Reach = reach;
                                        made.Amp = Math.Min(1f, DRIFT_AMPLITUDE * height) * RING_SHARE * Math.Min(1f, length / (DRIFT_FULL_LENGTH_HEIGHTS * height));
                                        made.Peak = 2f * height;
                                        // Faded out by where the ring is cut off: for a tall thing the fade (from 6h) lay past
                                        // REACH_MAX, and the ring ended there in a sharp step, an outline of the thing metres out.
                                        made.Fade = Math.Min(FADE_HEIGHTS * height, FADE_REACH_SHARE * reach);
                                    }
                                    m_Things[key] = any ? made : null;
                                    BuildMsTotal += watch.Elapsed.TotalMilliseconds;
                                }
                            }
                        }
                    }
                    m_ThingOfCollider[collider.Pointer] = key;
                }
                if (key == IntPtr.Zero || !taken.Add(key)) continue;
                Obstacle thing;
                if (m_Things.TryGetValue(key, out thing) && thing != null) into.Add(thing);
            }
        }

        // The factor (less one) on the snow's depth over a square grid of points from (x0, z0), step apart.
        public static void Apply(List<Obstacle> things, float minX, float minZ, float step, int pointsPerSide, float[] drift)
        {
            int pointCount = pointsPerSide * pointsPerSide;
            var scour = new float[pointCount];
            var ringMax = new float[pointCount];
            var ringSum = new float[pointCount];
            for (int pointIndex = 0; pointIndex < pointCount; pointIndex++) scour[pointIndex] = 1f;
            foreach (Obstacle thing in things)
            {
                int firstColumn = Math.Max(0, (int)Math.Ceiling((thing.MinX - minX) / step)), lastColumn = Math.Min(pointsPerSide - 1, (int)Math.Floor((thing.MaxX - minX) / step));
                int firstRow = Math.Max(0, (int)Math.Ceiling((thing.MinZ - minZ) / step)), lastRow = Math.Min(pointsPerSide - 1, (int)Math.Floor((thing.MaxZ - minZ) / step));
                for (int row = firstRow; row <= lastRow; row++)
                    for (int column = firstColumn; column <= lastColumn; column++)
                    {
                        int pointIndex = row * pointsPerSide + column;
                        float x = minX + column * step, z = minZ + row * step;
                        if (thing.Tree)
                        {
                            float offsetX = x - thing.CentreX, offsetZ = z - thing.CentreZ, distance = (float)Math.Sqrt(offsetX * offsetX + offsetZ * offsetZ);
                            if (distance <= thing.Radius) scour[pointIndex] = Math.Min(scour[pointIndex], thing.Least + (1f - thing.Least) * SnowMath.Smooth((distance - 0.2f) / (thing.Radius - 0.2f)));
                            continue;
                        }
                        float away = Sample(thing, x, z);
                        if (away > thing.Reach) continue;
                        float peakShare = away / thing.Peak;
                        float add = thing.Amp * peakShare * (float)Math.Exp(1f - peakShare) * (1f - SnowMath.Smooth((away - thing.Fade) / Math.Max(thing.Reach - thing.Fade, 0.01f)));
                        ringMax[pointIndex] = Math.Max(ringMax[pointIndex], add);
                        ringSum[pointIndex] += add;
                    }
            }
            // Drifts share one supply of snow: the biggest, plus a quarter of the rest.
            for (int pointIndex = 0; pointIndex < pointCount; pointIndex++)
                drift[pointIndex] = Math.Min(MAX_FACTOR, scour[pointIndex] + ringMax[pointIndex] + 0.25f * (ringSum[pointIndex] - ringMax[pointIndex])) - 1f;
        }

        private static float Sample(Obstacle thing, float x, float z)
        {
            float fractionX = (x - thing.MinX) / KEPT_CELL, fractionZ = (z - thing.MinZ) / KEPT_CELL;
            int column = Math.Max(0, Math.Min(thing.Columns - 2, (int)fractionX)), row = Math.Max(0, Math.Min(thing.Rows - 2, (int)fractionZ));
            fractionX = Math.Max(0f, Math.Min(1f, fractionX - column)); fractionZ = Math.Max(0f, Math.Min(1f, fractionZ - row));
            int sampleIndex = row * thing.Columns + column;
            float lowerValue = thing.Distance[sampleIndex] + (thing.Distance[sampleIndex + 1] - thing.Distance[sampleIndex]) * fractionX;
            float upperValue = thing.Distance[sampleIndex + thing.Columns] + (thing.Distance[sampleIndex + thing.Columns + 1] - thing.Distance[sampleIndex + thing.Columns]) * fractionX;
            return lowerValue + (upperValue - lowerValue) * fractionZ;
        }

        private const float DEAD_WELL_RADIUS = 0.7f;
        private const float DEAD_WELL_LEAST = 0.6f;
        private const float CROWN_RADIUS_PER_HEIGHT = 0.16f;
        private const float SMALL_TREE_RADIUS = 2.2f;
        private const float CONIFER_WELL_LEAST = 0.4f;
        // A tree well: thin snow under the crown, deepening to open ground at its edge.
        private static Obstacle Tree(Collider collider, string names)
        {
            Bounds bounds = collider.bounds;
            float height = bounds.size.y, radius, least;
            if (names.IndexOf("Dead", StringComparison.OrdinalIgnoreCase) >= 0) { radius = DEAD_WELL_RADIUS; least = DEAD_WELL_LEAST; }
            else if (names.IndexOf("Birch", StringComparison.OrdinalIgnoreCase) >= 0 || names.IndexOf("Aspen", StringComparison.OrdinalIgnoreCase) >= 0) { radius = 1.2f; least = 0.85f; }
            else { radius = height > 3f ? Math.Max(1.2f, Math.Min(3.5f, CROWN_RADIUS_PER_HEIGHT * height)) : SMALL_TREE_RADIUS; least = CONIFER_WELL_LEAST; }
            float centreX = bounds.center.x, centreZ = bounds.center.z;
            return new Obstacle { Tree = true, CentreX = centreX, CentreZ = centreZ, Radius = radius, Least = least,
                                  MinX = centreX - radius, MaxX = centreX + radius, MinZ = centreZ - radius, MaxZ = centreZ + radius };
        }

        private bool Skipped(string names) =>
            IsTree(names) || names.IndexOf("Snow", StringComparison.OrdinalIgnoreCase) >= 0 || names.IndexOf("STR", StringComparison.Ordinal) >= 0;

        // All of the thing's solid colliders (asked of the thing itself, so every asker sees the same ones).
        private List<Collider> Group(Transform owner, int mask)
        {
            var group = new List<Collider>();
            var parts = owner.name.EndsWith("_Prefab") ? owner.GetComponentsInChildren<Collider>() : owner.GetComponents<Collider>();
            foreach (var collider in parts)
            {
                if (collider == null || !collider.enabled || collider.isTrigger || collider.attachedRigidbody != null || !collider.gameObject.activeInHierarchy) continue;
                if ((mask & (1 << collider.gameObject.layer)) == 0) continue;
                string type = collider.GetIl2CppType().Name;
                if ((type == "MeshCollider" || type == "BoxCollider") && !Skipped(Names(collider.transform))) group.Add(collider);
            }
            return group;
        }

        // Too wide, too flat or too tall to lay a drift. (A low one is only buried: no bank of its own.)
        private static bool Measure(List<Collider> group, out Bounds bounds, out float height)
        {
            bounds = default(Bounds); height = 0f;
            if (group.Count == 0) return false;
            bounds = group[0].bounds;
            foreach (var collider in group) bounds.Encapsulate(collider.bounds);
            if (Math.Max(bounds.size.x, bounds.size.z) > MAX_WIDTH) return false;
            float ground;
            if (!ModServices.GroundTerrains.TerrainHeight(bounds.center.x, bounds.center.z, out ground)) return false;
            height = bounds.max.y - ground;
            return height >= LOWEST_HEIGHT && height <= MAX_HEIGHT;
        }

        // Distance (in cells) to the nearest source cell, round corners, capped.
        private static float[] Distance(bool[] source, int width, int height, float cap)
        {
            const float DIAGONAL = 1.41421f;
            var distances = new float[width * height];
            for (int cellIndex = 0; cellIndex < distances.Length; cellIndex++) distances[cellIndex] = source[cellIndex] ? 0f : cap;
            for (int row = 0; row < height; row++)
                for (int column = 0; column < width; column++)
                {
                    int cellIndex = row * width + column;
                    if (distances[cellIndex] == 0f) continue;
                    float nearest = distances[cellIndex];
                    if (column > 0) nearest = Math.Min(nearest, distances[cellIndex - 1] + 1f);
                    if (row > 0) { nearest = Math.Min(nearest, distances[cellIndex - width] + 1f); if (column > 0) nearest = Math.Min(nearest, distances[cellIndex - width - 1] + DIAGONAL); if (column < width - 1) nearest = Math.Min(nearest, distances[cellIndex - width + 1] + DIAGONAL); }
                    distances[cellIndex] = nearest;
                }
            for (int row = height - 1; row >= 0; row--)
                for (int column = width - 1; column >= 0; column--)
                {
                    int cellIndex = row * width + column;
                    if (distances[cellIndex] == 0f) continue;
                    float nearest = distances[cellIndex];
                    if (column < width - 1) nearest = Math.Min(nearest, distances[cellIndex + 1] + 1f);
                    if (row < height - 1) { nearest = Math.Min(nearest, distances[cellIndex + width] + 1f); if (column < width - 1) nearest = Math.Min(nearest, distances[cellIndex + width + 1] + DIAGONAL); if (column > 0) nearest = Math.Min(nearest, distances[cellIndex + width - 1] + DIAGONAL); }
                    distances[cellIndex] = nearest;
                }
            return distances;
        }

        // A collider's name and its parents' (three up), for telling trees and structures apart.
        private static string Names(Transform transform)
        {
            string path = transform.name;
            Transform parent = transform.parent;
            for (int level = 0; level < 3 && parent != null; level++, parent = parent.parent) path += "/" + parent.name;
            return path;
        }

        private bool IsTree(string names)
        {
            if (names.IndexOf("Log", StringComparison.OrdinalIgnoreCase) >= 0 || names.IndexOf("Stump", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            foreach (string treeName in m_Trees) if (names.IndexOf(treeName, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        // The object a collider belongs to: up to its *_Prefab parent.
        private static Transform Owner(Transform transform)
        {
            Transform root = transform;
            for (int level = 0; level < 3 && root.parent != null && !root.name.EndsWith("_Prefab"); level++) root = root.parent;
            return root.name.EndsWith("_Prefab") ? root : transform;
        }
    }
}
