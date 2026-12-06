# The mounts under s&box's Sandbox

A project that runs the Red Faction mounts under s&box's own Sandbox gamemode, with nothing of ours but the mount: what a player who has
the mounts and plays Sandbox sees. It is set up as sbox-mounts' projects are: a `mount` project whose code is the mount (`GeoMod/Code`,
copied into `Code/GeoMod`) and whose `ParentPackage` is `facepunch.sandbox`, so pressing play starts Sandbox's own scene. `Mounts` lists
`rfg`, `rfgr` and `rfa`. Nothing of `TestGame/` or `Engine/` is in it.

`GeoMod/.sbproj` is set up the same way; this project keeps that one as it will go to sbox-mounts, and lists Re-Mars-tered too.

## Open it

1. Copy the mount in: run `copy-mounts.ps1`, or copy `GeoMod/Code` (without `obj`, `bin`, `Properties` and `*.csproj`) to
   `SandboxTest/Code/GeoMod`, and `GeoMod/Assets/shaders` to `SandboxTest/Assets/shaders`. Do it again after changing GeoMod.
2. Open `SandboxTest/.sbproj` in the s&box editor. The first time, it may fetch Sandbox (`facepunch.sandbox`).
3. Press play. Sandbox starts on its default map, Flatgrass.

## What to try

Sandbox's keys: Q holds the spawn menu, C the context menu, V flies (noclip), the mouse wheel and 1 to 0 choose a weapon (the physics gun,
the tool gun), Z undoes.

- **The mounts:** in the spawn menu, the mounts tab lists each mounted game. One that isn't mounted yet has a button to mount it: Guerrilla
  takes a while. Its models are listed by folder.
- **People:** `characters/` (Guerrilla's and Armageddon's). A person spawns as a prop with its bodies and joints, so it should fall as a
  ragdoll: pick up a limb with the physics gun, drop it, shoot it. Look for limbs that bend the wrong way, stretch or shake, and clothes and
  heads that stay with the body.
- **Vehicles:** `vehicles/` (Guerrilla). They spawn as props, to push, throw and shoot. They can't be driven: the mount gives their
  models, not vehicles Sandbox can drive.
- **Weapons:** the weapons tab, under Red Faction: Guerrilla, lists its guns and the weapons that strike (the sledgehammer and its kinds,
  the gutter). Click one to hold it; right-click to put it in the world, or a gun in the hands of the NPCs you spawn. Guns take their
  magazine, rate, damage, spread and sound from weapons.xtbl, and the hammers their blows from melee.xtbl. Things to look at:
  - in first person Mason's arms hold it, moved by his own clips for that kind of weapon: a gun aimed from the hip, its shots,
    reloading, drawing it, and the hammers' two blows. Guerrilla is seen from behind him, so all of him but his arms is folded away,
    his eyes stay at the camera as the clips move his head, and with a gun he is turned so that it points where you look (B changes
    to third person). Look at whether the gun sits in his hands, and at the hammers' blows;
  - in third person, whether the grip sits in the hand and the barrel points ahead;
  - its own reticle from Guerrilla's HUD in place of Sandbox's crosshair, in Guerrilla's yellow and at its size on the screen,
    reacting as Guerrilla's does: it grows in once the weapon is drawn, turns red over an NPC hostile to you and green over a
    friendly one within the gun's Range_Red, goes faint while reloading or with the magazine empty, and flashes red when a shot or
    blow hits an NPC or player (the shotgun three times). Ours, as Guerrilla's don't on foot: it opens up as a gun fires, by as
    much as its shots stray further, and closes again over the gun's To_Spread_Min (not the shotgun, whose spread doesn't grow). Spawn a hostile and a friendly NPC to see the colours. The hip-fire one:
    Guerrilla's aiming-down reticle has nothing to show it in Sandbox;
  - each sits in the hotbar with Sandbox's own of its kind: the hammers and gutter with the crowbar, the pistol with the pistols,
    the rifles with the M4, the shotgun and scoped ones with the shotgun and sniper rifle;
  - the shot's sound, and the assault rifle's and enforcer's going on while they fire. As in Guerrilla, the one holding a gun hears
    its player's own sound, and everyone else hears its other sound from the muzzle (an NPC's shots fade with distance);
  - damage: Guerrilla's divided by 4, as its people mostly have 400 hit points and Sandbox's 100.

  Not yet: the launchers, grenades, charges, mines, the arc welder and the repair tool; ammunition beyond the magazine is endless.
  `weapons/` has every weapon's model, as props.
- **Props and buildings:** `buildings/`, `rocks/`, `foliage/` and the other folders of models. Buildings come whole, as props: their
  breaking is the test game's.
- **NPCs:** the NPC tab lists only NPC prefabs, and the mounts give none yet.
- **Maps:** the mounts don't give maps yet. `zones/` holds each zone's ground seen from afar, as a model.
- **The asset browser:** in the editor the mounts' assets are listed under each mount, as in the other projects.
