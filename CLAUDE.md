# Seamless Outdoors (The Long Dark mod, MelonLoader / Il2Cpp)

## Environment
- Working from WSL. Build with `./deploy.sh` (dotnet is in `~/.dotnet`, which the script puts on PATH; plain `dotnet` is not on the shell PATH). It builds `SeamlessOutdoors.csproj` in Release and copies `SeamlessOutdoors.dll` into the game's `Mods` folder. The csproj's `CopyToMods` target copies on *every* build, so any build also deploys: do not build while the game is running if the DLL is locked, and mention to the user that a rebuild was deployed. Optional argument: game path (or `TLD_PATH`).
- If `./deploy.sh` ends with `MSB3021 ... Access ... denied` copying to `Mods`, the C# compiled fine and only the copy failed: the game is running and holds the DLL. The fresh build is `/tmp/so-out/SeamlessOutdoors.dll`; the user must close the game, then run `./deploy.sh` again. Any C# errors would appear as `error CS....` before that.
- The game itself can't be run from here; the user plays and reports back / the logs below show the result.
- The game is installed at `/mnt/d/Games/steamapps/common/TheLongDark` (Windows: `D:\Games\steamapps\common\TheLongDark`).
  - MelonLoader log of the current/last run: `MelonLoader/Latest.log` (older ones in `MelonLoader/Logs`; mod `[PADCHECK]`, `[DEBUG]` etc. lines go here).
  - Mods are in `Mods/`.
  - Don't `find` across `/mnt/*` looking for the game: it is very slow. Use the path above.
- Unity's own log is `Player.log` under the Windows user profile (`AppData/LocalLow/Hinterland/TheLongDark`).

## Code conventions to keep
- `SeamlessOutdoors.csproj` lists every source file (`EnableDefaultCompileItems` is false): a new `.cs` file needs a `<Compile Include=...>` entry.
- Some files use CRLF line endings (e.g. `Core/Ground/SnowGround.cs`). Edit them with `sed`/Edit, not by rewriting through a tool that normalises line endings, so diffs stay small.
- Debug keys (only with the `DebugKeys` setting on): F4 pad check (Shift+F4 cycles the pad the game builds with: 44, 24, 16, 12, 8; Ctrl+F4 switches off the neighbour-reading analysis steps, levels 0-3; both rebuild all ground snow), F5-F11 as in `SeamlessOutdoorsMod.cs`.

## Profiling (F6, `DebugKeys` on)
- F6 records 30 s (F5 shows the window). Results go to `MelonLoader/Latest.log` (`[PROFILE]` lines) and `UserData/SnowProfiles/` (`snow-*.csv` per frame, `chunks-*.csv` per chunk).
- Per-chunk ground analysis is split by stage (`SnowProfiler.Mark/Count/Interop`, `ProfiledJob`); `SnowChunk.Rebuild` and the trail patch `SnowFine.Rebuild` are split with `SnowProfiler.Lap` (stage names in `SnowProfiler.StageNames`).
- Measure on fresh ground, one direction: running back and forth hides first-pass cost (height cache).

## Open tasks (do in this order; one at a time)
Done so far: the height stage of `Analyse` went from 7.6 to 0.3 ms per chunk (the ice mesh `Terrain_Mesh_Frozen` bounds cover all of Pleasant Valley, so every cell was ray-cast; now only blocks the mesh really reaches are). A chunk costs about 2.8 ms analysis + 3.2 ms `Rebuild` + 0.45 ms `Retriangulate`.
0. **Urgent-budget fix: done, confirmed in game** (the user: it now mostly keeps up). `StepBuild(urgentOnly)` used to mesh any finished chunk, so once analysis was fast a far chunk took the urgent 8 ms every frame; now a non-urgent finished chunk waits for the background call unless an urgent chunk is waiting (`SnowWorld.UrgentMissing`). Measured: urgent mesh 56 -> 0 ms/s, frames over 20 ms 4.5% -> 1.2-2.2%, mod 5.2 -> 4.4-4.9 ms/frame. A single 550 ms frame at the end of a run was the game loading, not the mod. Left: occasional spikes (`EnsureBend` up to 12 ms, `Near chunks` 14 ms, `Far layers` 13 ms).
1. **Check the ice change by eye** near the creek in Pleasant Valley (RuralRegion): the profiled runs were never near ice, so the raycast path (blocks the ice mesh reaches) is unexercised. Snow over/around ice should look as before.
2. **Optimise `SnowChunk.Rebuild`** (3.2 ms per new chunk, measured): `EnsureBend` 0.98 (once per chunk; a per-block cache would hit only ~6%, and it depends on the chunk's ground; instead hoist the per-call `piece.Terrain == null` out of `TerrainSlope`), marks 0.65 (skip raw + blur when there are no player marks near the chunk), `BuildBase` 0.56, shown depth 0.33, edge crossings 0.32 (first-build init, up to 2.7 ms), vertices + normals 0.19.
3. **Optimise `Analyse`**: slope + mouth taper 1.56 ms per chunk (56% of the rest; `SlopeFactor` allocates a closure per point), `BuildField` 0.48, `SnowShape` 0.27.
4. **Trails (`SnowFine`)**: near patches are redrawn whole every frame while dirty (about 3 per frame at 0.41 ms = 1.2 ms/frame, 1.46 ms/frame with the rest). Run F6 on a trodden path and read the new `trail patch: ...` stage lines before changing anything. `SnowChunk` partial `Rebuild` never runs for trails (0 calls).
5. **Trail mechanic (discuss with the user after 4)**: running over a trail again just stamps a circle down to 0 depth, which looks ugly. Optimise first, then propose a change (e.g. gradual compaction).
6. Minor: `GroundTerrains.m_Heights.Clear()` at 600 blocks drops the whole cache at once (one ~70 ms spike); evict one block at a time if it ever shows. `SnowBench` (F9) still prints a median.
- Dropped idea: baking the analysis to disk. `Analyse` is now cheap, and the open question (which colliders change during the game, and scenes streamed in later: `SnowWorld` already rebuilds ground when the scene count changes) is not worth it. Heights are static; colliders are not proven to be.
