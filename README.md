![Seamless Outdoors cover image](https://github.com/karsontr13/TLD-Seamless-Outdoors/blob/7e8af2bfd32d2c1cb71c266383b0740ea607125f/CoverImage.png)

# Seamless Outdoors

A snow mod for **The Long Dark**. Snow really piles up: it builds with every snowfall, melts in the sun, keeps the
tracks of whoever walks through it, and changes how you survive.

> **Work in progress.** The mod is demanding. If the game stutters, lower the quality preset in Mod Options.

## Features

### Snow
- Builds up on the ground, steep slopes included, up to 1–2.5 m in deep winter depending on the map
- Snow on rocks, cars, fences, roofs and docks
- Visible all the way to the horizon
- Melts in sunny weather, faster when it is warmer and slower in high country
- Campfires and other fires thaw the snow around them
- You and the animals leave trails in it

### Seasons
Winter moves through four stages, 30 days each by default.

| Stage | Share of the map's deepest snow |
|---|---|
| Early winter | 8% |
| Middle winter | 30% |
| Late winter | 65% |
| Deep winter | 100% |

Late and deep winter are hard. With default settings:

| Effect | Late winter | Deep winter |
|---|---|---|
| Snowy weather | 75% | 85% |
| Walking speed in deep snow, down to | 70% | 40% |
| Felt temperature in deep snow | 3 °C colder | 7 °C colder |
| Animals | half the prey hides | most prey hides |

Walking in deep snow also soaks your legs and feet, and there are fewer predators about.

A small indicator beside the day clock shows the current stage, the days left and the snow depth, and a short notice
appears when the season turns.

### Items in the snow
Things left outdoors are either **buried** (you dig them out) or **ride on top** of the snow. Your choice.

### New craftable items
Both are made at a workbench.

| Item | What it does | Materials | Tool |
|---|---|---|---|
| **Snow shovel** | Hold the left mouse button to clear snow fast | 3 scrap metal, 2 reclaimed wood, 1 cloth | Hacksaw |
| **Snowshoes** | Walk on top of deep snow, dry and not slowed, but you cannot sprint | 2 cured maple saplings, 8 cured gut, 6 cured leather | Knife |

## Requirements

- [MelonLoader](https://github.com/LavaGang/MelonLoader) (developed with 0.7.2)
- **ModSettings** (required)
- **ModComponent** and its own dependencies (for the shovel and snowshoes)

## Installation

1. Install MelonLoader and the mods listed above.
2. Download `SeamlessOutdoors.dll` from the Releases page.
3. Put it into the game's `Mods` folder.

That one file is all you need. On start the mod writes its items file (`SeamlessOutdoorsItems.modcomponent`) into the
same folder.

## Settings

**Options → Mod Settings → Seamless Outdoors**

- **Gameplay:** items buried or on top, snow on objects, season indicator (off, with the status key, always)
- **Season length:** days for each stage
- **Snow amount:** overall depth and the share each stage allows
- **Hardship:** snowy weather, slowness, cold, wetness, hiding animals (off, light, normal, heavy)
- **Performance:** Low / Medium / High presets, or each distance by itself, and animal trails

The dig key (`DigKey`) and the depth of each map (`DeepDepth_<scene>`) can be changed in
`UserData/MelonPreferences.cfg`.

## Deepest snow per map

Deep winter, default settings. Drifts can be up to 20% deeper.

| Map | Depth |
|---|---|
| Coastal Highway, Desolation Point, Bleak Inlet, Crumbling Highway | 1.00 m |
| Winding River, Ravine | 1.05 m |
| Forlorn Muskeg | 1.08 m |
| Mystery Lake, Broken Railroad, Far Range Branch Line | 1.10 m |
| Pleasant Valley, Transfer Pass, Forsaken Airfield | 1.15 m |
| Mountain Town | 1.20 m |
| Zone of Contamination | 1.25 m |
| Keeper's Pass, Sundered Pass | 1.35 m |
| Hushed River Valley, Blackrock | 1.50 m |
| Timberwolf Mountain | 2.00 m |
| Ash Canyon | 2.50 m |


## Code layout

- `Core/` - the mod's entry, settings and shared arithmetic; `ModServices.cs` builds the objects that hold state.
- `Core/<Area>/` - one folder per area
  (Season, Save, Ground, Surface, Far, Trails, ObjectSnow, Gameplay, Items, Hud, Dev).
- `Core/<SystemName>/` - the small types that belong to one system.
- `Model/` - data types. `Patches/` - one Harmony patch class per file.
- `Tests/` - game-free logic, run without the game.

Rules: one type per file, named after the type; a class does one job; every new file is listed in
`SeamlessOutdoors.csproj`; game-free logic is kept apart so `Tests/` can run it. Names are English and written out
(only `index`/`innerIndex` and `.x .y .z` are short); comments say what the code does, in at most two lines;
meaningful numbers are named constants; nothing is allocated every frame. Renames keep save keys,
settings field names and resource names.

## Credits

Made by **Hamsi Buglama**.

The Long Dark is a game by Hinterland Studio. This is an unofficial fan mod, not affiliated with or endorsed by
Hinterland.

## If you'd like to support me and my mods:
### https://buymeacoffee.com/karsontr13

## Profiling

Press F6 during play to record a 30-second performance sample (press F6 again to stop early). Results are written to
`MelonLoader/Latest.log` with the prefix `[PROFILE]`. The report gives whole-game frame time percentiles and main-thread
wall times for the mod's Update, LateUpdate and major snow systems. World subsections are included in the world total.
It does not measure GPU time, Harmony callbacks, loading work or background threads. Record separate samples while
standing still, walking and digging. F9's object snow comparison remains available when `DebugKeys` is enabled.
F6 also shows a graph of selected chunk and trail operations; F5 hides or shows it. The overlay reports min/average/max
operation times for the last 300 frames. Each sample writes per-frame times, operation
statistics and queue counts to `UserData/SnowProfiles/*.csv`. The frame-time and mod-time columns may not align;
do not use individual rows to infer causality. Instrumentation adds overhead; GPU and some mod work are excluded.
