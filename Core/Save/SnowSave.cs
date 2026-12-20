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
    internal class SnowSave
    {
        private string m_LoadedName;
        private readonly Dictionary<string, RegionState> m_Regions = new Dictionary<string, RegionState>();
        private static readonly CultureInfo INVARIANT = CultureInfo.InvariantCulture;

        public bool Loaded => m_LoadedName != null;

        // Set once the snow saved is being built behind the loading screen, before the save's clock is back.
        public bool Trusted;

        private const float LEAST_PLAYED_HOURS = 0.05f;
        public bool Ready
        {
            get
            {
                if (string.IsNullOrEmpty(SaveGameSystem.m_CurrentSaveName) || m_LoadedName != SaveGameSystem.m_CurrentSaveName) return false;
                TimeOfDay timeOfDay = GameManager.GetTimeOfDayComponent();
                return timeOfDay != null && (Trusted || timeOfDay.GetHoursPlayedNotPaused() >= LEAST_PLAYED_HOURS);
            }
        }

        public RegionState RegionOf(string scene)
        {
            RegionState region;
            if (!m_Regions.TryGetValue(scene, out region)) m_Regions[scene] = region = NewRegion(scene);
            return region;
        }

        // A region not met yet: in a game just begun it already holds the starting snow.
        private static RegionState NewRegion(string scene)
        {
            var region = new RegionState();
            if (ModServices.SnowSeason.Hours < 24f) region.Level = ModServices.SnowRegionDepth.StartOf(scene);
            return region;
        }

        public Dictionary<string, RegionState> Regions => m_Regions;

        // A region's snow melted away: its trails and dug cells go with it.
        public static void MeltedAway(RegionState region)
        {
            region.Blocks.Clear(); region.Fine.Clear(); region.Items.Clear();
            if (region != ModServices.SnowState.Current) return;
            ModServices.SnowFineState.Version++;
            // What is built stays (out of sight, SnowWorld.Shown): only the trails drawn go.
            ModServices.SnowFine.DropAll();
            ModServices.SnowWorld.TrailsGone();
            MelonLogger.Msg("The snow has melted away.");
        }

        private static string PathOf(string save)
        {
            string mods = Path.GetDirectoryName(typeof(SnowSave).Assembly.Location);
            string folder = Path.Combine(mods, "SeamlessOutdoorsData");
            Directory.CreateDirectory(folder);
            return Path.Combine(folder, save + ".txt");
        }

        public void EnsureLoaded()
        {
            string name = SaveGameSystem.m_CurrentSaveName;
            if (string.IsNullOrEmpty(name) || name == m_LoadedName) return;
            Forget();
            m_LoadedName = name;
            // The game names a new game after one deleted: what was kept under that name is another game's snow.
            if (NewGame) { NewGame = false; Remove(name, "a new game"); return; }
            try
            {
                string path = PathOf(name);
                if (!File.Exists(path)) return;
                string[] lines = File.ReadAllLines(path);
                // Older files (a start depth instead of snow from the weather) start over.
                if (lines.Length == 0 || lines[0] != "v4") return;
                RegionState region = null;
                // Older files kept one snow for the whole game: each region starts from it, up to its own depth.
                float oneLevel = -1f, oneMelt = 0f;
                var own = new HashSet<RegionState>();
                CellBlock block = null;
                FineBlock fine = null;
                foreach (string line in lines)
                {
                    string[] words = line.Split(' ');
                    if (words[0] == "hours") ModServices.SnowClock.Hours = ParseNumber(words[1]);
                    else if (words[0] == "played") ModServices.SnowSeason.Set(ParseNumber(words[1]));
                    else if (words[0] == "melt") oneMelt = ParseNumber(words[1]);
                    else if (words[0] == "level") oneLevel = ParseNumber(words[1]);
                    else if (words[0] == "rl" && region != null) { region.Level = ParseNumber(words[1]); region.Melt = ParseNumber(words[2]); own.Add(region); }
                    else if (words[0] == "region") { region = new RegionState(); m_Regions[words[1]] = region; block = null; fine = null; }
                    else if (words[0] == "i" && region != null) region.Items[words[1]] = float.Parse(words[2], INVARIANT);
                    else if (words[0] == "fb" && region != null)
                    {
                        block = null;
                        fine = new FineBlock();
                        region.Fine[SnowMath.Key(int.Parse(words[1], INVARIANT), int.Parse(words[2], INVARIANT))] = fine;
                    }
                    else if (words[0] == "f" && fine != null)
                    {
                        int cellIndex = int.Parse(words[1], INVARIANT);
                        if (cellIndex >= 0 && cellIndex < fine.Removed.Length) { fine.Removed[cellIndex] = ParseNumber(words[2]); fine.Stamp[cellIndex] = ParseNumber(words[3]); }
                    }
                    else if (words[0] == "b" && region != null)
                    {
                        fine = null;
                        block = new CellBlock(ParseNumber(words[3]), ParseNumber(words[4]), ParseNumber(words[5]));
                        region.Blocks[SnowMath.Key(int.Parse(words[1], INVARIANT), int.Parse(words[2], INVARIANT))] = block;
                    }
                    else if (words[0] == "c" && block != null)
                    {
                        int cellIndex = int.Parse(words[1], INVARIANT);
                        if (cellIndex >= 0 && cellIndex < block.Base.Length) { block.Base[cellIndex] = ParseNumber(words[2]); block.Stamp[cellIndex] = ParseNumber(words[3]); block.MeltStamp[cellIndex] = ParseNumber(words[4]); }
                    }
                }
                if (oneLevel >= 0f)
                {
                    foreach (string scene in ModServices.SnowRegionDepth.Scenes) RegionOf(scene);
                    foreach (var pair in m_Regions)
                        if (!own.Contains(pair.Value)) { pair.Value.Level = Math.Min(oneLevel, ModServices.SnowRegionDepth.MaxOf(pair.Key)); pair.Value.Melt = oneMelt; }
                }
                MelonLogger.Msg($"Loaded snow for '{name}': {m_Regions.Count} region(s).");
            }
            catch (Exception exception) { MelonLogger.Warning("Snow file unreadable, starting fresh: " + exception.Message); m_Regions.Clear(); }
        }

        // The next game read is one just begun.
        public bool NewGame;

        // The snow of a game that is gone is of no use: removed.
        public static void Remove(string save, string why)
        {
            try
            {
                if (string.IsNullOrEmpty(save)) return;
                string path = PathOf(save);
                if (!File.Exists(path)) return;
                File.Delete(path);
                MelonLogger.Msg($"Snow kept under '{save}' removed: {why}.");
            }
            catch (Exception exception) { MelonLogger.Warning("Old snow file not removed: " + exception.Message); }
        }

        public void Forget()
        {
            ModServices.SnowWorld.DropAll();
            ModServices.SnowState.Leave();
            m_Regions.Clear();
            ModServices.SnowClock.Reset();
            ModServices.SnowSeason.Set(0f);
            m_LoadedName = null;
            Trusted = false;
        }

        private readonly object m_WriteLock = new object();
        private int m_WriteTicket;

        public void Write(string name)
        {
            if (string.IsNullOrEmpty(name) || name != m_LoadedName) return;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            string hours = ModServices.SnowClock.Hours.ToString("R", INVARIANT), played = ModServices.SnowSeason.Hours.ToString("R", INVARIANT);
            var regions = new List<WriteRegion>(m_Regions.Count);
            foreach (var entry in m_Regions)
            {
                WriteRegion copy = new WriteRegion { Name = entry.Key, Level = entry.Value.Level.ToString("R", INVARIANT), Melt = entry.Value.Melt.ToString("R", INVARIANT) };
                foreach (var pair in entry.Value.Items) copy.Items.Add(pair);
                foreach (var pair in entry.Value.Blocks)
                {
                    CellBlock block = pair.Value;
                    copy.Blocks.Add(new WriteBlock { Key = pair.Key, Base0 = block.Base0, Stamp0 = block.Stamp0, Melt0 = block.Melt0,
                                                     Base = (float[])block.Base.Clone(), Stamp = (float[])block.Stamp.Clone(), MeltStamp = (float[])block.MeltStamp.Clone() });
                }
                foreach (var pair in entry.Value.Fine)
                    copy.Fine.Add(new WriteFine { Key = pair.Key, Removed = (float[])pair.Value.Removed.Clone(), Stamp = (float[])pair.Value.Stamp.Clone() });
                regions.Add(copy);
            }
            string path = PathOf(name);
            int ticket = ++m_WriteTicket;
            var worker = new System.Threading.Thread(() =>
            {
                try
                {
                    lock (m_WriteLock)
                    {
                        // A newer save is waiting behind this one: it writes the later state.
                        if (ticket != m_WriteTicket) return;
                        File.WriteAllText(path + ".tmp", Format(hours, played, regions));
                        if (File.Exists(path)) File.Replace(path + ".tmp", path, null); else File.Move(path + ".tmp", path);
                    }
                }
                catch (Exception exception) { MelonLogger.Warning("Snow file not written: " + exception.Message); }
            }) { IsBackground = false, Name = "SeamlessOutdoors save" };
            worker.Start();
            if (watch.ElapsedMilliseconds >= 5) MelonLogger.Msg($"[save] snow copied for writing in {watch.ElapsedMilliseconds} ms.");
        }

        private static string Format(string hours, string played, List<WriteRegion> regions)
        {
            var builder = new StringBuilder("v4\n");
            builder.Append("hours ").Append(hours).Append('\n');
            builder.Append("played ").Append(played).Append('\n');
            foreach (WriteRegion region in regions)
            {
                builder.Append("region ").Append(region.Name).Append('\n');
                builder.Append("rl ").Append(region.Level).Append(' ').Append(region.Melt).Append('\n');
                foreach (var pair in region.Items) builder.Append("i ").Append(pair.Key).Append(' ').Append(pair.Value.ToString("0.###", INVARIANT)).Append('\n');
                foreach (WriteBlock block in region.Blocks)
                {
                    int blockX = (int)(block.Key >> 32), blockZ = (int)(uint)block.Key;
                    builder.Append("b ").Append(blockX).Append(' ').Append(blockZ).Append(' ').Append(block.Base0.ToString("R", INVARIANT)).Append(' ')
                      .Append(block.Stamp0.ToString("R", INVARIANT)).Append(' ').Append(block.Melt0.ToString("R", INVARIANT)).Append('\n');
                    // Only cells packed or dug since the block began.
                    for (int cellIndex = 0; cellIndex < block.Base.Length; cellIndex++)
                        if (block.Base[cellIndex] != block.Base0 || block.Stamp[cellIndex] != block.Stamp0 || block.MeltStamp[cellIndex] != block.Melt0)
                            builder.Append("c ").Append(cellIndex).Append(' ').Append(block.Base[cellIndex].ToString("0.###", INVARIANT)).Append(' ').Append(block.Stamp[cellIndex].ToString("R", INVARIANT))
                              .Append(' ').Append(block.MeltStamp[cellIndex].ToString("R", INVARIANT)).Append('\n');
                }
                foreach (WriteFine block in region.Fine)
                {
                    int blockX = (int)(block.Key >> 32), blockZ = (int)(uint)block.Key;
                    builder.Append("fb ").Append(blockX).Append(' ').Append(blockZ).Append('\n');
                    for (int cellIndex = 0; cellIndex < block.Removed.Length; cellIndex++)
                        if (block.Removed[cellIndex] != 0f)
                            builder.Append("f ").Append(cellIndex).Append(' ').Append(block.Removed[cellIndex].ToString("0.###", INVARIANT)).Append(' ').Append(block.Stamp[cellIndex].ToString("0.##", INVARIANT)).Append('\n');
                }
            }
            return builder.ToString();
        }

        private static float ParseNumber(string text) => float.Parse(text, NumberStyles.Float, INVARIANT);
    }
}
