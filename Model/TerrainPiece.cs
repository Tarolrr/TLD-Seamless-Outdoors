using Il2Cpp;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessOutdoors
{
    // Heightmap points are read from the game once each and kept,
    // which is much cheaper than SampleHeight per cell.
    internal struct TerrainPiece
    {
        public Terrain Terrain;
        public TerrainData Data;
        public float MinX, MinZ, MaxX, MaxZ, BaseHeight;
        public int Resolution;
        public float[] Points;      // NaN: not asked yet
        public int HoleResolution;
        public Dictionary<int, bool> Holes;     // asked of the game once each, as the heights

        // The terrain is cut open here (a cave mouth), so no snow is laid despite its heights.
        public bool Open(float x, float z)
        {
            if (HoleResolution <= 0) return false;
            int column = Math.Max(0, Math.Min((int)((x - MinX) / (MaxX - MinX) * HoleResolution), HoleResolution - 1));
            int row = Math.Max(0, Math.Min((int)((z - MinZ) / (MaxZ - MinZ) * HoleResolution), HoleResolution - 1));
            int sampleIndex = row * HoleResolution + column;
            bool open;
            if (!Holes.TryGetValue(sampleIndex, out open))
            {
                long probe = SnowProfiler.Start();
                Holes[sampleIndex] = open = Data.IsHole(column, row);
                SnowProfiler.Interop(7, probe);
            }
            return open;
        }

        private float Point(int column, int row)
        {
            int sampleIndex = row * Resolution + column;
            float height = Points[sampleIndex];
            if (float.IsNaN(height))
            {
                long probe = SnowProfiler.Start();
                Points[sampleIndex] = height = Data.GetHeight(column, row);
                SnowProfiler.Interop(5, probe);
            }
            return height;
        }

        // Same result as SampleHeight: each heightmap square is two triangles split from (0,0) to (1,1).
        public float Height(float x, float z)
        {
            float gridX = (x - MinX) / (MaxX - MinX) * (Resolution - 1), gridZ = (z - MinZ) / (MaxZ - MinZ) * (Resolution - 1);
            int column = Math.Max(0, Math.Min((int)gridX, Resolution - 2)), row = Math.Max(0, Math.Min((int)gridZ, Resolution - 2));
            float fractionX = gridX - column, fractionZ = gridZ - row;
            float nearHeight = Point(column, row), farHeight = Point(column + 1, row + 1);
            if (fractionX >= fractionZ) { float rightHeight = Point(column + 1, row); return nearHeight + fractionX * (rightHeight - nearHeight) + fractionZ * (farHeight - rightHeight); }
            float aboveHeight = Point(column, row + 1);
            return nearHeight + fractionX * (farHeight - aboveHeight) + fractionZ * (aboveHeight - nearHeight);
        }

        // The slope as the game shades its ground: taken at the heightmap's points and blended across each
        // square, so the two triangles of a square and their neighbours show no crease.
        public void Slope(float x, float z, out float slopeX, out float slopeZ)
        {
            float gridX = (x - MinX) / (MaxX - MinX) * (Resolution - 1), gridZ = (z - MinZ) / (MaxZ - MinZ) * (Resolution - 1);
            int column = Math.Max(0, Math.Min((int)gridX, Resolution - 2)), row = Math.Max(0, Math.Min((int)gridZ, Resolution - 2));
            float fractionX = gridX - column, fractionZ = gridZ - row;
            slopeX = slopeZ = 0f;
            for (int corner = 0; corner < 4; corner++)
            {
                int cornerColumn = column + (corner & 1), cornerRow = row + (corner >> 1);
                float share = ((corner & 1) != 0 ? fractionX : 1f - fractionX) * ((corner >> 1) != 0 ? fractionZ : 1f - fractionZ);
                int left = Math.Max(0, cornerColumn - 1), right = Math.Min(Resolution - 1, cornerColumn + 1);
                int down = Math.Max(0, cornerRow - 1), above = Math.Min(Resolution - 1, cornerRow + 1);
                slopeX += share * (Point(right, cornerRow) - Point(left, cornerRow)) / ((right - left) * (MaxX - MinX) / (Resolution - 1));
                slopeZ += share * (Point(cornerColumn, above) - Point(cornerColumn, down)) / ((above - down) * (MaxZ - MinZ) / (Resolution - 1));
            }
        }
    }
}
