using MelonLoader;
using System;
using System.Collections.Generic;

namespace SeamlessOutdoors
{
    // Maximum snow depth per region (DeepDepth_<scene> preference, else MaxDepth), in metres.
    // Snowfall is shared by all regions; each melts at its own rate (Melt_<scene> times MeltPerSunHour).
    internal class SnowRegionDepth
    {
        // Depth in deep winter (never under 1 m anywhere), and how fast it melts: the higher the country, the slower.
        private static readonly (string Scene, float Metres, float Melt)[] DEFAULTS =
        {
            ("WhalingStationRegion", 1f, 2f), ("CanneryRegion", 1f, 2f), ("CoastalRegion", 1f, 2f), ("HighwayTransitionZone", 1f, 2f),
            ("DamRiverTransitionZoneB", 1.05f, 1.5f), ("RavineTransitionZone", 1.05f, 1.5f),
            ("MarshRegion", 1.08f, 1.5f),
            ("LakeRegion", 1.1f, 1.5f), ("TracksRegion", 1.1f, 1.5f), ("LongRailTransitionZone", 1.1f, 1.5f),
            ("RuralRegion", 1.15f, 1.2f), ("HubRegion", 1.15f, 1.2f), ("AirfieldRegion", 1.15f, 1.2f),
            ("MountainTownRegion", 1.2f, 1.2f),
            ("MiningRegion", 1.25f, 1.2f),
            ("BlackrockTransitionZone", 1.35f, 1f), ("CanyonRoadTransitionZone", 1.35f, 1f), ("MountainPassRegion", 1.35f, 1f),
            ("RiverValleyRegion", 1.5f, 0.75f), ("BlackrockRegion", 1.5f, 0.75f), ("BlackrockPrisonSurvivalZone", 1.5f, 0.75f),
            ("CrashMountainRegion", 2f, 0.6f),
            ("AshCanyonRegion", 2.5f, 0.5f),
        };
        // Drifts and filled hollows rise above a region's depth by this share of it at most, easing into it.
        private const float DRIFT_OVER = 0.2f;

        private readonly Dictionary<string, MelonPreferences_Entry<float>> m_Entries = new Dictionary<string, MelonPreferences_Entry<float>>();
        private readonly Dictionary<string, MelonPreferences_Entry<float>> m_Melts = new Dictionary<string, MelonPreferences_Entry<float>>();

        public IEnumerable<string> Scenes => m_Entries.Keys;

        // As deep as it may get this season (SnowSeason).
        public float MaxOf(string scene) => FullOf(scene) * SnowSettings.DepthScale * ModServices.SnowSeason.Share;

        // Snow lying in a region as a new game begins ("Starting snow"): the limit of the season it starts in.
        public float StartOf(string scene)
        {
            if (!SnowSettings.StartSnow) return 0f;
            int season = Math.Max(0, SnowSettings.SeasonForced);
            return FullOf(scene) * SnowSettings.DepthScale * SnowSettings.SeasonShare(season);
        }

        private float FullOf(string scene)
        {
            MelonPreferences_Entry<float> entry;
            return scene != null && m_Entries.TryGetValue(scene, out entry) ? entry.Value : SeamlessOutdoorsMod.MaxDepth.Value;
        }

        public float MeltOf(string scene)
        {
            MelonPreferences_Entry<float> entry;
            return scene != null && m_Melts.TryGetValue(scene, out entry) ? Math.Max(0f, entry.Value) : 1f;
        }

        public void Register(MelonPreferences_Category category)
        {
            foreach (var entry in DEFAULTS)
            {
                m_Entries[entry.Scene] = category.CreateEntry("DeepDepth_" + entry.Scene, entry.Metres, description: "Deepest snow (m) in this region.");
                m_Melts[entry.Scene] = category.CreateEntry("Melt_" + entry.Scene, entry.Melt, description: "How fast snow melts here (times MeltPerSunHour).");
            }
        }

        // Where the player is.
        public float Max => MaxOf(ModServices.SnowWorld.Region);

        public float Soft(float depth)
        {
            float deepest = Max, over = deepest * DRIFT_OVER;
            if (depth <= deepest || over <= 0f) return Math.Min(depth, deepest);
            return deepest + over * (1f - (float)Math.Exp(-(depth - deepest) / over));
        }
    }
}
