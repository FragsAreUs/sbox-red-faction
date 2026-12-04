# s&box mounts for Red Faction

An unofficial fan project. Mounts that let [s&box](https://sbox.game/) load Red Faction: Guerrilla and Red Faction: Armageddon
from your own Steam installs, and a test game that uses them. It ships none of the games' files, and it isn't made or endorsed by
the owners of Red Faction or by Facepunch.

The aim is a pull request to [sbox-mounts](https://github.com/Facepunch/sbox-mounts), so the code follows that repo's layout and
s&box's [contribution guidelines](https://github.com/Facepunch/sbox-public/blob/master/CONTRIBUTING.md).

## Supported games

✅ supported · ⚠️ partial · ❌ not supported

| Game | Ident | Maps | NPCs | Weapons | Models | Anims | Sounds | Materials |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| [Red Faction: Guerrilla Steam Edition](https://store.steampowered.com/app/20500) | `rfg` | ⚠️ | ❌ | ❌ | ⚠️ | ⚠️ | ✅ | ✅ |
| [Red Faction: Guerrilla Re-Mars-tered](https://store.steampowered.com/app/667720) | `rfgr` | ⚠️ | ❌ | ❌ | ⚠️ | ⚠️ | ✅ | ✅ |
| [Red Faction: Armageddon](https://store.steampowered.com/app/55110) | `rfa` | ❌ | ❌ | ❌ | ⚠️ | ⚠️ | ❌ | ⚠️ |

- **Guerrilla:** 146 characters with their skeletons, heads, clothes and the commonest of their animations, and how the clothes swing. 614 buildings with their pieces, hulls and links, 123 rocks, 102 zones: what stands in them, their ground near by in 918 pieces (its
  layers, cliffs and roads, solid), the grass and small rocks on it, and all of it from afar. And
  2,380 textures, and 1,902 sounds with the lists they are played by (how loud, how far, how often, what steps sound like). 74 vehicles in parts, with the list of the 130 that use them and all
  their numbers. The test game turns zones into a world and breaks buildings, its loose props fall and are pushed; the mount has no scenes of its own yet.
- **Guerrilla Re-Mars-tered:** the same of its own files, at `mount://rfgr/`: 146 characters, 582 buildings (the other 32 are multiplayer's, in containers the mount doesn't
  look into), 122 rocks, 102 zones, 918 pieces of ground, 2,395 textures and 1,902 sounds. The test game uses either edition's.
- **Armageddon:** 55 characters with their skeletons and clothes (82 models with their variants), and how the clothes swing, the commonest animations of 43 of them, and 1,189 textures besides
  the 50 its people share (hands, eyes, teeth). The test game has an alien that walks.

## What is where

- `GeoMod/`: the mount project for both games.
  - `Code/Formats/`: the archives, tables, materials and textures both games share. `Code/Characters/`: their characters. `Code/GeoModMount.cs`: what
    their mounts share.
  - `Code/Guerrilla/`, `Code/Armageddon/`: each game's mount, file formats and loaders.
- `TestGame/`: buildings that break (`BreakableBuilding`, `Structure`), a world that streams (`WorldStreamer`), a walking alien
  (`AlienWalker`), Guerrilla's player on foot with its camera (`GuerrillaPlayer`, `GuerrillaCamera`), its loose
  props (`PushedProp`), its vehicles (`GuerrillaVehicle` and `Vehicle...`), its animations (`AnimationMixer`), its sounds (`GuerrillaSounds`, `PersonSounds`, `Surroundings`, `Wind`), what
  runs on its machines, lamps and news kiosks (`EffectSystem`, `Kiosks`), its weapons in the hand (`PlayerWeapons`, `WeaponHud`) and a camera
  to fly round with (`FlyCamera`).
- `Check/`: compiles both projects against your installed s&box, runs s&box's code rules over them and reads all the kinds of
  Guerrilla's files the mounts use. s&box isn't started. `Check/Editor/` has scripts for an open editor.

## Try it

You need s&box and at least one of the games, installed through Steam.

1. Run `copy-mounts.ps1`. The test game runs the mounts from its own code, which s&box allows in the editor only.
2. Open `TestGame/.sbproj` in the s&box editor. The games' assets are listed in the asset browser.
3. In play mode you walk Guerrilla's world, from Parker: the move keys, Shift to sprint, Alt to walk, Ctrl to crouch, Space to jump, the right
   mouse button to aim and C to change shoulder. 1 to 9 choose a weapon, the left mouse button uses it, E hits with it and R reloads it (or sets
   off the charges). F flies: then Shift is faster, Space and Ctrl go up and down, and 1 and 2 start in Parker and in Dust. In the console,
   `rfg_weapon <name>` takes a weapon (alone it lists them), `rfg_give` gives ammunition (`rfg_give <name>` a weapon, `rfg_give all` every one),
   `rfg_home` goes back to the start, `rfg_walk parker` or `rfg_walk dust` starts there, `rfg_sound <name>` plays a sound (the names are in `mount://rfg/sounds.txt`),
   `rfg_effects` lists what runs near by, `rfg_fov` sets how wide the camera sees (45 to 85) and `rfg_edition rfgr` changes to Re-Mars-tered
   (`rfg` changes back).
   `rfg_vehicle <name>` puts a vehicle before you (without a name it lists them): E gets in and out, then the move keys drive, Space is the handbrake,
   C changes how far off the camera is and Shift is the horn.

To work on the mounts alone, open `GeoMod/.sbproj`.

## Check your changes

```
dotnet format whitespace GeoMod/Code --folder
cd Check
dotnet run -- "<s&box folder>" "<Guerrilla folder>" ..
```

The Guerrilla folder is either edition's; Re-Mars-tered takes several minutes.
