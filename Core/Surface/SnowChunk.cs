using Il2Cpp;
using MelonLoader;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessOutdoors
{
    // One 16 m square of snow: its own mesh over the cells it owns, smoothed with the apron it shares with its neighbours.
    internal class SnowChunk
    {
        // A skirt's texture slides down with it this much per metre, so its face is not one row of texels.
        private const float TEXTURE_RISE = 0.7f;
        internal const float SINK = 0.03f, TUCK = 0.15f, TUCK_DEPTH = 0.08f;
        // Passes over the fallen snow's surface (6 passes of 12.5 cm cells).
        private const int SURFACE_BLUR = 6;
        // Deeper snow is smoothed further (DEEP_BLUR more passes, about 40 cm across), blended in from
        // DEEP_SMOOTH_FROM of depth to fully DEEP_SMOOTH_FULL past it.
        private const int DEEP_BLUR = 12;
        private const float DEEP_SMOOTH_FROM = 0.15f, DEEP_SMOOTH_FULL = 0.5f;
        private float[] m_Deep;
        // Where snow only follows the terrain it is shaded like the ground, hiding the 2 m heightmap's facets.
        // Bend is the smooth slope less the triangle slope, read once per chunk.
        private float[] m_BendX, m_BendZ;
        private bool[] m_OnTerrain;
        private float m_Deepness;       // deep snow is shaded by its own shape, buried ground no longer shows
        // The snow's own relief (slope against the ground) is shaded from this steepness on: trails, banks, pits.
        private const float RELIEF_FROM = 0.08f, RELIEF_FULL = 0.2f;

        private const float RIPPLE_STRENGTH = 0.16f;
        // Wind lays fallen snow in long low waves: up to 8 % deeper or shallower, over about 3 and 7 m.
        internal static float Ripple(int column, int row)
        {
            float fine = Noise(column, row, 24, 11), coarse = Noise(column, row, 56, 23);
            return 1f + RIPPLE_STRENGTH * (0.6f * fine + 0.4f * coarse - 0.5f);
        }

        private static float Hash(int x, int z, int salt)
        {
            uint hash = (uint)(x * 374761393 + z * 668265263 + salt * 1442695041);
            hash = (hash ^ (hash >> 13)) * 1274126177u;
            return ((hash ^ (hash >> 16)) & 0xffff) / 65536f;
        }

        private static float Noise(int x, int z, int size, int salt)
        {
            int minX = SnowMath.FloorDiv(x, size), minZ = SnowMath.FloorDiv(z, size);
            float fractionX = (x - minX * size) / (float)size, fractionZ = (z - minZ * size) / (float)size;
            fractionX = fractionX * fractionX * (3f - 2f * fractionX); fractionZ = fractionZ * fractionZ * (3f - 2f * fractionZ);
            float value00 = Hash(minX, minZ, salt), value10 = Hash(minX + 1, minZ, salt), value01 = Hash(minX, minZ + 1, salt), value11 = Hash(minX + 1, minZ + 1, salt);
            return value00 + (value10 - value00) * fractionX + (value01 - value00) * fractionZ + (value00 - value10 - value01 + value11) * fractionX * fractionZ;
        }

        public readonly int ChunkX, ChunkZ;
        public readonly float CenterX, CenterZ;
        // Redrawn: wholly (Dirty set), or about the cells DirtyCell was given.
        public bool Dirty { get => m_Dirty; set { m_Dirty = value; if (value) m_Full = true; } }
        private bool m_Dirty = true, m_Full = true;
        private int m_DirtyMinColumn = int.MaxValue, m_DirtyMinRow = int.MaxValue, m_DirtyMaxColumn = -1, m_DirtyMaxRow = -1;
        // The fallen snow's smoothed surface, kept while the fallen depth (and the region's most) move less than this.
        private const float REBASE_DEPTH = 0.01f;
        private float[] m_Base;
        private float m_BaseFallen = -1f, m_BaseMost = -1f, m_LowY = float.NaN;
        private int[] m_EdgeEnd;
        private float[] m_EdgeX, m_EdgeZ;
        // One for every chunk: the mesh keeps its own copy of what it is handed.
        private static readonly SnowUpload s_Upload = new SnowUpload();

        private readonly ChunkGround m_Analysis;
        private readonly int m_PointsPerSide, m_InnerSide;
        private float[] m_Shown, m_Scratch, m_Mark;
        // Under a deck the snow is drawn no higher than just under its planks (SnowDeck draws what lies on it).
        private float[] m_Ceiling;
        // Vertices: the grid (m x m), then one on each horizontal and each vertical grid edge (used where the
        // snow's edge crosses it, at m_EdgeT along it), then the skirts closing the snow's edge (see Retriangulate).
        private readonly int m_GridCount, m_AcrossEdgeCount, m_UpEdgeCount;
        private readonly float[] m_EdgeCrossing;
        private readonly Vector2[] m_BaseTextureCoords;
        private readonly List<int> m_SkirtOf = new List<int>();
        private readonly List<Vector3> m_SkirtNormal = new List<Vector3>();
        private Vector3[] m_Vertices, m_Normals;
        private Vector2[] m_TextureCoords;
        private float m_TileX = 15f, m_TileZ = 15f;
        // The closing face reaches this far under the ground, so no light shows beneath it.
        private const float SKIRT_UNDER = 0.12f;
        private GameObject m_Object;
        private Mesh m_Mesh;

        public bool Dead => m_Object == null;

        public SnowChunk(int chunkX, int chunkZ, ChunkGround analysis, int mask)
        {
            ChunkX = chunkX; ChunkZ = chunkZ; m_Analysis = analysis;
            m_PointsPerSide = analysis.PointsPerSide; m_InnerSide = SnowState.BLOCK + 1;
            CenterX = (chunkX * SnowState.BLOCK + SnowState.BLOCK * 0.5f) * SnowState.CELL;
            CenterZ = (chunkZ * SnowState.BLOCK + SnowState.BLOCK * 0.5f) * SnowState.CELL;
            m_Shown = new float[m_PointsPerSide * m_PointsPerSide];
            m_Scratch = new float[m_PointsPerSide * m_PointsPerSide];
            m_Mark = new float[m_PointsPerSide * m_PointsPerSide];
            int pointsPerSide = m_InnerSide;
            m_GridCount = pointsPerSide * pointsPerSide; m_AcrossEdgeCount = (pointsPerSide - 1) * pointsPerSide; m_UpEdgeCount = pointsPerSide * (pointsPerSide - 1);
            m_EdgeCrossing = new float[m_AcrossEdgeCount + m_UpEdgeCount];
            m_BaseTextureCoords = new Vector2[m_GridCount + m_AcrossEdgeCount + m_UpEdgeCount];
            m_Vertices = new Vector3[m_BaseTextureCoords.Length];
            m_Normals = new Vector3[m_BaseTextureCoords.Length];

            TerrainSnow look = ModServices.SnowMaterial.ForRegion(SnowGround.NewVector(CenterX, 0f, CenterZ));
            m_TileX = look.TileX; m_TileZ = look.TileZ;
            m_Object = new GameObject($"SeamlessOutdoors_{chunkX}_{chunkZ}");
            m_Mesh = new Mesh { name = m_Object.name };
            m_Mesh.MarkDynamic();

            // Where the snow's edge crosses each grid edge (the field's zero), and every vertex's texture place:
            // the terrain's own splat mapping, so the texture lines up with the ground around it.
            for (int edge = 0; edge < m_EdgeCrossing.Length; edge++)
            {
                int firstPoint, secondPoint;
                EdgeEnds(edge, out firstPoint, out secondPoint);
                float firstField = analysis.Field[GridIndex(firstPoint)], secondField = analysis.Field[GridIndex(secondPoint)];
                m_EdgeCrossing[edge] = (firstField > 0f) != (secondField > 0f) ? firstField / (firstField - secondField) : float.NaN;
            }
            for (int vertex = 0; vertex < m_BaseTextureCoords.Length; vertex++)
            {
                float x, z;
                BasePlace(vertex, out x, out z);
                var textureCoord = default(Vector2); textureCoord.x = (x - look.OriginX) / look.TileX; textureCoord.y = (z - look.OriginZ) / look.TileZ; m_BaseTextureCoords[vertex] = textureCoord;
            }
            m_Look = look.Material;
        }

        // Built over several frames (BuildStep) to stay within the frame budget.
        private int m_Stage;
        private Material m_Look;
        public bool Ready => m_Stage >= 2;

        // The next piece of the making: the surface, then its triangles and the renderer (some 2-6 ms each).
        public void BuildStep()
        {
            long stageStart = SnowProfiler.Start();
            if (m_Stage == 0) { Rebuild(); m_Stage = 1; SnowProfiler.Stage(9, stageStart); return; }
            Retriangulate();
            m_Object.AddComponent<MeshFilter>().sharedMesh = m_Mesh;
            var renderer = m_Object.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = m_Look;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = true;
            ModServices.SnowWorld.Register(renderer);
            m_Stage = 2;
            SnowProfiler.Stage(10, stageStart);
        }

        private bool m_Core;
        private const int TRAIL_QUADS = 16;     // quads along a 2 m trail block
        private int m_AllValid;                 // 0: not looked yet, 1: ground under every point, 2: not

        // The ring moved: a chunk now in or out of the core shows or hides its undrawn trails' quads.
        public bool CoreStale => m_Recut || ModServices.SnowWorld.IsCore(this) != m_Core;

        // Some quads are left out for trails; m_Recut: those trails are gone, the quads are to be put back.
        private bool m_Cut, m_Recut;
        public bool TrailsGone() => m_Recut = m_Cut;

        public void CoreChanged()
        {
            if (CoreStale) Retriangulate();
        }

        // Local grid index -> index in the analysis grid (with its apron).
        private int GridIndex(int local) => (local / m_InnerSide + SnowGround.APRON) * m_PointsPerSide + (local % m_InnerSide + SnowGround.APRON);

        // Edge e: horizontal ones first ((i,j)-(i+1,j)), then vertical ((i,j)-(i,j+1)); its vertex is m_GridCount + e.
        private void EdgeEnds(int edge, out int firstPoint, out int secondPoint)
        {
            int pointsPerSide = m_InnerSide;
            if (edge < m_AcrossEdgeCount) { firstPoint = (edge / (pointsPerSide - 1)) * pointsPerSide + edge % (pointsPerSide - 1); secondPoint = firstPoint + 1; }
            else { edge -= m_AcrossEdgeCount; firstPoint = edge; secondPoint = edge + pointsPerSide; }
        }

        private int AcrossEdge(int column, int row) => m_GridCount + row * (m_InnerSide - 1) + column;
        private int UpEdge(int column, int row) => m_GridCount + m_AcrossEdgeCount + row * m_InnerSide + column;

        private void BasePlace(int vertex, out float x, out float z)
        {
            int apron = SnowGround.APRON;
            if (vertex < m_GridCount)
            {
                x = (m_Analysis.FirstColumn + vertex % m_InnerSide + apron) * SnowState.CELL; z = (m_Analysis.FirstRow + vertex / m_InnerSide + apron) * SnowState.CELL;
                return;
            }
            int edge = vertex - m_GridCount, firstPoint, secondPoint;
            EdgeEnds(edge, out firstPoint, out secondPoint);
            float share = float.IsNaN(m_EdgeCrossing[edge]) ? 0f : m_EdgeCrossing[edge];
            float firstX, firstZ, secondX, secondZ;
            BasePlace(firstPoint, out firstX, out firstZ); BasePlace(secondPoint, out secondX, out secondZ);
            x = firstX + (secondX - firstX) * share; z = firstZ + (secondZ - firstZ) * share;
        }

        // The end of an edge that has snow (the edge's vertex stands at its height).
        private int SnowEnd(int edge)
        {
            int firstPoint, secondPoint;
            EdgeEnds(edge, out firstPoint, out secondPoint);
            return m_Analysis.Field[GridIndex(firstPoint)] > 0f ? firstPoint : secondPoint;
        }

        // Cuts quads at the snow edge (marching squares) and hangs a face down along it.
        // Quads under trail blocks are left out; SnowFine or the far layer draws them.
        public void Retriangulate()
        {
            int apron = SnowGround.APRON, pointsPerSide = m_InnerSide;
            var analysis = m_Analysis;
            var triangles = new List<int>();
            m_SkirtOf.Clear(); m_SkirtNormal.Clear();
            var skirtAt = new Dictionary<int, int>();
            int baseCount = m_BaseTextureCoords.Length;
            m_Core = ModServices.SnowWorld.IsCore(this);
            m_Cut = m_Recut = false;
            var ring = new int[4];
            var edges = new int[4];
            var polygon = new List<int>(6);
            var crossing = new List<bool>(6);
            // Trails are kept by 2 m block (16 x 16 quads) and looked up once each
            // (0: not yet, 1: drawn here, 2: left out).
            var block = new byte[(pointsPerSide - 1) / TRAIL_QUADS * ((pointsPerSide - 1) / TRAIL_QUADS)];
            for (int row = 0; row < pointsPerSide - 1; row++)
                for (int column = 0; column < pointsPerSide - 1; column++)
                {
                    int pointIndex = row * pointsPerSide + column;
                    ring[0] = pointIndex; ring[1] = pointIndex + 1; ring[2] = pointIndex + pointsPerSide + 1; ring[3] = pointIndex + pointsPerSide;
                    edges[0] = AcrossEdge(column, row); edges[1] = UpEdge(column + 1, row); edges[2] = AcrossEdge(column, row + 1); edges[3] = UpEdge(column, row);
                    int inside = 0;
                    for (int corner = 0; corner < 4; corner++) if (analysis.Field[GridIndex(ring[corner])] > 0f) inside++;
                    if (inside == 0) continue;
                    // A trail patch draws its whole square, including the cut quads along the snow's edge.
                    {
                        int blockIndex = row / TRAIL_QUADS * ((pointsPerSide - 1) / TRAIL_QUADS) + column / TRAIL_QUADS;
                        if (block[blockIndex] == 0)
                        {
                            float blockX = (analysis.FirstColumn + column + apron + 0.5f) * SnowState.CELL, blockZ = (analysis.FirstRow + row + apron + 0.5f) * SnowState.CELL;
                            block[blockIndex] = ModServices.SnowFine.Drawn(blockX, blockZ) || (!m_Core && SnowFine.HasTrail(blockX, blockZ)) ? (byte)2 : (byte)1;
                        }
                        if (block[blockIndex] == 2) { m_Cut = true; continue; }
                    }
                    if (inside == 4)
                    {
                        // Diagonals alternate by world cell, so the shading has no one-way grain and matches across chunks.
                        if (((analysis.FirstColumn + column + apron + analysis.FirstRow + row + apron) & 1) == 0) { triangles.Add(pointIndex); triangles.Add(pointIndex + pointsPerSide); triangles.Add(pointIndex + 1); triangles.Add(pointIndex + 1); triangles.Add(pointIndex + pointsPerSide); triangles.Add(pointIndex + pointsPerSide + 1); }
                        else { triangles.Add(pointIndex); triangles.Add(pointIndex + pointsPerSide); triangles.Add(pointIndex + pointsPerSide + 1); triangles.Add(pointIndex); triangles.Add(pointIndex + pointsPerSide + 1); triangles.Add(pointIndex + 1); }
                        continue;
                    }
                    // Round the quad anticlockwise from above; corners with snow, and the crossing on each edge that changes.
                    polygon.Clear(); crossing.Clear();
                    for (int corner = 0; corner < 4; corner++)
                    {
                        bool insideFirst = analysis.Field[GridIndex(ring[corner])] > 0f, insideSecond = analysis.Field[GridIndex(ring[(corner + 1) & 3])] > 0f;
                        if (insideFirst) { polygon.Add(ring[corner]); crossing.Add(false); }
                        if (insideFirst != insideSecond) { polygon.Add(edges[corner]); crossing.Add(true); }
                    }
                    // Unity's front faces wind clockwise seen from the front: the fan runs backwards.
                    for (int corner = 1; corner < polygon.Count - 1; corner++) { triangles.Add(polygon[0]); triangles.Add(polygon[corner + 1]); triangles.Add(polygon[corner]); }
                    // The cut between two crossings is the snow's edge: a face down from it, both ways round.
                    for (int corner = 0; corner < polygon.Count; corner++)
                    {
                        int next = (corner + 1) % polygon.Count;
                        if (!crossing[corner] || !crossing[next]) continue;
                        int firstVertex = polygon[corner], secondVertex = polygon[next];
                        float minX, minZ, maxX, maxZ;
                        BasePlace(firstVertex, out minX, out minZ); BasePlace(secondVertex, out maxX, out maxZ);
                        // Snow lies to the left going round anticlockwise, so out is to the right.
                        float offsetX = maxX - minX, offsetZ = maxZ - minZ, length = (float)Math.Sqrt(offsetX * offsetX + offsetZ * offsetZ);
                        if (length < 1e-5f) continue;
                        var outward = SnowGround.NewVector(offsetZ / length, 0f, -offsetX / length);
                        int firstSkirt = Skirt(firstVertex, outward, skirtAt, baseCount), secondSkirt = Skirt(secondVertex, outward, skirtAt, baseCount);
                        triangles.Add(firstVertex); triangles.Add(firstSkirt); triangles.Add(secondVertex); triangles.Add(secondVertex); triangles.Add(firstSkirt); triangles.Add(secondSkirt);
                        triangles.Add(firstVertex); triangles.Add(secondVertex); triangles.Add(firstSkirt); triangles.Add(secondVertex); triangles.Add(secondSkirt); triangles.Add(firstSkirt);
                    }
                }

            int total = baseCount + m_SkirtOf.Count;
            if (m_Vertices.Length != total)
            {
                var vertices = new Vector3[total];
                var normals = new Vector3[total];
                Array.Copy(m_Vertices, vertices, Math.Min(baseCount, m_Vertices.Length));
                Array.Copy(m_Normals, normals, Math.Min(baseCount, m_Normals.Length));
                m_Vertices = vertices; m_Normals = normals;
            }
            m_TextureCoords = new Vector2[total];
            Array.Copy(m_BaseTextureCoords, m_TextureCoords, baseCount);
            PlaceSkirts();
            m_Mesh.Clear();
            s_Upload.Vertices(m_Mesh, m_Vertices);
            s_Upload.Normals(m_Mesh, m_Normals);
            s_Upload.TextureCoords(m_Mesh, m_TextureCoords);
            s_Upload.Triangles(m_Mesh, triangles);
            m_Mesh.RecalculateBounds();
        }

        // The skirt vertex under an edge vertex (one per vertex, its facing averaged over the edges it closes).
        private int Skirt(int baseVertex, Vector3 outward, Dictionary<int, int> skirtAt, int baseCount)
        {
            int skirtIndex;
            if (skirtAt.TryGetValue(baseVertex, out skirtIndex))
            {
                m_SkirtNormal[skirtIndex] = m_SkirtNormal[skirtIndex] + outward;
                return baseCount + skirtIndex;
            }
            skirtIndex = m_SkirtOf.Count;
            m_SkirtOf.Add(baseVertex);
            m_SkirtNormal.Add(outward);
            skirtAt[baseVertex] = skirtIndex;
            return baseCount + skirtIndex;
        }

        // Skirts hang from their edge vertex to under the ground there.
        private void PlaceSkirts()
        {
            int baseCount = m_BaseTextureCoords.Length;
            for (int skirtIndex = 0; skirtIndex < m_SkirtOf.Count; skirtIndex++)
            {
                int baseVertex = m_SkirtOf[skirtIndex];
                Vector3 top = m_Vertices[baseVertex];
                float ground = m_Analysis.Ground[GridIndex(SnowEnd(baseVertex - m_GridCount))];
                var bottom = top;
                bottom.y = Math.Min(top.y - 0.02f, ground - SINK - SKIRT_UNDER);
                m_Vertices[baseCount + skirtIndex] = bottom;
                // Its texture slides down with it, so the face is not one smeared row of texels.
                if (m_TextureCoords != null && m_TextureCoords.Length > baseCount + skirtIndex)
                {
                    var textureCoord = m_BaseTextureCoords[baseVertex];
                    float drop = TEXTURE_RISE * (bottom.y - top.y);
                    textureCoord.x += drop / m_TileX; textureCoord.y += drop / m_TileZ;
                    m_TextureCoords[baseCount + skirtIndex] = textureCoord;
                }
                Vector3 outward = m_SkirtNormal[skirtIndex];
                float length = (float)Math.Sqrt(outward.x * outward.x + outward.z * outward.z);
                m_Normals[baseCount + skirtIndex] = length > 1e-5f ? SnowGround.NewVector(outward.x / length, 0f, outward.z / length) : SnowGround.NewVector(0f, 1f, 0f);
            }
        }

        // The drawn surface (and the ground under it) at a point, read off the same two triangles the mesh
        // splits each quad into, so a mesh laid on it meets this one without a seam.
        public bool SurfaceAt(float x, float z, out float surface, out float ground)
        {
            surface = ground = 0f;
            float gridX = x / SnowState.CELL, gridZ = z / SnowState.CELL;
            int column = (int)Math.Floor(gridX), row = (int)Math.Floor(gridZ);
            float fractionX = gridX - column, fractionZ = gridZ - row;
            // A point on a grid line belongs to the quads on both sides,
            // so it is dropped only when both are missing.
            const float ON_LINE = 1e-4f;
            for (int corner = 0; corner < 4; corner++)
            {
                int columnStep = (corner & 1) != 0 ? 1 : 0, rowStep = (corner & 2) != 0 ? 1 : 0;
                if ((columnStep == 1 && fractionX > ON_LINE) || (rowStep == 1 && fractionZ > ON_LINE)) continue;
                if (QuadSurface(column - columnStep, row - rowStep, columnStep == 1 ? 1f : fractionX, rowStep == 1 ? 1f : fractionZ, out surface, out ground)) return true;
            }
            return false;
        }

        private bool QuadSurface(int column, int row, float fractionX, float fractionZ, out float surface, out float ground)
        {
            surface = ground = 0f;
            int localColumn = column - m_Analysis.FirstColumn, localRow = row - m_Analysis.FirstRow;
            if (localColumn < 0 || localRow < 0 || localColumn >= m_PointsPerSide - 1 || localRow >= m_PointsPerSide - 1) return false;
            int index00 = localRow * m_PointsPerSide + localColumn, index10 = index00 + 1, index01 = index00 + m_PointsPerSide, index11 = index01 + 1;
            if (!Valid(index00) || !Valid(index10) || !Valid(index01) || !Valid(index11)) return false;
            surface = Triangle(Height(index00), Height(index10), Height(index01), Height(index11), fractionX, fractionZ, ((column + row) & 1) == 0);
            ground = Triangle(m_Analysis.Ground[index00], m_Analysis.Ground[index10], m_Analysis.Ground[index01], m_Analysis.Ground[index11], fractionX, fractionZ, ((column + row) & 1) == 0);
            return true;
        }

        // How far into the snow a point lies by the edge field (over 0: snow), blended over its quad.
        public float FieldAt(float x, float z)
        {
            float gridX = x / SnowState.CELL, gridZ = z / SnowState.CELL;
            int column = (int)Math.Floor(gridX), row = (int)Math.Floor(gridZ);
            float fractionX = gridX - column, fractionZ = gridZ - row;
            int localColumn = column - m_Analysis.FirstColumn, localRow = row - m_Analysis.FirstRow;
            if (localColumn < 0 || localRow < 0 || localColumn >= m_PointsPerSide - 1 || localRow >= m_PointsPerSide - 1) return 1f;
            int pointIndex = localRow * m_PointsPerSide + localColumn;
            float lowerValue = m_Analysis.Field[pointIndex] + (m_Analysis.Field[pointIndex + 1] - m_Analysis.Field[pointIndex]) * fractionX;
            float upperValue = m_Analysis.Field[pointIndex + m_PointsPerSide] + (m_Analysis.Field[pointIndex + m_PointsPerSide + 1] - m_Analysis.Field[pointIndex + m_PointsPerSide]) * fractionX;
            return lowerValue + (upperValue - lowerValue) * fractionZ;
        }

        // In a quad the snow's edge cuts: the surface, as high as the corners with snow (as the mesh's edge
        // vertices stand). False elsewhere.
        public bool EdgeSurfaceAt(float x, float z, out float surface, out float ground)
        {
            surface = ground = 0f;
            float gridX = x / SnowState.CELL, gridZ = z / SnowState.CELL;
            int column = (int)Math.Floor(gridX), row = (int)Math.Floor(gridZ);
            float fractionX = gridX - column, fractionZ = gridZ - row;
            int localColumn = column - m_Analysis.FirstColumn, localRow = row - m_Analysis.FirstRow;
            if (localColumn < 0 || localRow < 0 || localColumn >= m_PointsPerSide - 1 || localRow >= m_PointsPerSide - 1) return false;
            int pointIndex = localRow * m_PointsPerSide + localColumn;
            int count = 0; float heightSum = 0f, groundSum = 0f;
            for (int corner = 0; corner < 4; corner++)
            {
                int neighbour = pointIndex + (corner & 1) + ((corner & 2) != 0 ? m_PointsPerSide : 0);
                if (m_Analysis.Field[neighbour] <= 0f || !Valid(neighbour)) continue;
                heightSum += Height(neighbour); groundSum += m_Analysis.Ground[neighbour]; count++;
            }
            if (count == 0 || count == 4) return false;
            float averageHeight = heightSum / count, averageGround = groundSum / count;
            Func<int, float> height = neighbour => m_Analysis.Field[neighbour] > 0f && Valid(neighbour) ? Height(neighbour) : averageHeight;
            Func<int, float> under = neighbour => m_Analysis.Field[neighbour] > 0f && Valid(neighbour) ? m_Analysis.Ground[neighbour] : averageGround;
            bool even = ((column + row) & 1) == 0;
            surface = Triangle(height(pointIndex), height(pointIndex + 1), height(pointIndex + m_PointsPerSide), height(pointIndex + m_PointsPerSide + 1), fractionX, fractionZ, even);
            ground = Triangle(under(pointIndex), under(pointIndex + 1), under(pointIndex + m_PointsPerSide), under(pointIndex + m_PointsPerSide + 1), fractionX, fractionZ, even);
            return true;
        }

        // The mesh's own shading normal at a point: its vertex normals, blended over the same triangles.
        public bool NormalAt(float x, float z, out Vector3 normal)
        {
            normal = default(Vector3);
            float gridX = x / SnowState.CELL, gridZ = z / SnowState.CELL;
            int column = (int)Math.Floor(gridX), row = (int)Math.Floor(gridZ);
            float fractionX = gridX - column, fractionZ = gridZ - row;
            int localColumn = column - m_Analysis.FirstColumn, localRow = row - m_Analysis.FirstRow;
            if (localColumn < 1 || localRow < 1 || localColumn >= m_PointsPerSide - 2 || localRow >= m_PointsPerSide - 2) return false;
            int index00 = localRow * m_PointsPerSide + localColumn;
            Vector3 normal00, normal10, normal01, normal11;
            if (!VertexNormal(index00, out normal00) || !VertexNormal(index00 + 1, out normal10) || !VertexNormal(index00 + m_PointsPerSide, out normal01) || !VertexNormal(index00 + m_PointsPerSide + 1, out normal11)) return false;
            bool even = ((column + row) & 1) == 0;
            float normalX = Triangle(normal00.x, normal10.x, normal01.x, normal11.x, fractionX, fractionZ, even), normalY = Triangle(normal00.y, normal10.y, normal01.y, normal11.y, fractionX, fractionZ, even), normalZ = Triangle(normal00.z, normal10.z, normal01.z, normal11.z, fractionX, fractionZ, even);
            float inverseLength = 1f / (float)Math.Sqrt(normalX * normalX + normalY * normalY + normalZ * normalZ);
            normal.x = normalX * inverseLength; normal.y = normalY * inverseLength; normal.z = normalZ * inverseLength;
            return true;
        }

        // As Rebuild works them out for the mesh.
        private bool VertexNormal(int gridIndex, out Vector3 normal)
        {
            normal = default(Vector3);
            if (!Valid(gridIndex)) return false;
            float height = Height(gridIndex);
            float leftHeight = Valid(gridIndex - 1) ? Height(gridIndex - 1) : height, rightHeight = Valid(gridIndex + 1) ? Height(gridIndex + 1) : height;
            float lowerHeight = Valid(gridIndex - m_PointsPerSide) ? Height(gridIndex - m_PointsPerSide) : height, upperHeight = Valid(gridIndex + m_PointsPerSide) ? Height(gridIndex + m_PointsPerSide) : height;
            EnsureBend();
            float normalY = 2f * SnowState.CELL, normalX = leftHeight - rightHeight, normalZ = lowerHeight - upperHeight;
            Shade(gridIndex, normalY, ref normalX, ref normalZ);
            float inverseLength = 1f / (float)Math.Sqrt(normalX * normalX + normalY * normalY + normalZ * normalZ);
            normal.x = normalX * inverseLength; normal.y = normalY * inverseLength; normal.z = normalZ * inverseLength;
            return true;
        }

        internal static float Triangle(float h00, float h10, float h01, float h11, float fractionX, float fractionZ, bool even)
        {
            if (even)
                return fractionX + fractionZ <= 1f ? h00 + fractionX * (h10 - h00) + fractionZ * (h01 - h00)
                                   : h11 + (1f - fractionX) * (h01 - h11) + (1f - fractionZ) * (h10 - h11);
            return fractionZ >= fractionX ? h00 + fractionZ * (h01 - h00) + fractionX * (h11 - h01)
                          : h00 + fractionX * (h10 - h00) + fractionZ * (h11 - h10);
        }

        private bool Valid(int pointIndex) => !float.IsNaN(m_Analysis.Ground[pointIndex]);

        // Local index in the apron grid of a world cell, or -1.
        public int Local(int column, int row)
        {
            int localColumn = column - m_Analysis.FirstColumn, localRow = row - m_Analysis.FirstRow;
            return localColumn < 0 || localRow < 0 || localColumn >= m_PointsPerSide || localRow >= m_PointsPerSide ? -1 : localRow * m_PointsPerSide + localColumn;
        }

        public bool Owns(int column, int row)
        {
            int localColumn = column - m_Analysis.FirstColumn - SnowGround.APRON, localRow = row - m_Analysis.FirstRow - SnowGround.APRON;
            return localColumn >= 0 && localRow >= 0 && localColumn < m_InnerSide && localRow < m_InnerSide;
        }

        public bool ValidAt(int pointIndex) => pointIndex >= 0 && Valid(pointIndex);
        public float GroundAt(int pointIndex) => m_Analysis.Ground[pointIndex];
        public float TaperAt(int pointIndex) => m_Analysis.Taper[pointIndex];
        public float CapAt(int pointIndex) => m_Analysis.Cap[pointIndex];
        public float ShownAt(int pointIndex) => m_Shown[pointIndex];

        public void Rebuild()
        {
            int pointsPerSide = m_PointsPerSide;
            var analysis = m_Analysis;
            float fallen = ModServices.SnowState.Fallen(), most = ModServices.SnowRegionDepth.Max;
            // The fallen snow's smoothed surface depends on its depth alone: worked out again only when that moved
            // (a redraw for a step or a dug spot leaves it be and works out just the cells around what changed).
            bool full = m_Full || m_Base == null || m_DirtyMaxColumn < m_DirtyMinColumn
                || Math.Abs(fallen - m_BaseFallen) >= REBASE_DEPTH || Math.Abs(most - m_BaseMost) >= REBASE_DEPTH;
            int firstColumn, firstRow, lastColumn, lastRow;
            long lap = SnowProfiler.Start();
            int kind = full ? 11 : 21;
            if (full)
            {
                BuildBase(fallen);
                m_BaseFallen = fallen; m_BaseMost = most;
                SnowProfiler.Lap(kind, ref lap);
                // Where the player has changed no snow, Depth is the fallen snow's and every mark is exactly 0: nothing to work out.
                // (The first few such chunks are worked out the long way too, and compared, with the debug keys on.)
                bool marked = ModServices.SnowState.AnyBlockIn(analysis.FirstColumn, analysis.FirstRow, analysis.FirstColumn + pointsPerSide - 1, analysis.FirstRow + pointsPerSide - 1);
                bool check = !marked && s_Checked < MARK_CHECKS && SeamlessOutdoorsMod.DebugKeys.Value;
                if (!marked && !check) Array.Clear(m_Mark, 0, m_Mark.Length);
                else
                {
                    for (int pointIndex = 0; pointIndex < m_Mark.Length; pointIndex++) m_Mark[pointIndex] = Valid(pointIndex) ? RawMark(pointIndex, fallen) : 0f;
                    Blur(ref m_Mark, 1); Blur(ref m_Mark, pointsPerSide);
                    if (check)
                    {
                        s_Checked++;
                        float largest = 0f;
                        for (int pointIndex = 0; pointIndex < m_Mark.Length; pointIndex++) largest = Math.Max(largest, Math.Abs(m_Mark[pointIndex]));
                        MelonLoader.MelonLogger.Msg($"[CHECK] Chunk {ChunkX},{ChunkZ}: no player snow near, marks worked out anyway: largest {largest:E2} (must be 0) {s_Checked}/{MARK_CHECKS}.");
                        if (largest != 0f) MelonLoader.MelonLogger.Warning("[CHECK] The marks of a chunk with no player snow are not 0: the shortcut would change the snow.");
                    }
                }
                SnowProfiler.Lap(kind + 1, ref lap);
                firstColumn = firstRow = 0; lastColumn = lastRow = pointsPerSide - 1;
            }
            else
            {
                // What the player did is smoothed once (one cell each way): the cells it reaches.
                firstColumn = Math.Max(0, m_DirtyMinColumn - 1); firstRow = Math.Max(0, m_DirtyMinRow - 1);
                lastColumn = Math.Min(pointsPerSide - 1, m_DirtyMaxColumn + 1); lastRow = Math.Min(pointsPerSide - 1, m_DirtyMaxRow + 1);
                BlurMarkWindow(fallen, firstColumn, firstRow, lastColumn, lastRow);
                SnowProfiler.Lap(kind + 1, ref lap);
            }
            for (int row = firstRow; row <= lastRow; row++)
                for (int column = firstColumn; column <= lastColumn; column++)
                {
                    int pointIndex = row * pointsPerSide + column;
                    m_Shown[pointIndex] = !Valid(pointIndex) ? 0f : Math.Min(ModServices.SnowRegionDepth.Soft(Math.Max(0f, m_Base[pointIndex] - analysis.Ground[pointIndex] + m_Mark[pointIndex])), analysis.Cap[pointIndex]);
                }

            SnowProfiler.Lap(kind + 2, ref lap);
            Ceiling();
            SnowProfiler.Lap(kind + 3, ref lap);
            EnsureBend();
            SnowProfiler.Lap(kind + 4, ref lap);
            m_Deepness = SnowMath.Smooth((fallen - DEEP_SMOOTH_FROM) / DEEP_SMOOTH_FULL);

            // The points whose height changed, and one more round whose shading follows them.
            int apron = SnowGround.APRON, innerSide = m_InnerSide;
            if (float.IsNaN(m_LowY))
            {
                m_LowY = float.MaxValue;
                for (int pointIndex = 0; pointIndex < analysis.Ground.Length; pointIndex++) if (Valid(pointIndex)) m_LowY = Math.Min(m_LowY, analysis.Ground[pointIndex]);
            }
            float lowY = m_LowY;
            int firstInnerColumn = Math.Max(0, firstColumn - 1 - apron), firstInnerRow = Math.Max(0, firstRow - 1 - apron), lastInnerColumn = Math.Min(innerSide - 1, lastColumn + 1 - apron), lastInnerRow = Math.Min(innerSide - 1, lastRow + 1 - apron);
            for (int row = firstInnerRow; row <= lastInnerRow; row++)
                for (int column = firstInnerColumn; column <= lastInnerColumn; column++)
                {
                    int pointIndex = row * innerSide + column, gridIndex = (row + apron) * pointsPerSide + (column + apron);
                    var vertex = default(Vector3);
                    vertex.x = (analysis.FirstColumn + column + apron) * SnowState.CELL; vertex.z = (analysis.FirstRow + row + apron) * SnowState.CELL;
                    vertex.y = Valid(gridIndex) ? Height(gridIndex) : lowY;
                    m_Vertices[pointIndex] = vertex;

                    float height = vertex.y;
                    float leftHeight = Valid(gridIndex - 1) ? Height(gridIndex - 1) : height, rightHeight = Valid(gridIndex + 1) ? Height(gridIndex + 1) : height;
                    float lowerHeight = Valid(gridIndex - pointsPerSide) ? Height(gridIndex - pointsPerSide) : height, upperHeight = Valid(gridIndex + pointsPerSide) ? Height(gridIndex + pointsPerSide) : height;
                    float normalY = 2f * SnowState.CELL, normalX = leftHeight - rightHeight, normalZ = lowerHeight - upperHeight;
                    Shade(gridIndex, normalY, ref normalX, ref normalZ);
                    float inverseLength = 1f / (float)Math.Sqrt(normalX * normalX + normalY * normalY + normalZ * normalZ);
                    var normal = default(Vector3); normal.x = normalX * inverseLength; normal.y = normalY * inverseLength; normal.z = normalZ * inverseLength;
                    m_Normals[pointIndex] = normal;
                }
            SnowProfiler.Lap(kind + 5, ref lap);
            // Where the snow's edge crosses a grid edge: at the crossing, as high as the end with snow (full height
            // against a wall, at the ground where an open edge was already brought down to it).
            if (m_EdgeEnd == null)
            {
                m_EdgeEnd = new int[m_EdgeCrossing.Length]; m_EdgeX = new float[m_EdgeCrossing.Length]; m_EdgeZ = new float[m_EdgeCrossing.Length];
                for (int edge = 0; edge < m_EdgeCrossing.Length; edge++)
                {
                    m_EdgeEnd[edge] = SnowEnd(edge);
                    BasePlace(m_GridCount + edge, out m_EdgeX[edge], out m_EdgeZ[edge]);
                }
            }
            for (int edge = 0; edge < m_EdgeCrossing.Length; edge++)
            {
                int vertexIndex = m_GridCount + edge, end = m_EdgeEnd[edge];
                var vertex = m_Vertices[end];
                if (!float.IsNaN(m_EdgeCrossing[edge])) { vertex.x = m_EdgeX[edge]; vertex.z = m_EdgeZ[edge]; }
                m_Vertices[vertexIndex] = vertex;
                m_Normals[vertexIndex] = m_Normals[end];
            }
            SnowProfiler.Lap(kind + 6, ref lap);
            PlaceSkirts();
            SnowProfiler.Lap(kind + 7, ref lap);
            s_Upload.Vertices(m_Mesh, m_Vertices);
            s_Upload.Normals(m_Mesh, m_Normals);
            if (m_TextureCoords != null && m_TextureCoords.Length == m_Vertices.Length && m_SkirtOf.Count > 0) s_Upload.TextureCoords(m_Mesh, m_TextureCoords);
            m_Mesh.RecalculateBounds();
            SnowProfiler.Lap(kind + 8, ref lap);
            m_Dirty = false; m_Full = false;
            m_DirtyMinColumn = m_DirtyMinRow = int.MaxValue; m_DirtyMaxColumn = m_DirtyMaxRow = -1;
            // Trail blocks laid on this surface, and decks over it, follow it where it changed.
            float minX = (analysis.FirstColumn + apron + firstInnerColumn) * SnowState.CELL, minZ = (analysis.FirstRow + apron + firstInnerRow) * SnowState.CELL;
            float maxX = (analysis.FirstColumn + apron + lastInnerColumn) * SnowState.CELL, maxZ = (analysis.FirstRow + apron + lastInnerRow) * SnowState.CELL;
            ModServices.SnowFine.SurfaceChanged(ChunkX, ChunkZ, minX, minZ, maxX, maxZ);
            ModServices.SnowDeck.GroundChanged((minX + maxX) * 0.5f, (minZ + maxZ) * 0.5f, Math.Max(maxX - minX, maxZ - minZ) * 0.5f);
            SnowProfiler.Lap(kind + 9, ref lap);
        }

        // Thinner than this the snow is not shaped at all; the waves and smoothing come on over the span after it.
        private const float UNSHAPED_UNDER = 0.07f, SHAPING_SPAN = 0.13f;

        // Smooths the fallen surface (3 passes) so steps read as one bank and deep snow hides small ground shapes.
        // The smoothing reach grows with depth.
        private void BuildBase(float fallen)
        {
            int pointsPerSide = m_PointsPerSide;
            var analysis = m_Analysis;
            if (m_Base == null) m_Base = new float[pointsPerSide * pointsPerSide];
            if (s_Keep == null || s_Keep.Length < pointsPerSide * pointsPerSide) s_Keep = new float[pointsPerSide * pointsPerSide];
            if (s_Even == null || s_Even.Length < pointsPerSide * pointsPerSide) s_Even = new float[pointsPerSide * pointsPerSide];
            float shaping = SnowMath.Smooth((fallen - UNSHAPED_UNDER) / SHAPING_SPAN);
            for (int pointIndex = 0; pointIndex < m_Base.Length; pointIndex++)
            {
                if (!Valid(pointIndex)) { m_Base[pointIndex] = 0f; continue; }
                int column = pointIndex % pointsPerSide, row = pointIndex / pointsPerSide;
                // Wind waves, and the bank against a rock or log.
                float ripple = Ripple(analysis.FirstColumn + column, analysis.FirstRow + row) * (1f + analysis.Drift[pointIndex]);
                float lay = Math.Min(fallen, analysis.Cap[pointIndex]) * analysis.Taper[pointIndex];
                // On a raised floor the snow lies as high as outside: less deep by what the floor stands higher.
                float risen = analysis.Inward[pointIndex] >= 0f ? analysis.Rise[pointIndex] : 0f;
                float lies = Math.Max(0f, lay * ripple - risen);
                s_Even[pointIndex] = Math.Max(0f, lay - risen);
                m_Base[pointIndex] = analysis.Ground[pointIndex] + lies;
                // At least this much stays on it through the smoothing below, below which thin snow tucks under.
                s_Keep[pointIndex] = Math.Min(lies, TUCK_DEPTH);
            }
            for (int pass = 0; pass < SURFACE_BLUR; pass++) { Blur(ref m_Base, 1); Blur(ref m_Base, pointsPerSide); }
            if (fallen > DEEP_SMOOTH_FROM)
            {
                if (m_Deep == null) m_Deep = new float[m_Base.Length];
                Array.Copy(m_Base, m_Deep, m_Base.Length);
                for (int pass = 0; pass < DEEP_BLUR; pass++) { Blur(ref m_Deep, 1); Blur(ref m_Deep, pointsPerSide); }
                float deepShare = SnowMath.Smooth((fallen - DEEP_SMOOTH_FROM) / DEEP_SMOOTH_FULL);
                for (int pointIndex = 0; pointIndex < m_Base.Length; pointIndex++)
                    if (Valid(pointIndex)) m_Base[pointIndex] += (m_Deep[pointIndex] - m_Base[pointIndex]) * deepShare;
            }
            // Keeps thinned snow on small ridges from sinking under the ground and showing a bare strip.
            for (int pointIndex = 0; pointIndex < m_Base.Length; pointIndex++)
                if (Valid(pointIndex)) m_Base[pointIndex] = Math.Max(m_Base[pointIndex], analysis.Ground[pointIndex] + s_Keep[pointIndex]);
            // Thin snow lies evenly on the ground: filled creases would rise out of it as lines.
            if (shaping >= 1f) return;
            for (int pointIndex = 0; pointIndex < m_Base.Length; pointIndex++)
            {
                if (!Valid(pointIndex)) continue;
                float even = analysis.Ground[pointIndex] + s_Even[pointIndex];
                m_Base[pointIndex] = even + (m_Base[pointIndex] - even) * shaping;
            }
        }

        private void EnsureBend()
        {
            if (m_BendX != null) return;
            int pointsPerSide = m_PointsPerSide;
            var analysis = m_Analysis;
            m_BendX = new float[pointsPerSide * pointsPerSide]; m_BendZ = new float[pointsPerSide * pointsPerSide];
            m_OnTerrain = new bool[pointsPerSide * pointsPerSide];
            // The chunk's own points and one ring round them: nothing else is drawn.
            int first = SnowGround.APRON - 1, last = pointsPerSide - SnowGround.APRON;
            for (int row = first; row <= last; row++)
                for (int column = first; column <= last; column++)
                {
                    int pointIndex = row * pointsPerSide + column;
                    if (!Valid(pointIndex) || !Valid(pointIndex - 1) || !Valid(pointIndex + 1) || !Valid(pointIndex - pointsPerSide) || !Valid(pointIndex + pointsPerSide)) continue;
                    float slopeX, slopeZ;
                    if (!ModServices.GroundTerrains.TerrainSlope((analysis.FirstColumn + column) * SnowState.CELL, (analysis.FirstRow + row) * SnowState.CELL, analysis.Ground[pointIndex], out slopeX, out slopeZ)) continue;
                    m_OnTerrain[pointIndex] = true;
                    m_BendX[pointIndex] = slopeX - (analysis.Ground[pointIndex + 1] - analysis.Ground[pointIndex - 1]) / (2f * SnowState.CELL);
                    m_BendZ[pointIndex] = slopeZ - (analysis.Ground[pointIndex + pointsPerSide] - analysis.Ground[pointIndex - pointsPerSide]) / (2f * SnowState.CELL);
                }
        }

        // The shading normal's x and z (over ny) with the terrain's creases taken out.
        private void Shade(int pointIndex, float normalY, ref float normalX, ref float normalZ)
        {
            if (!m_OnTerrain[pointIndex]) return;
            var ground = m_Analysis.Ground;
            // The snow's own relief, apart from the ground under it.
            float reliefX = normalX + ground[pointIndex + 1] - ground[pointIndex - 1], reliefZ = normalZ + ground[pointIndex + m_PointsPerSide] - ground[pointIndex - m_PointsPerSide];
            float steep = (reliefX * reliefX + reliefZ * reliefZ) / (normalY * normalY);
            float flat = 1f - SnowMath.Smooth((steep - RELIEF_FROM * RELIEF_FROM) / (RELIEF_FULL * RELIEF_FULL - RELIEF_FROM * RELIEF_FROM));
            float share = 1f - m_Deepness;
            normalX -= (reliefX * flat + m_BendX[pointIndex] * normalY) * share;
            normalZ -= (reliefZ * flat + m_BendZ[pointIndex] * normalY) * share;
        }

        // The terrain's bend at any point of the chunk, for meshes laid over it (trails).
        public bool BendAt(float x, float z, out float bendX, out float bendZ)
        {
            bendX = bendZ = 0f;
            float gridX = x / SnowState.CELL - m_Analysis.FirstColumn, gridZ = z / SnowState.CELL - m_Analysis.FirstRow;
            int column = (int)Math.Floor(gridX), row = (int)Math.Floor(gridZ);
            if (column < 0 || row < 0 || column >= m_PointsPerSide - 1 || row >= m_PointsPerSide - 1) return false;
            EnsureBend();
            int pointIndex = row * m_PointsPerSide + column;
            float fractionX = gridX - column, fractionZ = gridZ - row, share = 1f - m_Deepness;
            bendX = ((m_BendX[pointIndex] * (1f - fractionX) + m_BendX[pointIndex + 1] * fractionX) * (1f - fractionZ) + (m_BendX[pointIndex + m_PointsPerSide] * (1f - fractionX) + m_BendX[pointIndex + m_PointsPerSide + 1] * fractionX) * fractionZ) * share;
            bendZ = ((m_BendZ[pointIndex] * (1f - fractionX) + m_BendZ[pointIndex + 1] * fractionX) * (1f - fractionZ) + (m_BendZ[pointIndex + m_PointsPerSide] * (1f - fractionX) + m_BendZ[pointIndex + m_PointsPerSide + 1] * fractionX) * fractionZ) * share;
            return true;
        }

        private static float[] s_Keep, s_Even;
        private const int MARK_CHECKS = 20;
        private static int s_Checked;

        // What the player did to the snow here (trail, berm, dug pit), against the fallen snow.
        private float RawMark(int pointIndex, float fallen)
        {
            var analysis = m_Analysis;
            int column = pointIndex % m_PointsPerSide, row = pointIndex / m_PointsPerSide;
            float ripple = Ripple(analysis.FirstColumn + column, analysis.FirstRow + row) * (1f + analysis.Drift[pointIndex]);
            float lay = Math.Min(fallen, analysis.Cap[pointIndex]) * analysis.Taper[pointIndex];
            float now = Math.Min(ModServices.SnowState.Depth(analysis.FirstColumn + column, analysis.FirstRow + row), analysis.Cap[pointIndex]) * analysis.Taper[pointIndex];
            return (now - lay) * ripple;
        }

        // The smoothed mark over a window, the same sums the whole-grid passes make (one across, one along).
        private static float[] s_Raw, s_Across;
        private void BlurMarkWindow(float fallen, int firstColumn, int firstRow, int lastColumn, int lastRow)
        {
            int pointsPerSide = m_PointsPerSide;
            if (s_Raw == null || s_Raw.Length < pointsPerSide * pointsPerSide) { s_Raw = new float[pointsPerSide * pointsPerSide]; s_Across = new float[pointsPerSide * pointsPerSide]; }
            int rawFirstColumn = Math.Max(0, firstColumn - 1), rawLastColumn = Math.Min(pointsPerSide - 1, lastColumn + 1), rawFirstRow = Math.Max(0, firstRow - 1), rawLastRow = Math.Min(pointsPerSide - 1, lastRow + 1);
            for (int row = rawFirstRow; row <= rawLastRow; row++)
                for (int column = rawFirstColumn; column <= rawLastColumn; column++)
                {
                    int pointIndex = row * pointsPerSide + column;
                    s_Raw[pointIndex] = Valid(pointIndex) ? RawMark(pointIndex, fallen) : 0f;
                }
            for (int row = rawFirstRow; row <= rawLastRow; row++)
                for (int column = firstColumn; column <= lastColumn; column++)
                    s_Across[row * pointsPerSide + column] = BlurAt(s_Raw, row * pointsPerSide + column, 1, column > 0, column < pointsPerSide - 1);
            for (int row = firstRow; row <= lastRow; row++)
                for (int column = firstColumn; column <= lastColumn; column++)
                    m_Mark[row * pointsPerSide + column] = BlurAt(s_Across, row * pointsPerSide + column, pointsPerSide, row > 0, row < pointsPerSide - 1);
        }

        // One point of a Blur pass.
        private float BlurAt(float[] values, int pointIndex, int step, bool hasPrevious, bool hasNext)
        {
            if (m_AllValid == 1)
            {
                if (!hasPrevious) return (2f * values[pointIndex] + values[pointIndex + step]) / 3f;
                if (!hasNext) return (2f * values[pointIndex] + values[pointIndex - step]) / 3f;
                return (2f * values[pointIndex] + values[pointIndex - step] + values[pointIndex + step]) * 0.25f;
            }
            if (!Valid(pointIndex)) return 0f;
            float sum = 2f * values[pointIndex], weight = 2f;
            if (hasPrevious && Valid(pointIndex - step)) { sum += values[pointIndex - step]; weight += 1f; }
            if (hasNext && Valid(pointIndex + step)) { sum += values[pointIndex + step]; weight += 1f; }
            return sum / weight;
        }

        // Taken into the ring: the trail patches and decks over it read it again.
        public void Announce()
        {
            int apron = SnowGround.APRON, quads = m_InnerSide - 1;
            float minX = (m_Analysis.FirstColumn + apron) * SnowState.CELL, minZ = (m_Analysis.FirstRow + apron) * SnowState.CELL;
            float maxX = (m_Analysis.FirstColumn + apron + quads) * SnowState.CELL, maxZ = (m_Analysis.FirstRow + apron + quads) * SnowState.CELL;
            ModServices.SnowFine.SurfaceChanged(ChunkX, ChunkZ, minX, minZ, maxX, maxZ);
            ModServices.SnowDeck.GroundChanged(CenterX, CenterZ, SnowState.BLOCK * SnowState.CELL * 0.5f);
        }

        // A world cell's snow was changed: the chunk is redrawn about it.
        public void DirtyCell(int column, int row)
        {
            int localColumn = Math.Max(0, Math.Min(m_PointsPerSide - 1, column - m_Analysis.FirstColumn)), localRow = Math.Max(0, Math.Min(m_PointsPerSide - 1, row - m_Analysis.FirstRow));
            if (localColumn < m_DirtyMinColumn) m_DirtyMinColumn = localColumn; if (localColumn > m_DirtyMaxColumn) m_DirtyMaxColumn = localColumn;
            if (localRow < m_DirtyMinRow) m_DirtyMinRow = localRow; if (localRow > m_DirtyMaxRow) m_DirtyMaxRow = localRow;
            m_Dirty = true;
        }

        // Debugging: the last redraw against one of the whole grid. Largest difference in points, normals, depth.
        internal string CompareWithWhole()
        {
            var vertices = (Vector3[])m_Vertices.Clone(); var normals = (Vector3[])m_Normals.Clone(); var shown = (float[])m_Shown.Clone();
            float baseFallen = m_BaseFallen, now = ModServices.SnowState.Fallen();
            Dirty = true;
            Rebuild();
            float pointDifference = 0f, normalDifference = 0f, depthDifference = 0f;
            for (int pointIndex = 0; pointIndex < vertices.Length && pointIndex < m_Vertices.Length; pointIndex++) { pointDifference = Math.Max(pointDifference, (vertices[pointIndex] - m_Vertices[pointIndex]).magnitude); normalDifference = Math.Max(normalDifference, (normals[pointIndex] - m_Normals[pointIndex]).magnitude); }
            for (int pointIndex = 0; pointIndex < shown.Length; pointIndex++) depthDifference = Math.Max(depthDifference, Math.Abs(shown[pointIndex] - m_Shown[pointIndex]));
            return $"chunk {ChunkX},{ChunkZ}: points {pointDifference:G3} m, normals {normalDifference:G3}, depth {depthDifference:G3} m (fallen then {baseFallen:F4}, now {now:F4})";
        }

        private const float LEAST_OPEN_SNOW = 0.03f;
        private void Ceiling()
        {
            int pointsPerSide = m_PointsPerSide;
            float minX = m_Analysis.FirstColumn * SnowState.CELL, minZ = m_Analysis.FirstRow * SnowState.CELL, span = (pointsPerSide - 1) * SnowState.CELL;
            if (!ModServices.SnowDeck.Overlaps(minX, minZ, minX + span, minZ + span)) { m_Ceiling = null; return; }
            if (m_Ceiling == null) m_Ceiling = new float[pointsPerSide * pointsPerSide];
            for (int pointIndex = 0; pointIndex < m_Ceiling.Length; pointIndex++)
            {
                // The surface here with no deck about (Height's own sum), which the deck's collar is measured from.
                float open = !Valid(pointIndex) || m_Shown[pointIndex] <= LEAST_OPEN_SNOW ? float.NaN
                    : m_Analysis.Ground[pointIndex] + m_Shown[pointIndex] - SINK - TUCK * (1f - SnowMath.Smooth(m_Shown[pointIndex] / TUCK_DEPTH));
                m_Ceiling[pointIndex] = ModServices.SnowDeck.CeilingAt((m_Analysis.FirstColumn + pointIndex % pointsPerSide) * SnowState.CELL, (m_Analysis.FirstRow + pointIndex / pointsPerSide) * SnowState.CELL, open);
            }
        }

        public bool OpenNormalAt(float x, float z, out Vector3 normal)
        {
            float[] held = m_Ceiling;
            m_Ceiling = null;
            bool found = NormalAt(x, z, out normal);
            m_Ceiling = held;
            return found;
        }

        // The snow's surface as it would lie with no deck over it: what a deck's snow runs out into.
        public bool OpenSurfaceAt(float x, float z, out float surface, out float ground)
        {
            float[] held = m_Ceiling;
            m_Ceiling = null;
            bool found = SurfaceAt(x, z, out surface, out ground);
            m_Ceiling = held;
            return found;
        }

        // Where the snow thins out (steep slopes, edges) the mesh tucks well into the ground: 3 cm under it,
        // its triangles poked out over curved terrain as thin bright slivers and a sawtooth edge.
        private float Height(int pointIndex)
        {
            float open = m_Analysis.Ground[pointIndex] + m_Shown[pointIndex] - SINK - TUCK * (1f - SnowMath.Smooth(m_Shown[pointIndex] / TUCK_DEPTH));
            return m_Ceiling != null && m_Ceiling[pointIndex] < open ? m_Ceiling[pointIndex] : open;
        }

        private void Blur(ref float[] values, int step)
        {
            int pointsPerSide = m_PointsPerSide;
            if (m_AllValid == 0)
            {
                m_AllValid = 1;
                for (int pointIndex = 0; pointIndex < m_Analysis.Ground.Length; pointIndex++) if (!Valid(pointIndex)) { m_AllValid = 2; break; }
            }
            if (m_AllValid == 1)
            {
                // The same sums with nothing to ask point by point (most chunks): this runs 38 times a redraw.
                float[] target = m_Scratch;
                if (step == 1)
                    for (int row = 0; row < values.Length; row += pointsPerSide)
                    {
                        int last = row + pointsPerSide - 1;
                        target[row] = (2f * values[row] + values[row + 1]) / 3f;
                        for (int pointIndex = row + 1; pointIndex < last; pointIndex++) target[pointIndex] = (2f * values[pointIndex] + values[pointIndex - 1] + values[pointIndex + 1]) * 0.25f;
                        target[last] = (2f * values[last] + values[last - 1]) / 3f;
                    }
                else
                {
                    int end = values.Length - pointsPerSide;
                    for (int pointIndex = 0; pointIndex < pointsPerSide; pointIndex++) target[pointIndex] = (2f * values[pointIndex] + values[pointIndex + pointsPerSide]) / 3f;
                    for (int pointIndex = pointsPerSide; pointIndex < end; pointIndex++) target[pointIndex] = (2f * values[pointIndex] + values[pointIndex - pointsPerSide] + values[pointIndex + pointsPerSide]) * 0.25f;
                    for (int pointIndex = end; pointIndex < values.Length; pointIndex++) target[pointIndex] = (2f * values[pointIndex] + values[pointIndex - pointsPerSide]) / 3f;
                }
                m_Scratch = values; values = target;
                return;
            }
            for (int pointIndex = 0; pointIndex < values.Length; pointIndex++)
            {
                if (!Valid(pointIndex)) { m_Scratch[pointIndex] = 0f; continue; }
                int column = pointIndex % pointsPerSide, row = pointIndex / pointsPerSide;
                bool hasPrevious = step == 1 ? column > 0 : row > 0, hasNext = step == 1 ? column < pointsPerSide - 1 : row < pointsPerSide - 1;
                float sum = 2f * values[pointIndex], weight = 2f;
                if (hasPrevious && Valid(pointIndex - step)) { sum += values[pointIndex - step]; weight += 1f; }
                if (hasNext && Valid(pointIndex + step)) { sum += values[pointIndex + step]; weight += 1f; }
                m_Scratch[pointIndex] = sum / weight;
            }
            float[] swap = values; values = m_Scratch; m_Scratch = swap;
        }

        public void Destroy()
        {
            if (m_Object != null) UnityEngine.Object.Destroy(m_Object);
            if (m_Mesh != null) UnityEngine.Object.Destroy(m_Mesh);
            m_Object = null;
        }
    }
}
