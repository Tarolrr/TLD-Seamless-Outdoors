using Il2Cpp;
using MelonLoader;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace SeamlessOutdoors
{
    // Region-wide snow: detailed 16 m chunks around the player (trails, digging, roofs), SnowFar beyond them.
    internal class SnowWorld
    {
        // Later passes widen it into a packed channel with steep walls.
        private const float CHANNEL_HALF = 0.45f, CHANNEL_WALL = 0.12f;
        // Snow shoved aside heaps in a broken bank beside the trail: width past the wall, height (first pass / channel).
        private const float BERM_WIDTH = 0.4f, BERM_HEIGHT_PATH = 0.06f, BERM_HEIGHT_CHANNEL = 0.14f;
        // Ahead of the feet, inside the trail's width: where breaking new snow (and the slowdown) is measured.
        private const float AHEAD_NEAR = 0.3f, AHEAD_FAR = 0.85f, AHEAD_HALF = 0.25f;
        // Chunks this far beyond the core overlap the far layer, which hides the seam between the two.
        private const float CORE_MARGIN = 16f, UNLOAD_EXTRA = 24f;
        // Per-frame budgets: chunks by the player (only spent when one is missing or dirty), redrawing the rest,
        // building the rest. Urgent chunks lie within URGENT_M of the player or of a point AHEAD_M along the walk.
        private const double URGENT_BUDGET_MS = 8.0, REDRAW_BUDGET_MS = 1.5, BUILD_BUDGET_MS = 2.5;
        private const float URGENT_METRES = 14f, AHEAD_METRES = 8f;
        // Just into a region (a load, or back out of a house) everything is built from nothing: for these seconds it
        // gets several times the time per frame, so it is up at once rather than seen coming in piece by piece.
        private const float WARM_SECONDS = 10f;
        private const double WARM_GAIN = 2.0;
        private float m_WarmUntil;
        public bool Warming => Time.realtimeSinceStartup < m_WarmUntil;
        // Behind the game's loading screen: everything is built at once, with no budgets or waiting (Prime).
        public bool Priming { get; private set; }
        private const double PRIME_LIMIT_SECONDS = 45.0;
        private const int PRIME_PASSES = 4, PRIME_PASSES_MOST = 40;
        private const double UNLIMITED_MS = 100000.0;

        // Called as the loading screen is about to go: the screen stands until the snow round the player is whole.
        public void Prime()
        {
            ModServices.SnowClock.TickNow();
            var watch = Stopwatch.StartNew();
            int passes = 0;
            Priming = true;
            try
            {
                do
                {
                    Update();
                    passes++;
                    if (m_Scene == null) return;
                }
                // A few passes whatever is pending: one thing's result is the next one's input (decks over chunks,
                // object snow shown, then shaped).
                while ((passes < PRIME_PASSES || Pending()) && passes < PRIME_PASSES_MOST && watch.Elapsed.TotalSeconds < PRIME_LIMIT_SECONDS);
            }
            finally { Priming = false; }
            var warm = Stopwatch.StartNew();
            WarmUp();
            double warmMs = warm.Elapsed.TotalMilliseconds;
            Vector3 position = GameManager.GetPlayerTransform().position;
            MelonLogger.Msg($"Snow built behind the loading screen: {watch.Elapsed.TotalSeconds:F1} s, {passes} passes, round {position.x:F0},{position.z:F0}, {m_Chunks.Count} chunks{(Pending() ? ", some left" : "")}; drawn once in {warmMs:F0} ms.");
        }

        // Draws all our snow once behind the loading screen, so shaders and meshes are ready,
        // then restores what was switched off.
        private void WarmUp()
        {
            try
            {
                Camera viewCamera = GameManager.GetMainCamera();
                if (viewCamera == null) return;
                var switched = new List<Renderer>();
                foreach (var renderer in m_Drawn)
                    if (renderer != null && !renderer.enabled) { renderer.enabled = true; switched.Add(renderer); }
                var caps = ModServices.SnowCaps.AllOn();
                viewCamera.Render();
                foreach (var renderer in switched) renderer.enabled = false;
                SnowCaps.BackOff(caps);
            }
            catch (Exception exception) { MelonLogger.Warning("Snow not drawn ahead: " + exception.Message); }
        }

        private bool NearPending()
        {
            if (m_Missing.Count > 0 || m_Job != null || m_Making != null || m_Parked.Count > 0) return true;
            foreach (var chunk in m_Chunks.Values) if (chunk.Dirty && !chunk.Dead) return true;
            return false;
        }

        private bool Pending() => NearPending() || ModServices.SnowFine.Pending || ModServices.SnowFar.Pending || ModServices.SnowVanilla.Pending;
        // New or melted snow is redrawn once it changes the depth this much (m).
        private const float REDRAW_DEPTH = 0.01f;

        // Every outdoor region and passage by its scene's name (the dam, mine and cave passages are indoors).
        private readonly HashSet<string> m_Scenes = new HashSet<string>
        {
            "LakeRegion", "RuralRegion", "CoastalRegion", "WhalingStationRegion", "MarshRegion", "TracksRegion",
            "MountainTownRegion", "CrashMountainRegion", "AshCanyonRegion", "RiverValleyRegion", "BlackrockRegion",
            "CanneryRegion", "MountainPassRegion", "AirfieldRegion", "MiningRegion", "HubRegion",
            "RavineTransitionZone", "CanyonRoadTransitionZone", "BlackrockTransitionZone", "DamRiverTransitionZoneB",
            "HighwayTransitionZone", "LongRailTransitionZone", "BlackrockPrisonSurvivalZone",
        };
        // A snowy region's own scene or one of its parts (LakeRegion_SANDBOX and the like).
        public bool Snowy(string sceneName)
        {
            foreach (string region in m_Scenes)
                if (sceneName.StartsWith(region, StringComparison.Ordinal)) return true;
            return false;
        }

        internal readonly Dictionary<long, SnowChunk> m_Chunks = new Dictionary<long, SnowChunk>();
        private readonly HashSet<long> m_Bermed = new HashSet<long>();
        private string m_Scene;
        private int m_Mask;
        private float m_ShownAdded = -1f, m_ShownMelt = -1f, m_ScanAt, m_TerrainCheckAt;
        private float m_ShownLying;
        // Far chunks set aside half analysed while an urgent one was built; picked up again where they stopped.
        private readonly Dictionary<long, IEnumerator<ChunkGround>> m_Parked = new Dictionary<long, IEnumerator<ChunkGround>>();
        private int m_RingChunkX = int.MinValue, m_RingChunkZ = int.MinValue;
        private readonly List<long> m_Missing = new List<long>();
        private IEnumerator<ChunkGround> m_Job;
        private long m_JobKey;
        // A chunk being made (SnowChunk.BuildStep), taken into the ring when ready.
        internal SnowChunk m_Making;
        internal long m_MakingKey;
        // A piece of chunk work starts only with this much frame budget left, unless nothing else ran yet.
        private const double PIECE_MS = 5.0;
        internal Vector3 m_LastFeet;
        internal float m_HeadingX, m_HeadingZ, m_StrideLeft, m_BootSide = 1f;
        private float m_ShellsAt;
        private int m_SceneCount, m_ShellLooks;

        private const double CORE_BUDGET_MS = 4.0;
        private readonly Queue<SnowChunk> m_CoreQueue = new Queue<SnowChunk>();

        public float RingX, RingZ;
        public int Mask => m_Mask;
        public int CoreVersion;
        public double BuildMsTotal, RebuildMsTotal; public int BuildCount, RebuildCount, RaysTotal;
        public int Count => m_Chunks.Count;
        internal void ProfileQueues(out int build, out int redraw, out int core)
        {
            // Parked jobs are already represented in m_Missing.
            build = m_Missing.Count + (m_Job != null ? 1 : 0) + (m_Making != null ? 1 : 0);
            redraw = 0;
            foreach (var chunk in m_Chunks.Values) if (chunk.Dirty && !chunk.Dead) redraw++;
            core = m_CoreQueue.Count;
        }
        // The snow is on in the region the player is in.
        public bool Active => m_Scene != null;

        // With no snow on the ground everything is still built (behind the loading screen), only not shown: nothing
        // is left to build in the middle of play once it starts to snow.
        public bool Shown => ModServices.SnowClock.Level >= SHOWN_FROM;
        public const float SHOWN_FROM = 0.005f;
        private readonly List<Renderer> m_Drawn = new List<Renderer>();
        private bool m_DrawnShown;

        public void Register(Renderer renderer)
        {
            renderer.enabled = Shown;
            // Renderers gone with their chunks and tiles are let go now and then.
            if (m_Drawn.Count > 0 && m_Drawn.Count % 512 == 0) m_Drawn.RemoveAll(x => x == null);
            m_Drawn.Add(renderer);
        }

        private void ShowOrHide()
        {
            if (Shown == m_DrawnShown) return;
            m_DrawnShown = Shown;
            for (int index = m_Drawn.Count - 1; index >= 0; index--)
                if (m_Drawn[index] == null) m_Drawn.RemoveAt(index);
                else m_Drawn[index].enabled = m_DrawnShown;
            ModServices.SnowCaps.ShowNow();
        }
        public string Region => m_Scene;

        private float NearRadius => SeamlessOutdoorsMod.NearRadius.Value;
        private const float LEAST_CORE_RADIUS = 16f;
        private float CoreRadius => Math.Max(LEAST_CORE_RADIUS, NearRadius - CORE_MARGIN);

        // Under a detailed chunk the far layer is left out, so trails dug below it never show it through.
        public bool InCore(float x, float z)
        {
            int chunkX = SnowMath.FloorDiv(SnowState.Cell(x), SnowState.BLOCK), chunkZ = SnowMath.FloorDiv(SnowState.Cell(z), SnowState.BLOCK);
            SnowChunk chunk;
            if (!m_Chunks.TryGetValue(SnowMath.Key(chunkX, chunkZ), out chunk) || chunk.Dead) return false;
            return IsCore(chunk);
        }

        public bool IsCore(SnowChunk chunk) => DistanceTo(chunk, RingX, RingZ) <= CoreRadius;

        private const float WADING_FADE_PER_SECOND = 1.2f;
        public void Update()
        {
            string scene = SnowRegion();
            Transform player = GameManager.GetPlayerTransform();
            if (!ModServices.SnowSave.Ready || player == null || string.IsNullOrEmpty(scene) || !m_Scenes.Contains(scene))
            {
                DropAll();
                SeamlessOutdoorsMod.WadingDepth = 0f;
                return;
            }
            if (scene != m_Scene) Enter(scene);
            ShowOrHide();
            if (Time.realtimeSinceStartup >= m_TerrainCheckAt)
            {
                m_TerrainCheckAt = Time.realtimeSinceStartup + 1f;
                var changed = ModServices.GroundTerrains.TerrainChanges();
                if (changed != null)
                    foreach (TerrainPiece piece in changed)
                    {
                        MelonLogger.Msg($"[{scene}] Terrain changed ({piece.MaxX - piece.MinX:F0} x {piece.MaxZ - piece.MinZ:F0} m), the ground snow over it is rebuilt.");
                        RebuildGround(piece.MinX, piece.MinZ, piece.MaxX, piece.MaxZ);
                    }
            }

            int scenes = UnityEngine.SceneManagement.SceneManager.sceneCount;
            if (scenes != m_SceneCount) { m_SceneCount = scenes; m_ShellsAt = Time.realtimeSinceStartup + 3f; m_ShellLooks = 1; }
            if (m_ShellLooks > 0 && Time.realtimeSinceStartup >= m_ShellsAt)
            {
                m_ShellLooks--; m_ShellsAt = Time.realtimeSinceStartup + 4f;
                // A house newly known: the ground's snow is built again.
                bool vehicles = ModServices.SnowVehicles.LookAgain();
                if (ModServices.GroundBuildings.FindShells() || vehicles) RebuildGround(float.MinValue, float.MinValue, float.MaxValue, float.MaxValue);
            }

            var watch = Stopwatch.StartNew();
            Vector3 position = player.position;
            float hours = ModServices.SnowClock.Hours, deltaTime = Time.deltaTime;
            bool indoors = Indoors();

            long profileSection = SnowProfiler.Start();
            // The ring follows the player a chunk at a time.
            int playerChunkX = SnowMath.FloorDiv(SnowState.Cell(position.x), SnowState.BLOCK), playerChunkZ = SnowMath.FloorDiv(SnowState.Cell(position.z), SnowState.BLOCK);
            if (playerChunkX != m_RingChunkX || playerChunkZ != m_RingChunkZ)
            {
                m_RingChunkX = playerChunkX; m_RingChunkZ = playerChunkZ;
                RingX = (playerChunkX * SnowState.BLOCK + SnowState.BLOCK * 0.5f) * SnowState.CELL;
                RingZ = (playerChunkZ * SnowState.BLOCK + SnowState.BLOCK * 0.5f) * SnowState.CELL;
                CoreVersion++;
                m_ScanAt = 0f;
                m_CoreQueue.Clear();
                foreach (var chunk in m_Chunks.Values) if (!chunk.Dead && chunk.CoreStale) m_CoreQueue.Enqueue(chunk);
            }
            // Processes a few a frame when many chunks move into or out of the core.
            var core = Stopwatch.StartNew();
            while (m_CoreQueue.Count > 0 && (Priming || core.Elapsed.TotalMilliseconds < CORE_BUDGET_MS))
            {
                SnowChunk chunk = m_CoreQueue.Dequeue();
                if (!chunk.Dead) chunk.CoreChanged();
            }

            // Indoors (an SI room may stand 80 m over its building) the feet are on a floor, not in the snow.
            // On snowshoes the snow is walked on, not through: not broken, no wading, and the view rides on it.
            bool shoes = SnowGear.WearingSnowshoes();
            float wade = indoors || Priming || shoes ? 0f : ModServices.PlayerSnow.Trample(position, hours);
            if (shoes) { SeamlessOutdoorsMod.WadingDepth = 0f; m_LastFeet = position; }
            if (wade > 0f || (!shoes && !indoors && !Priming)) ModServices.SnowshoePrints.Trodden(position.x, position.z, 0.3f);
            if (!Priming) ModServices.SnowPlatform.Update(shoes, indoors, deltaTime);
            ModServices.SnowshoePrints.Age();
            if (shoes && !indoors && !Priming) ModServices.SnowshoePrints.Update(ModServices.SnowPlatform.Below(position));
            SeamlessOutdoorsMod.WadingDepth = Math.Max(wade, SeamlessOutdoorsMod.WadingDepth - deltaTime * WADING_FADE_PER_SECOND);
            if (!indoors && !Priming) ModServices.SnowHardship.Update(position);
            if (!indoors && !Priming && SnowSettings.AnimalTrails) ModServices.SnowAnimals.Update(position, hours);
            if (!indoors && !Priming && Time.timeScale > 0f && Input.GetKey(SeamlessOutdoorsMod.DigKey.Value)) PlayerSnow.Dig(deltaTime, hours);
            if (!indoors && !Priming && Time.timeScale > 0f && SnowGear.Shovelling() && ModServices.SnowShovel.Down) PlayerSnow.Plough(position, deltaTime * SnowGear.SHOVEL_SPEED, hours);

            SnowProfiler.End(13, profileSection);
            profileSection = SnowProfiler.Start();
            // New or melted snow redraws everything, a few chunks a frame, once the change is large enough to see.
            float added = hours * SeamlessOutdoorsMod.DepthPerSnowHour.Value;
            // The season can change what lies without any snow or melt (its limit, once the save's clock is back).
            float lying = ModServices.SnowState.Fallen();
            if (Math.Abs(added - m_ShownAdded) >= REDRAW_DEPTH || Math.Abs(ModServices.SnowClock.Melt - m_ShownMelt) >= REDRAW_DEPTH
                || Math.Abs(lying - m_ShownLying) >= REDRAW_DEPTH)
            {
                m_ShownAdded = added; m_ShownMelt = ModServices.SnowClock.Melt; m_ShownLying = lying;
                foreach (var chunk in m_Chunks.Values) chunk.Dirty = true;
                if (m_Making != null) m_Making.Dirty = true;
            }

            if (Time.realtimeSinceStartup >= m_ScanAt) { m_ScanAt = Time.realtimeSinceStartup + 0.5f; Scan(position); }

            // Chunks around the player are redrawn and built first, on their own budget.
            // Then the rest of the ring, with separate slices for redraws and building.
            float aheadX = position.x + m_HeadingX * AHEAD_METRES, aheadZ = position.z + m_HeadingZ * AHEAD_METRES;
            double gain = Warming ? WARM_GAIN : 1.0;
            RefreshNearest(position, watch, URGENT_BUDGET_MS, URGENT_METRES);
            StepBuild(URGENT_BUDGET_MS * gain - watch.Elapsed.TotalMilliseconds, position.x, position.z, aheadX, aheadZ, true);
            RefreshNearest(position, Stopwatch.StartNew(), Priming ? UNLIMITED_MS : REDRAW_BUDGET_MS, float.MaxValue);
            StepBuild(Priming ? UNLIMITED_MS : BUILD_BUDGET_MS * gain, position.x, position.z, aheadX, aheadZ, false);
            // Built indoors too: SI's windows show the outside, and snow that fell meanwhile must be there.
            SnowProfiler.End(5, profileSection);
            profileSection = SnowProfiler.Start();
            ModServices.SnowFine.Update(position, true);
            SnowProfiler.End(6, profileSection);
            // Behind the loading screen the far snow waits for the near: its holes are then cut once, not again
            // for every chunk that comes in.
            profileSection = SnowProfiler.Start();
            if (!Priming || !NearPending()) ModServices.SnowFar.Update(position, true);
            SnowProfiler.End(7, profileSection);
            profileSection = SnowProfiler.Start(); ModServices.SnowDeck.Update(position); SnowProfiler.End(8, profileSection);
            profileSection = SnowProfiler.Start(); ModServices.SnowCaps.Update(position, ModServices.SnowState.Fallen()); SnowProfiler.End(9, profileSection);
            profileSection = SnowProfiler.Start(); ModServices.SnowVanilla.Update(); SnowProfiler.End(10, profileSection);
            profileSection = SnowProfiler.Start(); ModServices.SnowRoofs.Update(ModServices.SnowState.Fallen()); SnowProfiler.End(11, profileSection);
            // Items lie outdoors: indoors the region's are left as they are.
            profileSection = SnowProfiler.Start();
            if (!indoors) ModServices.SnowItems.Update(position);
            SnowProfiler.End(12, profileSection);
        }

        // When all trails vanish (melt), the chunks cut open for them are closed again, a few a frame.
        public void TrailsGone()
        {
            foreach (var chunk in m_Chunks.Values) if (!chunk.Dead && chunk.TrailsGone()) m_CoreQueue.Enqueue(chunk);
        }

        private void DropMaking()
        {
            if (m_Making != null) m_Making.Destroy();
            m_Making = null;
        }

        // A chunk the player is in, beside or walking into.
        private bool UrgentMissing(float playerX, float playerZ, float aheadX, float aheadZ)
        {
            for (int index = 0; index < m_Missing.Count; index++)
                if (Urgent(m_Missing[index], playerX, playerZ, aheadX, aheadZ)) return true;
            return false;
        }

        private static bool Urgent(long key, float playerX, float playerZ, float aheadX, float aheadZ) =>
            DistanceSquaredTo(key, playerX, playerZ) < URGENT_METRES * URGENT_METRES || DistanceSquaredTo(key, aheadX, aheadZ) < URGENT_METRES * URGENT_METRES;

        // The ground snow over this box is built again; everything on objects stays as it is.
        private void RebuildGround(float minX, float minZ, float maxX, float maxZ)
        {
            float size = SnowState.BLOCK * SnowState.CELL, margin = size;
            var gone = new List<long>();
            foreach (var pair in m_Chunks)
            {
                SnowChunk chunk = pair.Value;
                if (chunk.CenterX >= minX - margin && chunk.CenterX <= maxX + margin && chunk.CenterZ >= minZ - margin && chunk.CenterZ <= maxZ + margin) gone.Add(pair.Key);
            }
            foreach (long key in gone) { m_Chunks[key].Destroy(); m_Chunks.Remove(key); }
            // Half-built chunks were read from the old ground.
            m_Job = null;
            DropMaking();
            m_Parked.Clear();
            m_ScanAt = 0f;
            CoreVersion++;
            ModServices.SnowFar.DropOver(minX, minZ, maxX, maxZ);
        }

        // The chunks over a square about (x, z) are drawn again.
        public void DirtyChunks(float x, float z, float reach)
        {
            float size = SnowState.BLOCK * SnowState.CELL;
            foreach (var chunk in m_Chunks.Values)
                if (Math.Abs(chunk.CenterX - x) <= size * 0.5f + reach && Math.Abs(chunk.CenterZ - z) <= size * 0.5f + reach) chunk.Dirty = true;
            if (m_Making != null && Math.Abs(m_Making.CenterX - x) <= size * 0.5f + reach && Math.Abs(m_Making.CenterZ - z) <= size * 0.5f + reach)
                m_Making.Dirty = true;
        }

        public SnowChunk ChunkAt(int chunkX, int chunkZ)
        {
            SnowChunk chunk;
            return m_Chunks.TryGetValue(SnowMath.Key(chunkX, chunkZ), out chunk) && !chunk.Dead ? chunk : null;
        }

        private void Enter(string scene)
        {
            DropAll();
            m_Scene = scene;
            ModServices.SnowState.Enter(ModServices.SnowSave.RegionOf(scene));
            ModServices.GroundTerrains.CacheTerrains(scene);
            ModServices.GroundBuildings.FindShells();
            m_ShellsAt = Time.realtimeSinceStartup + 3f; m_SceneCount = UnityEngine.SceneManagement.SceneManager.sceneCount; m_ShellLooks = 1;
            ModServices.SnowMaterial.ForgetRegion();
            ModServices.SnowVehicles.Forget();
            GameObject player = GameManager.GetPlayerObject();
            // Interaction boxes (layer 24: SI window panes, harvestables) are not solid.
            m_Mask = Physics.DefaultRaycastLayers & ~(1 << (player != null ? player.layer : 0)) & ~(1 << 24) & ~(1 << SnowPlatform.LAYER);
            m_RingChunkX = m_RingChunkZ = int.MinValue;
            m_WarmUntil = Time.realtimeSinceStartup + WARM_SECONDS;
            MelonLogger.Msg($"[{scene}] Region snow on: {ModServices.GroundTerrains.TerrainCount} terrain(s), detail {NearRadius} m, mid {SeamlessOutdoorsMod.MidRadius.Value} m, horizon {SeamlessOutdoorsMod.HorizonRadius.Value} m.");
        }

        // The snowy region the player is in. In an SI room the game names the room's own scene (CampOffice),
        // but the region is still loaded around it and seen through the windows: it is still that region.
        private string SnowRegion()
        {
            string active = GameManager.m_ActiveScene;
            if (!string.IsNullOrEmpty(active) && m_Scenes.Contains(active)) return active;
            foreach (string region in m_Scenes)
                if (UnityEngine.SceneManagement.SceneManager.GetSceneByName(region).isLoaded) return region;
            return active;
        }

        // An SI room or any indoor space: no stepping or digging there.
        private static bool Indoors()
        {
            Weather weather = GameManager.GetWeatherComponent();
            return weather != null && weather.IsIndoorEnvironment();
        }

        private static float DistanceTo(SnowChunk chunk, float x, float z)
        {
            float offsetX = chunk.CenterX - x, offsetZ = chunk.CenterZ - z;
            return (float)Math.Sqrt(offsetX * offsetX + offsetZ * offsetZ);
        }

        private const float LOAD_EXTRA = 12f;
        private void Scan(Vector3 position)
        {
            float load = NearRadius + LOAD_EXTRA, drop = NearRadius + UNLOAD_EXTRA;
            var gone = new List<long>();
            foreach (var pair in m_Chunks)
                if (pair.Value.Dead || DistanceTo(pair.Value, RingX, RingZ) > drop) gone.Add(pair.Key);
            foreach (long key in gone) { m_Chunks[key].Destroy(); m_Chunks.Remove(key); }
            if (gone.Count > 0) CoreVersion++;

            m_Missing.Clear();
            int reach = (int)Math.Ceiling(load / (SnowState.BLOCK * SnowState.CELL));
            for (int offsetZ = -reach; offsetZ <= reach; offsetZ++)
                for (int offsetX = -reach; offsetX <= reach; offsetX++)
                {
                    int chunkX = m_RingChunkX + offsetX, chunkZ = m_RingChunkZ + offsetZ;
                    long key = SnowMath.Key(chunkX, chunkZ);
                    float x = (chunkX * SnowState.BLOCK + SnowState.BLOCK * 0.5f) * SnowState.CELL - RingX;
                    float z = (chunkZ * SnowState.BLOCK + SnowState.BLOCK * 0.5f) * SnowState.CELL - RingZ;
                    if (x * x + z * z > load * load || m_Chunks.ContainsKey(key) || (m_Job != null && key == m_JobKey)
                        || (m_Making != null && key == m_MakingKey)) continue;
                    m_Missing.Add(key);
                }
            // Half-built chunks no longer wanted are let go.
            if (m_Parked.Count > 0)
            {
                var wanted = new HashSet<long>(m_Missing);
                var unwanted = new List<long>();
                foreach (long key in m_Parked.Keys) if (!wanted.Contains(key)) unwanted.Add(key);
                foreach (long key in unwanted) m_Parked.Remove(key);
            }
            // Nearest first, measured a little ahead along the walk.
            float playerX = position.x + m_HeadingX * AHEAD_METRES * 0.5f, playerZ = position.z + m_HeadingZ * AHEAD_METRES * 0.5f;
            m_Missing.Sort((first, second) => DistanceSquaredTo(first, playerX, playerZ).CompareTo(DistanceSquaredTo(second, playerX, playerZ)));
        }

        private static float DistanceSquaredTo(long key, float x, float z)
        {
            int chunkX = (int)(key >> 32), chunkZ = (int)(uint)key;
            float offsetX = (chunkX * SnowState.BLOCK + SnowState.BLOCK * 0.5f) * SnowState.CELL - x;
            float offsetZ = (chunkZ * SnowState.BLOCK + SnowState.BLOCK * 0.5f) * SnowState.CELL - z;
            return offsetX * offsetX + offsetZ * offsetZ;
        }

        // One chunk at a time, in slices: a building's worth of rays never lands in a single frame. With urgentOnly,
        // only chunks by the player; a far one under way is parked for them.
        private void StepBuild(double budgetMs, float playerX, float playerZ, float aheadX, float aheadZ, bool urgentOnly)
        {
            if (budgetMs <= 0.0) return;
            var watch = Stopwatch.StartNew();
            bool worked = false;
            while (watch.Elapsed.TotalMilliseconds < budgetMs)
            {
                if (m_Making != null)
                {
                    // A far chunk whose analysis is done is meshed by the background call, on its smaller budget: with the
                    // analysis quick, one came along nearly every frame and took the urgent budget every frame. The slot is
                    // still finished here when an urgent chunk is waiting for it.
                    if (urgentOnly && !Priming && !Urgent(m_MakingKey, playerX, playerZ, aheadX, aheadZ) && !UrgentMissing(playerX, playerZ, aheadX, aheadZ)) break;
                    if (worked && !Priming && watch.Elapsed.TotalMilliseconds + PIECE_MS > budgetMs) break;
                    long operationStart = SnowProfiler.Start();
                    m_Making.BuildStep();
                    SnowProfiler.Operation(urgentOnly ? 1 : 4, operationStart);
                    worked = true;
                    if (m_Making.Ready)
                    {
                        m_Chunks[m_MakingKey] = m_Making;
                        // What lies on it read it while it was not yet in the ring: they look again.
                        m_Making.Announce();
                        m_Making = null;
                        CoreVersion++;
                        BuildCount++;
                    }
                    continue;
                }
                if (m_Job == null || (urgentOnly && !Urgent(m_JobKey, playerX, playerZ, aheadX, aheadZ)))
                {
                    int pick = -1;
                    for (int index = 0; index < m_Missing.Count && pick < 0; index++)
                        if (!urgentOnly || Urgent(m_Missing[index], playerX, playerZ, aheadX, aheadZ)) pick = index;
                    if (pick < 0) return;
                    if (m_Job != null) { m_Parked[m_JobKey] = m_Job; m_Missing.Insert(0, m_JobKey); pick++; }
                    m_JobKey = m_Missing[pick];
                    m_Missing.RemoveAt(pick);
                    if (m_Parked.TryGetValue(m_JobKey, out m_Job)) m_Parked.Remove(m_JobKey);
                    else m_Job = new ProfiledJob((int)(m_JobKey >> 32), (int)(uint)m_JobKey, m_Mask);
                }
                worked = true;
                long analyseStart = SnowProfiler.Start();
                bool hasNext = m_Job.MoveNext();
                SnowProfiler.Operation(urgentOnly ? 0 : 3, analyseStart);
                if (hasNext)
                {
                    ChunkGround ground = m_Job.Current;
                    if (ground == null) continue;
                    m_Job = null;
                    int chunkX = (int)(m_JobKey >> 32), chunkZ = (int)(uint)m_JobKey;
                    m_Making = new SnowChunk(chunkX, chunkZ, ground, m_Mask);
                    m_MakingKey = m_JobKey;
                    RaysTotal += ground.Rays;
                }
                else m_Job = null;
            }
            BuildMsTotal += watch.Elapsed.TotalMilliseconds;
        }

        // Dirty chunks nearest first, those within maxDist only; the nearest one always, then while the budget lasts.
        private void RefreshNearest(Vector3 position, Stopwatch watch, double budgetMs, float maxDistance)
        {
            bool first = true;
            while (true)
            {
                SnowChunk best = null;
                float bestDistance = maxDistance;
                foreach (var chunk in m_Chunks.Values)
                {
                    if (!chunk.Dirty || chunk.Dead) continue;
                    float distance = DistanceTo(chunk, position.x, position.z);
                    if (distance < bestDistance) { bestDistance = distance; best = chunk; }
                }
                if (best == null) return;
                if (!first && watch.Elapsed.TotalMilliseconds > budgetMs) return;
                var rebuildWatch = Stopwatch.StartNew();
                long operationStart = SnowProfiler.Start();
                best.Rebuild();
                SnowProfiler.Operation(maxDistance == float.MaxValue ? 5 : 2, operationStart);
                RebuildMsTotal += rebuildWatch.Elapsed.TotalMilliseconds; RebuildCount++;
                first = false;
            }
        }

        public void DropAll()
        {
            if (m_Chunks.Count == 0 && m_Scene == null) return;
            foreach (var chunk in m_Chunks.Values) chunk.Destroy();
            m_Chunks.Clear();
            ModServices.SnowshoePrints.Clear();
            ModServices.SnowPlatform.Off();
            m_CoreQueue.Clear();
            m_Missing.Clear();
            m_Parked.Clear();
            m_Bermed.Clear();
            m_Job = null;
            DropMaking();
            m_Scene = null;
            ModServices.SnowFine.DropAll();
            ModServices.SnowFar.DropAll();
            ModServices.SnowDeck.DropAll();
            ModServices.SnowCaps.DropAll();
            ModServices.SnowVanilla.Restore();
            ModServices.SnowRoofs.Restore();
            ModServices.SnowItems.DropAll();
            ModServices.SnowState.Leave();
        }
    }
}
