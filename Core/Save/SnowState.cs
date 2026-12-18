using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace SeamlessOutdoors
{
    // Snow depth per world cell of the current region: the fallen snow (SnowClock.Level), or for a cell
    // packed or dug, its depth then plus the snowfall since, less the melt since.
    internal class SnowState
    {
        public const int BLOCK = 64;
        // 12.5 cm: fine enough for a boot print (about 30 x 12 cm) to read as one, not as a round pit.
        public const float CELL = 0.125f;

        private RegionState m_Region;
        public RegionState Current => m_Region;

        public void Enter(RegionState region) { m_Region = region; ModServices.SnowFineState.Enter(region); }
        public void Leave() { m_Region = null; ModServices.SnowFineState.Leave(); }

        public static int Cell(float worldCoordinate) => (int)Math.Floor(worldCoordinate / CELL + 0.5f);

        public float Depth(int column, int row)
        {
            if (m_Region == null) return 0f;
            CellBlock block;
            if (!m_Region.Blocks.TryGetValue(SnowMath.Key(SnowMath.FloorDiv(column, BLOCK), SnowMath.FloorDiv(row, BLOCK)), out block)) return Fallen();
            int cellIndex = (row - SnowMath.FloorDiv(row, BLOCK) * BLOCK) * BLOCK + (column - SnowMath.FloorDiv(column, BLOCK) * BLOCK);
            float melt = ModServices.SnowClock.Melt - block.MeltStamp[cellIndex];
            float depth = block.Base[cellIndex] + Math.Max(0f, ModServices.SnowClock.Hours - block.Stamp[cellIndex]) * SeamlessOutdoorsMod.DepthPerSnowHour.Value - melt;
            // Never above the fallen snow, except snow heaped beside a trail: new snow does not add to it, the sun takes it down.
            return Math.Max(0f, Math.Min(ModServices.SnowRegionDepth.Max, Math.Min(depth, Math.Max(ModServices.SnowClock.Level, block.Base[cellIndex] - melt))));
        }

        // Whether the player has changed the snow anywhere in this box of cells (a block of cells exists under any part of it).
        // Where none has, Depth is the fallen snow's everywhere in it.
        public bool AnyBlockIn(int firstColumn, int firstRow, int lastColumn, int lastRow)
        {
            if (m_Region == null) return false;
            int lastBlockX = SnowMath.FloorDiv(lastColumn, BLOCK), lastBlockZ = SnowMath.FloorDiv(lastRow, BLOCK);
            for (int blockZ = SnowMath.FloorDiv(firstRow, BLOCK); blockZ <= lastBlockZ; blockZ++)
                for (int blockX = SnowMath.FloorDiv(firstColumn, BLOCK); blockX <= lastBlockX; blockX++)
                    if (m_Region.Blocks.ContainsKey(SnowMath.Key(blockX, blockZ))) return true;
            return false;
        }

        public void Set(int column, int row, float depth, float hours)
        {
            if (m_Region == null) return;
            int blockX = SnowMath.FloorDiv(column, BLOCK), blockZ = SnowMath.FloorDiv(row, BLOCK);
            long key = SnowMath.Key(blockX, blockZ);
            CellBlock block;
            if (!m_Region.Blocks.TryGetValue(key, out block))
            {
                block = new CellBlock(ModServices.SnowClock.Level, ModServices.SnowClock.Hours, ModServices.SnowClock.Melt);
                m_Region.Blocks[key] = block;
            }
            int cellIndex = (row - blockZ * BLOCK) * BLOCK + (column - blockX * BLOCK);
            block.Base[cellIndex] = depth;
            block.Stamp[cellIndex] = hours;
            block.MeltStamp[cellIndex] = ModServices.SnowClock.Melt;
        }

        // The fallen snow, on open ground and tops alike.
        public float Fallen() => m_Region == null ? 0f : Math.Min(ModServices.SnowClock.Level, ModServices.SnowRegionDepth.Max);
    }
}
