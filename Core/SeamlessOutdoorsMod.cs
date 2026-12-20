using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using System;
using UnityEngine;

[assembly: MelonInfo(typeof(SeamlessOutdoors.SeamlessOutdoorsMod), "Seamless Outdoors", "1.0.0", "Hamsi Buglama")]
// Early, so the items file is in the Mods folder before ModComponent looks there.
[assembly: MelonPriority(-100)]
[assembly: MelonGame("Hinterland", "TheLongDark")]

namespace SeamlessOutdoors
{
    // Snow that builds up over the region, packs down under the player and is dug away by hand.
    public class SeamlessOutdoorsMod : MelonMod
    {
        internal static MelonPreferences_Entry<float> DepthPerSnowHour, MeltPerSunHour, MaxDepth, DigRate, NearRadius, MidRadius, HorizonRadius, TrailRadius, CapSnowDistance, CapSnowTilt, CapSnowScaleRange, RoofSnowRise;
        internal static MelonPreferences_Entry<bool> CapSnow, HideGameSnow;
        internal static MelonPreferences_Entry<bool> DebugKeys;
        internal static MelonPreferences_Entry<KeyCode> DigKey;

        public override void OnInitializeMelon()
        {
            SnowItemsFile.Install();
            var category = MelonPreferences.CreateCategory("SeamlessOutdoors", "Seamless Outdoors");
            DepthPerSnowHour = category.CreateEntry("DepthPerSnowHour", 0.03f, description: "Depth (m) per weighted snow hour: light 0.5, heavy 1, blizzard 2.");
            MeltPerSunHour = category.CreateEntry("MeltPerSunHour", 0.01f, description: "Depth (m) melted per game hour of sun at 0 C (half at -2.5 C and colder, up to 3x at 10 C and over).");
            MaxDepth = category.CreateEntry("MaxDepth", 1.0f);
            ModServices.SnowRegionDepth.Register(category);
            DigRate = category.CreateEntry("DigRate", 0.5f, description: "Depth (m) dug away per second while the dig key is held.");
            DigKey = category.CreateEntry("DigKey", KeyCode.G);
            // New names, so values saved under the old ones (32 / 24 m: trails shut too close) do not stick.
            NearRadius = category.CreateEntry("NearSnowRadius", 56f, description: "Detailed 12.5 cm snow (trails, digging, roofs) this far (m) around the player.");
            TrailRadius = category.CreateEntry("TrailViewRadius", 52f, description: "Footprints and trails are drawn in 3 cm detail this far (m) around the player; at most NearSnowRadius.");
            MidRadius = category.CreateEntry("MidRadius", 400f, description: "Plain snow at 2 m out to this distance (m).");
            HorizonRadius = category.CreateEntry("HorizonRadius", 1500f, description: "Coarse snow at 8 m out to this distance (m); at or under MidRadius turns it off.");
            CapSnow = category.CreateEntry("CapSnow", true, description: "Snow on objects (baked caps).");
            RoofSnowRise = category.CreateEntry("RoofSnowRise", 0.3f, description: "How much (m) at most the game's own snow on house roofs thickens as the mod's snow deepens; 0 leaves it alone.");
            HideGameSnow = category.CreateEntry("HideGameSnow", true, description: "The game's own separate snow models (on rocks, lamps, cars) are not drawn while the mod's snow is on.");
            CapSnowDistance = category.CreateEntry("CapSnowDistance", 120f, description: "Snow on objects is shown out to this distance (m).");
            CapSnowTilt = category.CreateEntry("CapSnowTilt", 15f, description: "A copy tilted more than this (degrees) from the baked one gets no cap.");
            CapSnowScaleRange = category.CreateEntry("CapSnowScaleRange", 1.35f, description: "A copy sized more than this factor off the baked one gets no cap.");
            DebugKeys = category.CreateEntry("DebugKeys", false, description: "F7 adds 4 snow hours and logs the snow's cost, F8 melts 10 cm, F9 measures the object snow's frame cost, F10 hides or shows it, F11 writes the region down for baking its snow (prototype testing).");
        }

        public override void OnLateInitializeMelon()
        {
            SnowSettings.Register();
            SnowJit.Start();
            if (CapSnow.Value) CapLibrary.Preload();
        }

        public override void OnUpdate()
        {
            if (Input.GetKeyDown(KeyCode.F5)) SnowProfiler.Visible = !SnowProfiler.Visible;
            if (Input.GetKeyDown(KeyCode.F6)) SnowProfiler.Toggle();
            SnowProfiler.BeginFrame();
            long updateStart = SnowProfiler.Start();
            try
            {
                long section = SnowProfiler.Start();
                ModServices.SnowClock.Tick();
                SnowProfiler.End(2, section);
                section = SnowProfiler.Start();
                ModServices.SnowWorld.Update();
                SnowProfiler.End(3, section);
                section = SnowProfiler.Start();
                ModServices.TerrainDetail.Update();
                SnowProfiler.End(4, section);
                ModServices.SnowBench.Update();
                ModServices.SnowExport.Update();
                if (DebugKeys.Value && Input.GetKeyDown(KeyCode.F11)) ModServices.SnowExport.Start();

                if (DebugKeys.Value && Input.GetKeyDown(KeyCode.F9)) ModServices.SnowBench.Start();
                if (DebugKeys.Value && Input.GetKeyDown(KeyCode.F10) && !ModServices.SnowBench.Running)
                {
                    ModServices.SnowCaps.Hidden = !ModServices.SnowCaps.Hidden;
                    ModServices.SnowCaps.ShowNow();
                    LoggerInstance.Msg($"[DEBUG] object snow {(ModServices.SnowCaps.Hidden ? "hidden" : "shown")}.");
                }

                if (DebugKeys.Value && Input.GetKeyDown(KeyCode.F7))
                {
                    ModServices.SnowClock.AddDebugHours(4f);
                    double build = ModServices.SnowWorld.BuildCount > 0 ? ModServices.SnowWorld.BuildMsTotal / ModServices.SnowWorld.BuildCount : 0;
                    double redraw = ModServices.SnowWorld.RebuildCount > 0 ? ModServices.SnowWorld.RebuildMsTotal / ModServices.SnowWorld.RebuildCount : 0;
                    double far = ModServices.SnowFar.Mid.BuildCount > 0 ? ModServices.SnowFar.Mid.BuildMsTotal / ModServices.SnowFar.Mid.BuildCount : 0;
                    LoggerInstance.Msg($"[DEBUG] +4 snow hours, {ModServices.SnowClock.Level * 100f:F0} cm on the ground. {ModServices.SnowWorld.Count} chunks, {ModServices.SnowFar.Mid.Count} mid + {ModServices.SnowFar.Horizon.Count} horizon tiles; "
                                     + $"chunk build {build:F1} ms total per chunk (spread over frames) over {ModServices.SnowWorld.BuildCount} ({ModServices.SnowWorld.RaysTotal} rays), "
                                     + $"redraw avg {redraw:F2} ms over {ModServices.SnowWorld.RebuildCount}, far tile avg {far:F2} ms.");
                }
                if (DebugKeys.Value && Input.GetKeyDown(KeyCode.F8))
                {
                    SnowClock.AddDebugMelt(0.1f);
                    LoggerInstance.Msg($"[DEBUG] 10 cm melted, {ModServices.SnowClock.Level * 100f:F0} cm on the ground.");
                }
            }
            catch (Exception exception)
            {
                LoggerInstance.Error("Update failed, snow dropped: " + exception);
                ModServices.SnowWorld.DropAll();
            }
            finally { SnowProfiler.End(0, updateStart); }
        }

        public override void OnGUI() => SnowProfiler.Draw();

        public override void OnSceneWasInitialized(int buildIndex, string sceneName)
        {
            ModServices.GroundBuildings.ShellsStale = true;
            try { if (ModServices.SnowWorld.Snowy(sceneName)) ModServices.GroundBuildings.FindShells(); }
            catch (Exception exception) { LoggerInstance.Warning("Houses not looked for yet: " + exception.Message); ModServices.GroundBuildings.ShellsStale = true; }
        }

        public override void OnLateUpdate()
        {
            long start = SnowProfiler.Start();
            try
            {
                ModServices.SnowAnimals.LateUpdate(); ModServices.SnowItems.LateUpdate(); ModServices.SnowShovel.LateUpdate();
                ModServices.SeasonIndicator.LateUpdate(); ModServices.SeasonAnnouncement.LateUpdate();
            }
            finally { SnowProfiler.End(1, start); SnowProfiler.Frame(); }
        }

        // Deepest unpacked snow the player stepped into lately, for the walking speed.
        internal static float WadingDepth;
    }
}
