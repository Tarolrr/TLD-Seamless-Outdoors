using MelonLoader;
using ModSettings;
using System;
using System.Reflection;

namespace SeamlessOutdoors
{
    // What costs frames, in the game's Mod Options menu: three ready levels, or each distance by itself.
    internal class SnowSettings : JsonModSettings
    {
        private const int LOW = 0, MEDIUM = 1, HIGH = 2, CUSTOM = 3;
        private static SnowSettings s_Instance;

        [Section("Gameplay")]
        [Name("Items in snow")]
        [Description("Buried: snow covers what lies outdoors, and you dig it out. On top: items ride up with the snow.")]
        [Choice("Buried", "On top")]
        public int items = 0;

        [Name("Snow on objects")]
        [Description("Snow caps on rocks, cars, fences and the like. Off: the game's own snow on them is left as it is.")]
        public bool objectSnow = true;

        [Name("Season indicator")]
        [Description("The winter stage beside the day clock, and a short notice when it turns.")]
        [Choice("Off", "With the status key", "Always")]
        public int indicator = 1;

        [Section("Season length")]
        [Name("Early winter length (days)")]
        [Slider(5f, 90f, 18)]
        public int earlyDays = 30;

        [Name("Middle winter length (days)")]
        [Slider(5f, 90f, 18)]
        public int midDays = 30;

        [Name("Late winter length (days)")]
        [Slider(5f, 90f, 18)]
        public int lateDays = 30;

        [Name("Deep winter length (days)")]
        [Slider(5f, 90f, 18)]
        public int deepDays = 30;

        [Name("Force season (testing)")]
        [Description("Calendar follows the game's days. Forcing a milder season melts the snow over its limit.")]
        [Choice("Calendar", "Early winter", "Middle winter", "Late winter", "Deep winter")]
        public int force = 0;

        [Name("Starting snow")]
        [Description("A new game begins with snow lying in every region, as much as the season allows (early winter: its limit). Off: it builds up from snowfall.")]
        public bool startSnow = false;

        [Section("Snow amount")]
        [Name("Deepest snow (%)")]
        [Description("Every map's depth in deep winter. 100 is 1 m on the coast up to 2.5 m in Ash Canyon.")]
        [Slider(25f, 150f, 26)]
        public int depth = 100;

        [Name("Early winter snow (%)")]
        [Description("How much of each map's deepest snow can build up. Lowering it melts what is over.")]
        [Slider(0f, 100f, 101)]
        public int earlyShare = 8;

        [Name("Middle winter snow (%)")]
        [Description("How much of each map's deepest snow can build up. Lowering it melts what is over.")]
        [Slider(0f, 100f, 101)]
        public int midShare = 30;

        [Name("Late winter snow (%)")]
        [Description("How much of each map's deepest snow can build up. Lowering it melts what is over.")]
        [Slider(0f, 100f, 101)]
        public int lateShare = 65;

        [Name("Deep winter snow (%)")]
        [Description("How much of each map's deepest snow can build up. Lowering it melts what is over.")]
        [Slider(0f, 100f, 101)]
        public int deepShare = 100;

        [Section("Late and deep winter hardship")]
        [Name("Snowy weather")]
        [Description("How often it snows. Off: as in the unchanged game. Normal: 75% late, 85% deep winter.")]
        [Choice("Off", "Light", "Normal", "Heavy")]
        public int snowfall = NORMAL;

        [Name("Slower in deep snow")]
        [Description("Normal: down to 70% speed in late, 40% in deep winter.")]
        [Choice("Off", "Light", "Normal", "Heavy")]
        public int slow = NORMAL;

        [Name("Colder in deep snow")]
        [Description("Normal: 3 degrees in late, 7 in deep winter.")]
        [Choice("Off", "Light", "Normal", "Heavy")]
        public int cold = NORMAL;

        [Name("Wetter in deep snow")]
        [Description("How fast walking in snow soaks legs and feet.")]
        [Choice("Off", "Light", "Normal", "Heavy")]
        public int wet = NORMAL;

        [Name("Animals hiding")]
        [Description("Normal: half the prey in late, most in deep winter; fewer predators.")]
        [Choice("Off", "Light", "Normal", "Heavy")]
        public int hiding = NORMAL;

        private const int OFF = 0, NORMAL = 2;
        // Off, light, normal, heavy.
        private static readonly float[] SCALE = { 0f, 0.5f, 1f, 1.5f };
        private static readonly float[] SPEED_LATE = { 1f, 0.85f, 0.7f, 0.55f }, SPEED_DEEP = { 1f, 0.7f, 0.4f, 0.25f };
        private static readonly float[] HIDE_LATE = { 0f, 0.25f, 0.5f, 0.65f }, HIDE_DEEP = { 0f, 0.4f, 0.8f, 0.95f };
        private static readonly float[] SNOWY_LATE = { 0f, 0.5f, 0.75f, 0.85f }, SNOWY_DEEP = { 0f, 0.65f, 0.85f, 0.95f };

        private static int Level(int chosen) => Math.Max(OFF, Math.Min(3, chosen));
        private static int Slow => s_Instance == null ? NORMAL : Level(s_Instance.slow);
        private static int Hiding => s_Instance == null ? NORMAL : Level(s_Instance.hiding);
        private static int Snowfall => s_Instance == null ? NORMAL : Level(s_Instance.snowfall);

        public static float SpeedLate => SPEED_LATE[Slow];
        public static float SpeedDeep => SPEED_DEEP[Slow];
        public static float ColdScale => SCALE[s_Instance == null ? NORMAL : Level(s_Instance.cold)];
        public static float WetScale => SCALE[s_Instance == null ? NORMAL : Level(s_Instance.wet)];
        public static float HideLate => HIDE_LATE[Hiding];
        public static float HideDeep => HIDE_DEEP[Hiding];
        // 0: the game's own weather.
        public static float SnowyChance(bool deep) => (deep ? SNOWY_DEEP : SNOWY_LATE)[Snowfall];

        public static float DepthScale => s_Instance == null ? 1f : s_Instance.depth / 100f;

        public static float SeasonShare(int season)
        {
            if (s_Instance == null) return season == 0 ? 0.08f : season == 1 ? 0.3f : season == 2 ? 0.65f : 1f;
            return (season == 0 ? s_Instance.earlyShare : season == 1 ? s_Instance.midShare : season == 2 ? s_Instance.lateShare : s_Instance.deepShare) / 100f;
        }

        public static int Indicator => s_Instance == null ? 1 : s_Instance.indicator;

        public static int SeasonForced => s_Instance == null ? -1 : s_Instance.force - 1;

        public static bool StartSnow => s_Instance != null && s_Instance.startSnow;

        public static float SeasonDays(int season)
        {
            if (s_Instance == null) return 30f;
            return Math.Max(1, season == 0 ? s_Instance.earlyDays : season == 1 ? s_Instance.midDays : season == 2 ? s_Instance.lateDays : s_Instance.deepDays);
        }

        [Section("Performance")]
        [Name("Quality")]
        [Description("Sets everything below. Lower it if the game stutters.")]
        [Choice("Low", "Medium", "High", "Custom")]
        public int quality = HIGH;

        [Name("Detailed snow distance (m)")]
        [Description("Snow that takes trails and digging. The biggest cost on the way into a region.")]
        [Slider(32f, 80f, 13)]
        public int detail = 56;

        [Name("Trail distance (m)")]
        [Description("Footprints and trails are drawn in fine detail this far.")]
        [Slider(16f, 52f, 10)]
        public int trails = 52;

        [Name("Far snow distance (m)")]
        [Slider(150f, 400f, 6)]
        public int far = 400;

        [Name("Horizon snow")]
        [Description("Coarse snow out to the horizon.")]
        public bool horizon = true;

        [Name("Object snow distance (m)")]
        [Slider(60f, 200f, 15)]
        public int objectDistance = 120;

        [Name("Animal trails")]
        public bool animalTrails = true;

        public static bool ItemsOnTop => s_Instance != null && s_Instance.items == 1;

        public static bool AnimalTrails => s_Instance == null || s_Instance.animalTrails;

        public static void Register()
        {
            s_Instance = new SnowSettings();
            s_Instance.AddToModSettings("Seamless Outdoors");
            s_Instance.Apply();
        }

        protected override void OnChange(FieldInfo field, object oldValue, object newValue)
        {
            if (field.Name == nameof(quality))
            {
                if (quality == LOW) Set(32, 20, 200, false, 60);
                else if (quality == MEDIUM) Set(48, 32, 300, true, 90);
                else if (quality == HIGH) Set(56, 52, 400, true, 120);
                else return;
            }
            else if (field.Name == nameof(detail) || field.Name == nameof(trails) || field.Name == nameof(far)
                     || field.Name == nameof(horizon) || field.Name == nameof(objectDistance)) quality = CUSTOM;
            RefreshGUI();
        }

        private void Set(int detailed, int trail, int farthest, bool toHorizon, int objects)
        {
            detail = detailed; trails = trail; far = farthest; horizon = toHorizon; objectDistance = objects;
        }

        protected override void OnConfirm()
        {
            base.OnConfirm();
            if (Apply()) ModServices.SnowWorld.DropAll();       // built again with the new distances
        }

        // True when something the snow is built by changed.
        private bool Apply()
        {
            bool changed = Put(SeamlessOutdoorsMod.NearRadius, detail);
            changed |= Put(SeamlessOutdoorsMod.TrailRadius, Math.Min(trails, detail - 4));
            changed |= Put(SeamlessOutdoorsMod.MidRadius, far);
            changed |= Put(SeamlessOutdoorsMod.HorizonRadius, horizon ? 1500f : 0f);
            changed |= Put(SeamlessOutdoorsMod.CapSnowDistance, objectDistance);
            if (SeamlessOutdoorsMod.CapSnow.Value != objectSnow) { SeamlessOutdoorsMod.CapSnow.Value = objectSnow; changed = true; }
            if (changed) MelonPreferences.Save();
            return changed;
        }

        private static bool Put(MelonPreferences_Entry<float> entry, float value)
        {
            if (Math.Abs(entry.Value - value) < 0.01f) return false;
            entry.Value = value;
            return true;
        }
    }
}
