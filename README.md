# s&box mounts for Red Faction

An unofficial fan project. Mounts that let [s&box](https://sbox.game/) load Red Faction: Guerrilla and Red Faction: Armageddon
from your own Steam installs, and a test game for each that uses them. It ships none of the games' files, and it isn't made or endorsed by
the owners of Red Faction or by Facepunch.

The aim is a pull request to [sbox-mounts](https://github.com/Facepunch/sbox-mounts), so the code follows that repo's layout and
s&box's [contribution guidelines](https://github.com/Facepunch/sbox-public/blob/master/CONTRIBUTING.md).

## Supported games

✅ supported · ⚠️ partial · ❌ not supported

| Game | Ident | Maps | NPCs | Weapons | Models | Anims | Sounds | Materials |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| [Red Faction: Guerrilla Steam Edition](https://store.steampowered.com/app/20500) | `rfg` | ⚠️ | ❌ | ⚠️ | ✅ | ⚠️ | ✅ | ✅ |
| [Red Faction: Guerrilla Re-Mars-tered](https://store.steampowered.com/app/667720) | `rfgr` | ⚠️ | ❌ | ⚠️ | ✅ | ⚠️ | ✅ | ✅ |
| [Red Faction: Armageddon](https://store.steampowered.com/app/55110) | `rfa` | ⚠️ | ❌ | ❌ | ⚠️ | ⚠️ | ❌ | ⚠️ |

- **Guerrilla:** every kind of file the campaign uses mounts and reads:
  - 146 characters with their skeletons, heads, clothes and animations, and how the clothes swing;
  - 614 buildings with their pieces, hulls and links, 123 rocks, every other mesh and item, and 74 vehicles in parts with the 130 that use them;
  - 102 zones with everything that stands in them, their ground (layers, cliffs, roads, grass and small rocks) and how they look from afar;
  - 2,380 textures, 1,902 sounds with the lists that play them, the music, and every character's voice lines;
  - all 305 tables, the texts, fonts and screens, 354 effects and 115 material files.

  Scenes of its own the mount doesn't have yet: the test game turns the zones into a world.
- **Guerrilla Re-Mars-tered:** the same from its own files, at `mount://rfgr/`. It has 582 buildings: the other 32 are multiplayer's,
  in containers the mount doesn't look into. The test game plays either edition.
- **Armageddon:**
  - 55 characters with their skeletons and clothes, and the commonest animations of 43 of them;
  - its meshes, buildings, rocks, foliage and vehicles;
  - its world: zones, layers, terrain, the stitch lists that join them, navigation data and conversations;
  - its texts, fonts, screens, 420 effects and material files, 446 tables, and its textures.

  Not yet: its sounds (Wwise banks), the rest of its animations, its videos (Bink).

## What is where

- `GeoMod/`: the mount project for all three games: what would go to sbox-mounts.
  - `Code/Formats/`: the archives, tables, materials and textures both games share. `Code/Characters/`: their characters. `Code/GeoModMount.cs`: what
    their mounts share.
  - `Code/Guerrilla/`, `Code/Armageddon/`: each game's mount, file formats and loaders.
- `Engine/`: what both test games share, copied into each game's `Code/Engine`: buildings that break (`BreakableBuilding`, `Structure`,
  `WorldBuilding`), a world that streams by distance (`WorldStreamer`), its sky, sun and haze by the time of day (`WorldLook`), animations
  (`AnimationMixer`), cloth, and a camera to fly round with (`FlyCamera`).
- `TestGame/`: Guerrilla's world played. Its player on foot with its camera (`GuerrillaPlayer`, `GuerrillaCamera`), loose props
  (`PushedProp`), vehicles and their turrets (`GuerrillaVehicle`, `Vehicle...`), weapons in the hand (`PlayerWeapons`, `WeaponProjectile`,
  `Explosions`), effects and their particles (`EffectSystem`, `EffectDrawer`, `HitEffects`), sounds (`GuerrillaSounds`, `PersonSounds`, `Wind`),
  news kiosks (`Kiosks`), the HUD and maps (`GuerrillaHud`, `GuerrillaMap`), and an Armageddon alien that walks (`AlienWalker`).
- `RfaTest/`: Armageddon's first level, Mission_01A, streamed round a fly camera (`RfaStart`).
- `SandboxTest/`: the mounts alone under s&box's own Sandbox gamemode, set up as sbox-mounts' projects are: its README says what to try.
- `Check/`: compiles the projects against your installed s&box, runs s&box's code rules over them and reads every kind of file the
  mounts use. s&box isn't started. `Check/Editor/` has scripts for an open editor.

## Try it

You need s&box and at least one of the games, installed through Steam.

1. Run `copy-mounts.ps1`. The test games run the mounts from their own code, which s&box allows in the editor only.
2. Open `TestGame/.sbproj` in the s&box editor. The games' assets are listed in the asset browser.
3. In play mode you walk Guerrilla's world, from Parker: the move keys, Shift to sprint, Alt to walk, Ctrl to crouch, Space to jump, the right
   mouse button to aim and C to change shoulder. 1 to 9 choose a weapon, the left mouse button uses it, E hits with it and R reloads it (or sets
   off the charges). F flies: then Shift is faster, Space and Ctrl go up and down, and 1 and 2 start in Parker and in Dust. In the console,
   `rfg_weapon <name>` takes a weapon (alone it lists them), `rfg_give` gives ammunition (`rfg_give <name>` a weapon, `rfg_give all` every one),
   `rfg_home` goes back to the start, `rfg_walk parker` or `rfg_walk dust` starts there, `rfg_sound <name>` plays a sound (the names are in `mount://rfg/sounds.txt`),
   `rfg_effects` lists what runs near by, `rfg_fov` sets how wide the camera sees (45 to 85),
   `rfg_weapon_wheel_time` sets how many seconds the weapon wheel stays up after you change weapons (3 unless you change it, Guerrilla's is 1; it is saved)
   and `rfg_edition rfgr` changes to Re-Mars-tered
   (`rfg` changes back).
   `rfg_vehicle <name>` puts a vehicle before you (without a name it lists them): E gets in and out, then the move keys drive, Space is the handbrake,
   C changes how far off the camera is and Shift is the horn.
   Tab opens the world map: the move keys scroll it, Page Up and Page Down zoom (on the minimap too), the left mouse button centres it,
   the right one places a waypoint and Space goes back to you. Tab or Escape closes it.
   `rfg_effect_brightness` makes every effect brighter or dimmer (1 is as they are), and `rfg_effects_shown` lists the effects you see.
   `rfg_terrain_voxels 1` turns on ground that blasts dig craters and tunnels into, in one zone: ours and experimental, as Guerrilla's ground
   never changes, so it is off unless you turn it on (`TestGame/VoxelTerrain.md`).
4. For Armageddon, open `RfaTest/rfa_mount_test.sbproj` instead. In play mode you fly over its first level with the same keys as F above;
   `rfa_start` takes you back to where the mission starts.

To work on the mounts alone, open `GeoMod/.sbproj`. To see them in Sandbox with all three games, open `SandboxTest/.sbproj`
(`SandboxTest/README.md`).

## Check your changes

```
dotnet format whitespace GeoMod/Code --folder
cd Check
dotnet run -- "<s&box folder>" "<Guerrilla folder>" ..
```

The Guerrilla folder is either edition's; Re-Mars-tered takes several minutes.
