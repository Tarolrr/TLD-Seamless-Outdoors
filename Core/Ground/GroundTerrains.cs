using Il2Cpp;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessOutdoors
{
    // The region's terrains: heights, slopes and when they change.
    internal class GroundTerrains
    {
        private const float HOLE_DEPTH = 3f;
        private readonly List<TerrainPiece> m_Terrains = new List<TerrainPiece>();

        // Terrain heights per world cell, by 64 x 64 block (NaN: no terrain): a chunk's padding is its neighbours'
        // ground too, which each analysis sampled again. Kept for the region; a few MB at most.
        private readonly HeightCache m_Heights = new HeightCache(600);

        // Height blocks by key, up to a capacity. When it is full the oldest block is dropped to make room for a new one.
        // Only this class touches the two collections, so they stay in step.
        private sealed class HeightCache
        {
            private readonly Dictionary<long, float[]> m_Blocks = new Dictionary<long, float[]>();
            private readonly Queue<long> m_Order = new Queue<long>();
            private readonly int m_Capacity;

            public HeightCache(int capacity) { m_Capacity = capacity; }

            public bool TryGet(long key, out float[] heights) => m_Blocks.TryGetValue(key, out heights);

            public void Add(long key, float[] heights)
            {
                if (m_Blocks.ContainsKey(key)) { m_Blocks[key] = heights; return; }
                while (m_Blocks.Count >= m_Capacity) m_Blocks.Remove(m_Order.Dequeue());
                m_Blocks[key] = heights;
                m_Order.Enqueue(key);
            }

            public void Clear() { m_Blocks.Clear(); m_Order.Clear(); }
        }

        internal float CellHeight(int column, int row)
        {
            int blockX = SnowMath.FloorDiv(column, SnowState.BLOCK), blockZ = SnowMath.FloorDiv(row, SnowState.BLOCK);
            return BlockHeights(blockX, blockZ)[(row - blockZ * SnowState.BLOCK) * SnowState.BLOCK + (column - blockX * SnowState.BLOCK)];
        }

        // The heights of 'count' cells of a row, from 'column', copied into 'into' from 'offset'. Each block the row
        // crosses is looked up once.
        internal void CellHeights(int column, int row, int count, float[] into, int offset)
        {
            int blockZ = SnowMath.FloorDiv(row, SnowState.BLOCK), rowStart = (row - blockZ * SnowState.BLOCK) * SnowState.BLOCK;
            for (int done = 0; done < count;)
            {
                int blockX = SnowMath.FloorDiv(column + done, SnowState.BLOCK), start = column + done - blockX * SnowState.BLOCK;
                int take = Math.Min(count - done, SnowState.BLOCK - start);
                Array.Copy(BlockHeights(blockX, blockZ), rowStart + start, into, offset + done, take);
                done += take;
            }
        }

        // A block's heights: all of its cells are worked out together the first time the block is asked for. Whether
        // the terrains are alive is checked once for the block (each check is a call into the game), and the ice's
        // bounds are read once.
        private float[] BlockHeights(int blockX, int blockZ)
        {
            long key = SnowMath.Key(blockX, blockZ);
            float[] heights;
            if (m_Heights.TryGet(key, out heights)) return heights;
            heights = new float[SnowState.BLOCK * SnowState.BLOCK];
            bool alive = true;
            for (int index = 0; index < m_Terrains.Count && alive; index++) alive = m_Terrains[index].Terrain != null;
            bool hasIce = m_Ice != null;
            Bounds ice = hasIce ? m_Ice.bounds : default(Bounds);
            // The ice's bounds are a box, which for a long winding creek covers hundreds of metres. Rays are cast only
            // in a block the ice really passes through.
            if (hasIce && m_IceQuery && !IceIn(blockX, blockZ, ice)) hasIce = false;
            int cellIndex = 0;
            for (int row = blockZ * SnowState.BLOCK; row < (blockZ + 1) * SnowState.BLOCK; row++)
                for (int column = blockX * SnowState.BLOCK; column < (blockX + 1) * SnowState.BLOCK; column++)
                {
                    float ground;
                    heights[cellIndex++] = TerrainHeight(column * SnowState.CELL, row * SnowState.CELL, alive, hasIce, ice, out ground) ? ground : float.NaN;
                }
            m_Heights.Add(key, heights);
            return heights;
        }

        private string m_Region = "";

        public void CacheTerrains(string region)
        {
            m_Region = region;
            m_Terrains.Clear();
            ModServices.SnowGround.m_Natural.Clear();
            m_Heights.Clear();
            ModServices.SnowShape.Forget();
            foreach (var terrain in Terrain.activeTerrains)
                if (Ours(terrain)) m_Terrains.Add(PieceOf(terrain));
            m_Ice = null;
            foreach (var collider in UnityEngine.Object.FindObjectsOfType<MeshCollider>())
                if (collider.name.EndsWith("Terrain_Mesh_Frozen") && collider.gameObject.scene.name.StartsWith(region)) { m_Ice = collider; break; }
            m_IceQuery = false;
            if (m_Ice != null)
            {
                Bounds whole = m_Ice.bounds;
                var seen = Physics.OverlapBox(whole.center, whole.extents + SnowGround.NewVector(ICE_MARGIN, ICE_MARGIN, ICE_MARGIN), Quaternion.identity, 1 << m_Ice.gameObject.layer, QueryTriggerInteraction.Ignore);
                foreach (var collider in seen) if (collider != null && collider.Pointer == m_Ice.Pointer) m_IceQuery = true;
                if (!m_IceQuery) MelonLoader.MelonLogger.Msg($"[{region}] The ice mesh is not seen by box overlap: its bounds are used as before.");
            }
        }

        // Some regions' frozen water is a mesh of its own over the bed (Pleasant Valley's creek: ice up to metres over
        // the terrain, the snow lay under it unseen). Where its flat surface stands over the terrain, it is the ground.
        private MeshCollider m_Ice;
        // Whether the game's box overlap sees the ice mesh at all (checked when the region is entered). If it does not,
        // a ray is cast for every cell inside the ice's bounds.
        private bool m_IceQuery;

        // Does the ice mesh reach into this block's column of space (the whole height a ray runs through)?
        private bool IceIn(int blockX, int blockZ, Bounds ice)
        {
            float side = SnowState.BLOCK * SnowState.CELL, minX = blockX * side, minZ = blockZ * side;
            if (minX > ice.max.x || minX + side < ice.min.x || minZ > ice.max.z || minZ + side < ice.min.z) return false;
            var found = Physics.OverlapBox(SnowGround.NewVector(minX + side * 0.5f, 0f, minZ + side * 0.5f), SnowGround.NewVector(side * 0.5f + ICE_MARGIN, ICE_FROM, side * 0.5f + ICE_MARGIN),
                                           Quaternion.identity, 1 << m_Ice.gameObject.layer, QueryTriggerInteraction.Ignore);
            foreach (var collider in found) if (collider != null && collider.Pointer == m_Ice.Pointer) return true;
            return false;
        }
        private const float ICE_FLAT = 0.99f, ICE_FROM = 1000f, ICE_MARGIN = 0.1f;

        // Only the region's own terrains count: while a save loads, other scenes' terrains are briefly active.
        private bool Ours(Terrain terrain) => terrain != null && terrain.terrainData != null && terrain.gameObject.scene.name.StartsWith(m_Region);

        private static TerrainPiece PieceOf(Terrain terrain)
        {
            Vector3 position = terrain.transform.position, size = terrain.terrainData.size;
            TerrainData data = terrain.terrainData;
            int resolution = data.heightmapResolution;
            var points = new float[resolution * resolution];
            Array.Fill(points, float.NaN);
            return new TerrainPiece { Terrain = terrain, Data = data, MinX = position.x, MinZ = position.z, MaxX = position.x + size.x, MaxZ = position.z + size.z, BaseHeight = position.y, Resolution = resolution, Points = points, HoleResolution = data.holesResolution, Holes = new Dictionary<int, bool>() };
        }

        // Marks ground changed only under a terrain that is new or gone for good.
        // A terrain that is merely switched off stays known (some regions toggle water terrain).
        public List<TerrainPiece> TerrainChanges()
        {
            List<TerrainPiece> changed = null;
            for (int index = m_Terrains.Count - 1; index >= 0; index--)
                if (m_Terrains[index].Terrain == null)
                {
                    (changed ??= new List<TerrainPiece>()).Add(m_Terrains[index]);
                    m_Terrains.RemoveAt(index);
                }
            var now = Terrain.activeTerrains;
            for (int index = 0; index < now.Length; index++)
            {
                if (!Ours(now[index])) continue;
                bool found = false;
                for (int innerIndex = 0; innerIndex < m_Terrains.Count && !found; innerIndex++) found = m_Terrains[innerIndex].Terrain.Pointer == now[index].Pointer;
                if (found) continue;
                TerrainPiece piece = PieceOf(now[index]);
                m_Terrains.Add(piece);
                (changed ??= new List<TerrainPiece>()).Add(piece);
            }
            if (changed != null) { ModServices.SnowGround.m_Natural.Clear(); m_Heights.Clear(); ModServices.SnowShape.Forget(); }
            return changed;
        }

        public int TerrainCount => m_Terrains.Count;

        private const float SAME_GROUND = 0.02f;
        // The smooth slope of the terrain that is the ground here; false where something else is (ice, a hole).
        public bool TerrainSlope(float x, float z, float ground, out float slopeX, out float slopeZ)
        {
            slopeX = slopeZ = 0f;
            for (int index = 0; index < m_Terrains.Count; index++)
            {
                TerrainPiece piece = m_Terrains[index];
                if (x < piece.MinX || z < piece.MinZ || x > piece.MaxX || z > piece.MaxZ || piece.Terrain == null) continue;
                if (Math.Abs(piece.Height(x, z) + piece.BaseHeight - ground) > SAME_GROUND) continue;
                piece.Slope(x, z, out slopeX, out slopeZ);
                return true;
            }
            return false;
        }

        // Highest terrain under the point (a lake terrain can lie under the main one).
        public bool TerrainHeight(float x, float z, out float y)
        {
            bool hasIce = m_Ice != null;
            return TerrainHeight(x, z, false, hasIce, hasIce ? m_Ice.bounds : default(Bounds), out y);
        }

        // 'alive': the terrains are known not to be destroyed, so each need not be asked.
        private bool TerrainHeight(float x, float z, bool alive, bool hasIce, Bounds ice, out float y)
        {
            y = float.MinValue;
            float cutAt = float.MinValue;
            var pieces = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(m_Terrains);
            for (int index = 0; index < pieces.Length; index++)
            {
                ref TerrainPiece piece = ref pieces[index];
                if (x < piece.MinX || z < piece.MinZ || x > piece.MaxX || z > piece.MaxZ) continue;
                if (!alive && piece.Terrain == null) continue;
                if (piece.Open(x, z)) { cutAt = Math.Max(cutAt, piece.Height(x, z) + piece.BaseHeight); continue; }
                y = Math.Max(y, piece.Height(x, z) + piece.BaseHeight);
            }
            // In a cave mouth's hole there is no ground. Another terrain far below (the sea ice, 100 m under the
            // airfield) is not it: taken for it, the snow dropped down the hole as a curtain across the passage.
            if (y < cutAt - HOLE_DEPTH) { y = float.MinValue; return false; }
            if (y > float.MinValue && hasIce)
            {
                RaycastHit hit;
                if (y < ice.max.y && x >= ice.min.x && x <= ice.max.x && z >= ice.min.z && z <= ice.max.z)
                {
                    bool struck = m_Ice.Raycast(new Ray(SnowGround.NewVector(x, ICE_FROM, z), SnowGround.NewVector(0f, -1f, 0f)), out hit, 2f * ICE_FROM);
                    if (struck && hit.normal.y > ICE_FLAT) y = Math.Max(y, hit.point.y);
                }
            }
            return y > float.MinValue;
        }
    }
}
