# Voxel terrain: ours, experimental, off by default

Guerrilla's ground never changes: only its buildings (`rfg_mover`s) break. This is a prototype of ground that blasts dig into, for one zone of
the test game. It is our own work, not the game's, and it stays off unless you turn it on, so the faithful behaviour is still the default.

## Try it

| Console | What it does |
| --- | --- |
| `rfg_terrain_voxels 1` | Turns it on. Off (0) is the default. |
| `rfg_terrain_voxels_zone terr01_07_09` | Picks the zone. If you leave it empty, it follows the camera: another zone becomes voxels once the camera is 32 m inside it, and the one before goes back to the mounted ground, without its craters until the camera comes back. (At first it kept the zone it started in, so after a teleport to Dust nothing could be cut.) |
| `rfg_terrain_voxels_crater 0.5` | A blast's crater radius, as a share of the blast's radius in `explosions.xtbl`. |
| `rfg_terrain_voxels_cut 3` | Cuts a 3 m sphere where the camera looks, with no blast and no effects. |
| `rfg_terrain_voxels_stats` | Logs the pieces, their vertices and memory, and how long making them took. |
| `rfg_terrain_voxels_clear` | Forgets every cut and builds the zone's ground again. |

Every explosion (`Explosions.GoOff`) also cuts a crater. Each rebuild writes one line to the log, like this:
`voxel terrain: 2 columns and 1 blocks in 3.1 ms (field 0.1, mesh 1.0, draw 1.2, collider 0.8); ...`.

Guerrilla's explosion radii give these craters at the default share of 0.5: player grenade 0.5 m (1 m blast), grenade 0.75 m (1.5 m), remote charge 1.5 m
(3 m), rocket 1.8 m (3.65 m), tank shell 2.5 m (5 m), vehicle bomb and mortar 5 m (10 m). A crater is never smaller than 0.5 m or larger than
12 m. A blast whose sphere doesn't reach the ground, for example one on a roof, leaves no crater.

## How it works

The code is in `Code/VoxelGround.cs` (the geometry, with no scene, so it can be timed outside s&box) and `Code/VoxelTerrain.cs` (the system).

- **Untouched ground** is a mesh of the zone's height grid (`ZoneData.Heights`: 512 × 512 samples 1 m apart in Guerrilla's zones). It is
  built in 64 m blocks, 8 × 8 per zone, each with its own static mesh collider. Once all of them are built, and one second has passed for their
  meshes to reach the GPU, `WorldStreamer` hides that zone's mounted ground models and drops their colliders (`WorldStreamer.GroundReplaced`).
- **Edits** are spheres, kept per zone as a centre and radius from the zone's corner (16 bytes each). Only this list is kept. It survives the
  zone streaming out, and the zone's ground is rebuilt from it when the zone streams back in.
- **Chunks** are 16 m columns, 4 × 4 to a block. A column that a cut comes within its radius + 2 m of is built separately from its block,
  and the block is rebuilt without it. Inside that column, the 1 m squares within the cut's radius + 2 m become voxels. They sample
  *ground height − cuts* every 0.5 m (`d = max(z − h(x, y), r − |p − c|)`, solid below 0; the max is smoothed within 0.75 m, see What visibly
  breaks) and are remeshed by **marching tetrahedra**, so they can have overhangs and tunnels. The rest of the column stays plain height-grid squares. Each column gets its own mesh and collider.
- **No gaps:** the voxel grid is the height grid split in two. Between samples, `h` is the same pair of triangles the plain mesh draws, and a
  cut has no effect more than 1 m outside its sphere, so where voxels meet plain squares the surface runs exactly along their edge. Each
  surface point is computed from whole-number sample positions, and from the lower sample first, so two columns produce the same points where
  they meet. Normals come from the same smoothed slopes on both sides.
- **Height lookups (what I chose):** `ZoneData.HeightAt` still returns the file's height grid. `WorldStreamer.HeightAt` (through
  `WorldStreamer.GroundLowered`) returns *the highest ground left in that column, seen from above*. Where a cut breaks through the surface, that
  is the crater's floor. Where a cut is wholly underground, which is a tunnel, it is the untouched ground above it. A height grid can't
  describe a tunnel, and anything that asks for "the ground here" (spawns, the player's "is the zone there" check, buildings' anchoring) wants
  the surface you'd land on from above. Tunnels exist only in the meshes and colliders.

## Look

Voxel columns and plain blocks share one material per zone, `Assets/shaders/rfg_voxel_ground.shader`, which is ours. It takes the same inputs
as the mount's `rfg_ground.shader`, filled by the new `GuerrillaMount.GroundMaterial( zone, shader )`. It applies the zone's four ground
layers by its blend map, as Guerrilla does, but each layer is projected from three sides (triplanar), weighted by the surface normal raised to
the fourth power. Below about 30° that is almost entirely the top projection (90% at 30°), so flat ground looks as it does in Guerrilla.
Faces steeper than about 45° to 65° blend into the zone's first cliff texture, projected the way `rfg_ground.shader` projects cliffs. Beyond
250 m, everything fades to the zone's far colour map, as the mount's ground does.

Tried in play on 2026-12-06 (craters, and a tunnel dug through a hill with the rocket launcher), the texturing is good enough: matching
Guerrilla's layered ground more closely isn't planned. What still differs, and what matching it would take:

- **Roads are missing from the whole zone.** They are separate meshes inside the mounted ground models, which are now hidden. Getting them
  back means drawing the road meshes alone, for example through a `ground/<zone>_n.vmdl/roads.vmdl` child loader, and dropping the road
  triangles over columns with voxels, or cutting them by the same spheres.
- **Cliffs appear on every steep face, always using the zone's first cliff material.** Guerrilla shows a cliff only where its sub-zone meshes
  carry a "shown" value per vertex (`TexCoord4.y`), with a cliff material per render block. Matching that means sampling those values onto the
  height grid, or keeping the mounted mesh for untouched blocks (see Next steps).
- **The plain mesh follows the Havok height grid, not Guerrilla's drawn `ctmesh` ground.** The two are close but not identical, so a hill's
  outline can shift by a few centimetres where the zone meets its neighbours, which are still the mounted meshes.
- **Inside a crater, the blend map is read from above.** A crater wall gets the layer that lay on the ground over it. Real layers by
  depth (dirt, then rock) would need a few more textures and a depth term in the shader.
- The triangles' winding matches the mount's ground: all 39,100 triangles of `terr01_07_09_4` face up the same way in s&box's axes.

## Cost

### In s&box

Measured on 2026-12-06 in the editor's play mode, in Parker (`terr01_03_12`), from the log line each rebuild writes and from
`rfg_terrain_voxels_stats`:

- **Turning it on:** the zone's 64 blocks took 227 ms in all, spread over frames: 24.6 ms for models and scene objects and 150.9 ms for
  colliders, so about 2.4 ms of collider per block. Two frames were slow when it turned on, 76 ms and 129 ms. Those are untimed so far; the
  likely causes are the first material and texture creation, the slope pass over the whole height grid, and the first JIT.
- **Per blast**, on a hillside:

  | What it remade | Total | Field | Mesh | Draw | Collider | Vertices / triangles |
  | --- | --- | --- | --- | --- | --- | --- |
  | 2 columns (most blasts) | 2.7–5.6 ms | 0.3–0.6 | 1.0–3.0 | 0.2–0.3 | 1.1–1.7 | 2.6k–4.0k / 4.6k–7.4k |
  | 4 columns and 1 block (4 m cut) | 14.0 ms | 1.2 | 4.7 | 0.7 | 7.0 | 15.9k / 30.2k |
  | The first blast (JIT) | 11.8 ms | 3.8 | 1.7 | 0.4 | 4.5 | 5.8k / 10.9k |

  The collider (Box3D cooking the triangle mesh) is the largest share on the main thread, about 40–50%. Meshing is next.
- **Per blast, with field and mesh on a worker** (next steps, 2), same place, a series of blasts: 5.6–10.6 ms on the main thread, of which
  4.9–9.3 ms collider, after 10.5–22 ms on the worker. The slowest frames during the blasts were 13.2–19.8 ms; with nothing happening, the
  slowest was 15.3 ms and the mean 11.1 ms. So a blast no longer stands out from the editor's own noise.
- **Memory**, from the stats: 64 blocks, about 22.9 MB to draw and 9.2 MB in colliders. 4 columns with voxels after 8 cuts: 1.07 MB to draw
  and 0.43 MB in colliders.
- **Checked:** a 4 m cut lowers `WorldStreamer.HeightAt` by 4.00 m at its centre, and a trace down hits the new collider 3.99 m below the old
  ground. The shader compiles with no errors. Craters, caves and overhangs show with the cliff texture on their walls.

### Offline

These were measured outside s&box. The bench (kept in this session's scratchpad, not on the branch) compiles `VoxelGround.cs` with
a stand-in `Vector3` against .NET 10 in Release, and reads the real heights through `Check`'s readers. It ran on the user's PC with the JIT
warmed up. The zones are Parker's, `terr01_03_12` (332 m of relief, with cliffs), and Dust's, `terr01_07_09` (159 m). These numbers cover
sampling and meshing. Building the model and scene object and cooking the collider happen in s&box only. `rfg_terrain_voxels_stats` and the log
line per rebuild report them in play, under `draw` and `collider`.

**Per blast** (the columns the crater reaches, then the blocks they leave), on the main thread:

| Crater | Dust: columns, CPU ms | Parker: columns, CPU ms | Triangles made (Dust / Parker) |
| --- | --- | --- | --- |
| 1.5 m (remote charge) | 1 column, 0.4 + block 0.6 | 2 columns, 0.6 + block 0.5 | 2.3k / 2.7k |
| 4 m (vehicle bomb is 5 m) | 2 columns, 1.2 + block 0.4 | 4 columns, 7.8 + blocks 0.7 | 7.1k / 17.3k |
| 6 m, on a column's corner | 4 columns, 2.2 + block 0.5 | 4 columns, 6.4 + block 0.3 | 13.1k / 32.2k |
| 3 m sphere 10 m underground (tunnel) | 4 columns, 1.8 + block 0.3 | 1 column, 1.7 + block 0.4 | 10.4k / 9.6k |
| 40 craters in one spot, the last one | 4 columns, 13.9 + block 0.3 | 2 columns, 32.9 + block 0.3 | 26.6k / 48.5k |

- About 85% of the time goes to meshing, not sampling. Steep ground costs the most, because a cliff crosses many voxels vertically.
- The 40-in-one-spot case is the worst: about 33 ms on the cliff, which is a visible hitch.
- **Whole zone, on stream-in:** 64 blocks, 269k vertices and 522k triangles, about 30 ms of CPU to mesh. It is spread at 3 ms a frame, plus
  each block's model and collider. Replaying cuts adds the per-blast figures above.

**Memory per voxel column** (one column built separately, plain squares included):

- GPU vertex and index buffers: 64 bytes per vertex (`GroundVertex`) and 4 bytes per index. Typically 30–600 KB, and up to 2–3 MB for a column
  on a cliff with many craters.
- Collider: at least 12 bytes per vertex and 12 per triangle, plus Box3D's own tree, so about 20–30% of the GPU figure.
- The sample field is temporary, 4 bytes a sample, freed after meshing: 1–140 KB typically, 714 KB in the worst column measured.
- Kept on the CPU: nothing but the cut list. Positions and indices are dropped once the mesh and collider are made.
- A plain block is 4.2k vertices and 8.2k triangles, about 358 KB to draw. The whole zone's plain ground is about 23 MB to draw, more than
  the mount's ground models, which use fewer triangles on flat land.

**Triangle count:** marching tetrahedra makes about 9 triangles for each voxel the surface crosses, roughly 4 times what marching cubes or
surface nets would. That is the main reason voxel columns are heavy. It was chosen because it needs no case tables, and the bench showed it
leaves no cracks: in every test, no open edges away from the plain ground, seams within 0.2 mm, and no edge used twice in the same direction.

## What visibly breaks

- **Rocks** (`ZoneData.Thing.Rock`, Guerrilla's boulders) **settle** once a cut takes the ground from under them (`VoxelTerrain.Rocks.cs`).
  Of five places under a rock (its middle and four round it), at least three must still have ground up to its bottom, or within 0.3 m of how
  it was. Otherwise the world lets go of it (`WorldStreamer.TakeRock`). The ground under it before and after is fitted with a plane over
  5 × 5 places, and the rock is turned from one to the other (at most 40°) and lowered with it. It is seen to fall there over up to 1.5 s, and
  is solid again with its own collision where it lands. Only a later cut that reaches it moves it again. Rocks wider than 12 m are outcrops
  and stay. A settled rock goes when it is 600 m away or the option is turned off; when its zone comes back, it settles again from where
  the file has it.
  - First, a let-go rock was a moving physics body with a hull round its collision. In play it was thrown out of the ground: Guerrilla's
    rocks stand half buried, so a body let go there starts inside the slope, and one landed 4 m higher and 14 m away. Settling avoids that.
  - Tried in play on `pkr_rock_cover_lg_01` (9 × 9 × 4.5 m): a crater under one side dropped it 4.4 m and turned it about 40° into the crater
    over 1 s, then it was solid. A 10 m tall rock buried deeper stayed for a crater beside it.
  - Again on that rock: a 6 m crater at the surface beside it left it standing. It is buried 3–5 m, and the ground after the cut
    (14.2–17.8 m) was still above its bottom (12.5 m) at all five places. A 6 m cut 2 m above its bottom dropped it 6.7 m and turned it the
    full 40° over 1.2 s. It was solid then, and stayed exactly there for the next 3 s with no new cut (it had drifted once, before a rock
    was only settled again for new cuts).
- **Buildings** hold on to the ground their pieces stand on when they are made (`Structure`'s `stands`, WorldStreamer's `OnGround`).
  Once the ground a cut changed is solid, the pieces near it that stood on the ground as the file has it, and no longer reach it as the cuts
  left it, let go of it (`VoxelTerrain.Buildings.cs`, `Structure.LetGo` in `Engine/Code/StructureGround.cs`). The building then settles as
  after a blast: what no longer leads to the ground comes loose and falls into the crater. What stands on a rock or another building isn't
  let go, since it never stood on the ground. A slab undermined on one side still hangs from the rest, unless Guerrilla's stress rules break
  it. Before, a slab stayed floating over a crater dug under it. Tried in play on `0105catwalks` (3.3 × 3.6 m, 14 pieces, 8 on the ground):
  a 4.7 m crater under it let go of all 8 within 0.1 s, and its pieces fell 4.3 m into the crater and lay still.
- **Undergrowth** (grass and small rocks): the mount makes one model per ninth of the zone, placed on the original ground, so it floated over
  craters. While our ground is drawn, the world hides that (`WorldStreamer.GroundReplaced`). `VoxelTerrain.Growth.cs` draws the same pieces,
  placed as `UndergrowthLoader` places them, per 64 m block within the world's `GrowthWithin` (80 m) of the camera. It leaves out any piece
  whose ground a cut lowered by more than 0.15 m: the blast blew it away. A block a cut reaches is remade at once. Nothing grows back in
  craters. Not tried in play yet.
- **Roads** vanish from the whole zone while the option is on (see Look).
- **Loose props and bodies** resting where a crater opens drop as soon as the collider is swapped. Their colliders can't be inside the new
  ground, because cuts only remove ground.
- **Distant LOD:** past 550 m the zone unloads and its far model (`zones/<zone>.vmdl/far_n.vmdl`) shows the uncut ground. While the zone is
  loaded, our ground is drawn at every distance and the far model stays hidden. Landmarks are unaffected.
- **Zone borders:** a crater that reaches over the edge only cuts this zone. The neighbouring zone keeps its mounted ground, which leaves an
  upright wall at the border. The voxel zone's plain edge also follows the height grid rather than the neighbour's drawn mesh.
- **Switching over:** while the zone is being built (about 1 s at 3 ms a frame), and for one more second, our ground and the mounted ground
  are both drawn, which can flicker (z-fighting). A piece a blast remade keeps its predecessor drawn for 0.1 s (`RemadeShowFor`), because new
  meshes take a few frames to reach the GPU; the uncut predecessor hides the crater meanwhile. It was 1 s at first, which made craters show
  late. In play, craters now show quickly. If the sky shows through a new crater for a moment, 0.1 s is too short.
- **Floating bits and rim flaps** (seen in play): where a cut's wall meets the ground at a shallow angle, the ground left between them is
  thinner than a voxel and broke up into flaps and slivers. The ground and each cut are now blended within 0.75 m (`Round`, a smooth
  maximum), which rounds the crater's rim and removes lips thinner than about 0.4 m. Solid samples that touch nothing reaching the column's
  sides or bottom are also made air (`LeaveOutFloating`). The offline bench found no such samples in its craters, so a flat slab seen
  floating at a crater's edge may instead be one of the undergrowth's small rocks (above); that isn't confirmed yet.
- **Navigation:** s&box's NavMesh is off in the test scene. If it is turned on, it includes static bodies but isn't rebuilt when a collider
  changes. Guerrilla's own navigation data, which only Armageddon's mount reads so far, wouldn't know about craters either. Pathing across a
  crater needs the affected tiles regenerated, or a crater added as an obstacle.
- **Sound and effects** work: a trace that hits our ground gets the zone's ground material (`MaterialAt`), as before.
- **Not saved, by choice.** The user decided (2026-12-06) that a saved game doesn't keep the terrain: every load starts with the ground as
  Guerrilla has it. Cuts last only while the scene does, so a zone that streams out and back in keeps its craters. Not synced over the
  network either; the cut list would be the thing to send.

## Next steps

1. **Find the two slow frames at switch-on** (76 ms and 129 ms, untimed). Wrap `Begin` in `Slow.Time`, and build the material and slopes
   ahead of time. The zone's build budget also doesn't count a block's 2.4 ms collider until after it's made.
2. **Sampling and meshing are on a worker thread now** (`VoxelTerrain.MakeApart`): what blasts changed is sampled and meshed with copies of
   the cut list, and drawn and made solid the frame it's done, all at once. Cuts that land meanwhile wait for the next round. In play, big
   blasts had cost 20–30 ms of the frame, about 60% of it field and mesh; what's left on the main thread is the model and the collider,
   5.6–10.6 ms (see Cost). Next, cut the collider's cost: fewer triangles (step 3), or smaller columns for colliders.
3. **Marching cubes or dual contouring** instead of tetrahedra, for about a quarter of the triangles. Keep the same seam rules: vertices on
   the grid's edges, computed from the lower sample first.
4. **Keep the mounted ground where nothing is cut.** Draw the mount's ninths, with their roads and cliffs, until a cut reaches them, or clip
   them in the shader by the cut spheres. Only then switch that area to our ground. This is mainly for the roads, and it would also make
   switching on cheaper.
5. **Buildings over holes:** pieces let go of the ground a cut took (see What visibly breaks). Left: a building first made after the cut
   still anchors its lowest pieces whatever is under them (`GroundReach`).
6. **Neighbouring zones:** let a cut mark columns in every loaded zone it reaches, which means more than one zone becomes voxels.
7. **Network the cut list** (not saving it: each load starts fresh), and replay it in the far model, for example by cutting the far mesh's
   vertices with the spheres, so craters still show from afar.

## Files

- New: `TestGame/Code/VoxelGround.cs`, `TestGame/Code/VoxelTerrain.cs` (with `.Growth.cs`, `.Rocks.cs` and `.Buildings.cs`), `Engine/Code/StructureGround.cs` (`Structure.LetGo`, a file of its own so that it merges with other work on `Structure`), `TestGame/Assets/shaders/rfg_voxel_ground.shader` (`.gitignore`
  now lets this one shader through, while the shaders copied by `copy-mounts.ps1` stay ignored), and this file.
- Hooks, a few lines each: `WorldStreamer.GroundReplaced` and `GroundLowered` (`Engine/Code/WorldStreamer.cs`), which `GuerrillaHooks` sets,
  and `WorldStreamer.Rocks` and `TakeRock`; while replaced, the world's undergrowth is hidden too;
  one call in `Explosions.GoOff`; and `GuerrillaMount.GroundMaterial( zone, shader )`, plus a shader parameter on `NewGround`
  (`GeoMod/Code/Guerrilla/GuerrillaMount.cs`). Nothing in GeoMod or Engine depends on the test game.
