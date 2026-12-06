# Rocks and foundations that break (experimental)

Ours, not Guerrilla's: in the game its rocks and buildings' foundations never break. This note covers what they are in the game's files,
a prototype that cuts boulders into pieces the way buildings are cut, what that costs, and how the same would work for foundations.
The prototype is off by default: `rfg_rock_fracture 1` turns it on.

## What a foundation is

Foundations belong to the building. They are pieces in the building's own chunk file (`.cchk_pc`), flagged unbreakable (`0x20`). They are
not separate objects, and they are not part of the ground.

Checked over every `.cchk_pc` and every zone (`.rfgzone_pc`) with the mount's own readers:

- Of the 682 placed objects with 20 or more pieces, 251 have foundation pieces. A foundation piece here is one that is unbreakable, starts at
  or below the building's origin, ends less than 1.5 m above it, and is wider than it is tall. In 173 buildings these pieces cover at least
  half the footprint, and in 114 buildings at least 80%. The rest are mostly catwalks, doors, fences, signs and machines, which stand on posts
  or nothing.
- There are 1,933 foundation pieces. All of them are drawn, and 1,647 are linked to the building's other pieces. They are mostly concrete:
  Concrete-Strong 659, Concrete-Normal 577, Steel-SuperStrong 269, Steel-Strong 158, Stone-Normal 103. Their median thickness is 1.18 m,
  and 90% are thinner than 2.1 m. Most reach 1–2 m below the origin, into the ground.
- They are often big single pieces. The median area is 6 m², but 321 pieces are over 25 m², 73 are over 100 m², and the largest is
  709 m². Some examples: `0101landing_pad_small_a` has a 19 × 19 m pad, `0202garage_a` has a 29 × 20 m floor, and `0101ba` has a
  22 × 8.6 m slab.
- Only five chunk files are named like foundations, and they are buildings in their own right: two landing pads, `edf_turrent_foundation_a`,
  `ultor_lab_a_floor2` and `0105concretewalls`, which is placed 988 times. Objects named "base" are parts of buildings, such as the bases
  of `0102smokestack_a` and `0203high_rise`.

`Structure` already keeps foundations standing. An unbreakable piece's hold on the ground never wears down. A link between two unbreakable
pieces never breaks. `Blast` and `Cut` skip unbreakable pieces. A wall can break off its foundation, because a link between a breakable and
an unbreakable piece has finite strength, but the foundation itself never moves.

## What a rock is

There are 123 rock files (`.cstch_pc`, `mount://rfg/rocks/...`), placed 8,804 times by the terrain files. Every one of them is a single
object covering the whole file. None has breakable objects, pieces or links. Each one's collision is a single Havok `hkpMoppBvTreeShape`,
a triangle mesh, so there are no hulls to read. The mount uses the rock's drawn triangles as its collision.

Their meshes fall into two kinds:

- **Boulders.** 47 kinds, placed 7,742 times (88%), have closed meshes no longer than 26 m: `rock_cover` (2, 4 and 8 m), `rocks_lg`,
  `rockpile`, `pitrock`, `clumprock` and `largerock` (up to 25 m). Their origin sits at the ground, and they reach 0.1–1.3 m below it.
- **Shells over the terrain.** 76 kinds, placed 1,062 times, are open meshes: caps (whose second submesh covers a hole in the ground), blobs,
  spikes, cracks, overhangs, land bridges and two statues. They have no inside, so they can't be cut. The prototype leaves them whole. The
  two flat rocks of 37 and 68 m are closed, but too big to cut.

## The prototype

- `TestGame/Code/RockFracture.cs` does the geometry, using `System.Numerics` and no s&box. It scatters 8–30 points through the rock:
  `CountFor` gives 8 for a rock of 2 m and 30 for one of 8 m, and the points are seeded by the rock's name, so a kind is always cut the
  same way. Each point gets a Voronoi cell. For each cell:
  - The rock's triangles are clipped by the cell's planes, with every vertex attribute interpolated.
  - Each plane the cell was cut by gets a cut face. This is the convex outline of where the surface meets the plane, drawn with the rock's
    most-used material, with UVs laid flat at the rock's own texture stretch.
  - The piece's hull is its clipped corners, cut faces included.
  - Two pieces are linked by the area of the face they were cut apart on. A piece cut off by a hollow is linked to its nearest neighbour.
- `TestGame/Code/FracturedRocks.cs` cuts each kind once, on a thread, when the first rock of that kind comes within the streamer's solid
  range, and keeps the result. It builds the piece models and writes the pieces in the same format the mount uses for buildings
  (`PieceData.cs`): one group holding all the pieces, which is the rock drawn whole. The material is `rfg_materials.xtbl`'s Stone-Normal
  (250,000 a square metre, 2,500 kg/m³), and hulls are reduced to at most 42 corners with `CollisionShapes.Fewer`.
- Two hooks in `Engine/`:
  - `WorldStreamer.RockPieces`: when it gives a rock's pieces, the rock goes through `Solidify` the way a building does. When it gives no
    task, the rock is solid as its model, exactly as before.
  - `WorldBuilding.Models`: the building's groups and pieces are drawn with models from this function instead of the mount's.
  - `WorldBuilding.Sturdy`, set for rocks: loose parts, the rock's own or anything else's, hit what stands of it as they would the ground
    and don't go through it, vehicles don't break it, nothing weighs on it by lying on it, and it isn't tested for its own weight or for
    tipping. Only explosions break a rock, and what they cut off from its core falls. See "In s&box" for why.
  - `WorldStreamer.AnchorsOf` gives a rock no anchors, so its cut's flags decide, and `WorldStreamer.Rocks` (the voxel terrain's) leaves
    out rocks that are structures.

  `GuerrillaHooks` sets `RockPieces`. With the ConVar off it returns no task, so nothing changes.

Once a rock is a `WorldBuilding`, much of what buildings already do applies to it: explosions (`WorldDamage`), loose parts and how they
fall, heaps, debris limits, and staying broken while its zone is loaded. Stone-Normal takes no damage from bullets or blows.

What holds a rock on the ground is chosen when it is cut. Of the pieces in the bottom tenth of the rock, the quarter nearest its middle hold
it, and they are unbreakable (`0x20`), as a building's foundation is. Every other piece is flagged never to hold the ground (`0x04`), so it
stands by its links. A charge at a rock's side breaks off what is near, and the core stays as a stump. Two other ways failed in the editor:

- Every bottom piece holding: a flat rock's pieces all reach its bottom, and `Structure` ignores link damage to a big piece that holds the
  ground (over 3 m or 10 m³) until its hold wears down. Its hold is 250,000 times its footprint in m², so nothing ever came off.
- A breakable core: loose pieces falling on it beat its hold, and then the whole rock came apart.

Results over all 47 kinds, offline with the mount's readers on the real files (a scratch bench, not in the repo):

- 8–30 pieces for each kind, with every piece linked into one whole.
- In 45 of the 47 kinds, the pieces' volumes add up to the rock's within 0.5%, and every piece's triangles face out. The other two are
  small pit rocks placed four times in all: `dust_pitrocka` (2% over, 3 pieces wound inward) and `dust_pitrockc` (4% over, 1 piece).
  Their cuts run across hollows, where a convex cut face spans more than the rock does.
- Strength works out. A remote charge's structural damage is 22,500, and `Structure` takes off 15 times that, scaled by nearness and the
  link's area. On a typical 0.25 m² link that is up to 84,000, against the link's strength of 62,500, so a charge breaks the links in its
  reach. A 25 m clump rock's links are 2.6 m² on average, so they take about two charges.

## In s&box

Tried in the editor round Parker, with remote charges set off on the nearest rocks.

- About 80 rocks within the streamer's solid range become structures; their 8 kinds are cut in 100–180 ms each (wall time, eight at once
  on threads, reading the chunk file included), and their models are made in 0.5–3.4 ms each on the main thread.
- Guerrilla's rules for buildings don't fit pieces this heavy. A rock's pieces are 15–35 t, against a building's few hundred kilograms,
  and these went wrong in turn:
  - A piece that fell off hit the rock with 2–10 times a charge's damage, so every link broke and the rock came off piece by piece.
  - What lies on a piece is found by boxes (`WorldBuilding.LiesOnIt`), and a rock's pieces' boxes overlap. So a piece that had just come
    loose weighed its full 20 t on its neighbours, and stress and tipping pulled the rest off.
  - A part of 20 t or more moving at 2 m/s or faster goes through what stands (`WorldBuilding.Through.cs`), breaking each piece in its way
    with `Structure.Damage`. Every loose rock piece is that heavy, and rocks lie in each other and in buildings, so one charge broke 44 of
    74 rocks round Parker within 2.5 s, and 52 of 99 buildings within 20 s.
  - With no charge at all, nearly every rock and half the buildings were broken a few seconds after loading. A rock of 25 pieces hangs on
    the 2–4 that hold it, so the weight test (`StructureStress`) found it overloaded (strain 1.0 on `pkr_clumprock01_b`), and the tests
    that follow a strained structure wore it down to 3–8 pieces. Its pieces then went through the next rocks and buildings, as above.
  - A vehicle that rams a piece that stands breaks it (`WorldBuilding.Struck`), and traffic drives round Parker.

  `Sturdy` answers all of these: nothing loose and no vehicle damages a rock, nothing weighs on it or goes through it, and it isn't tested
  for its weight. A rock lies on the ground as one solid, so only what an explosion cuts off from its core falls. Guerrilla's rocks never
  break at all, so a rock that only explosions break is still more than the game does.
- With `Sturdy`, after merging main's buildings (ties, world anchors) and voxel terrain:
  - Nothing breaks at load: 0 of 91 rocks and 0 of 154 buildings broken 40 s after play started, with the player removed.
  - One charge on a rock broke that rock and nothing else: 20 s later, 1 of 91 rocks and 0 of 154 buildings were broken.
  - A charge on four rocks took off 4, 7, 3 and 1 of their 25 pieces; each core stayed. The worst frame in the 4 s after each was
    13–19 ms, except for the first explosion after a recompile, which spent 823 ms outside the game's own timed code.

## Cost

Measured offline, in Release, on one thread:

| | 2 m cover rock | 8 m cover rock | 25 m clump rock | 5 m rock pile (most triangles) |
| --- | --- | --- | --- | --- |
| Pieces, links | 10, 23 | 27, 71 | 28, 71 | 15, 42 |
| Cutting | 1.0 ms | 2.7 ms | 3–12 ms | 9.5 ms |
| Triangles (whole → cut, of which cut faces) | 776 → 1,656 (336) | 776 → 2,329 (605) | 612 → 2,001 (475) | 2,094 → 4,921 (565) |
| Vertices of all pieces | 3.8 k | 5.1 k | 4.4 k | 11.4 k |

- **Each kind:** cutting takes a median of 2.7 ms and at most 14.6 ms, and all 47 kinds take 178 ms between them. This runs on a thread,
  once per kind. The models come to roughly 4–11k vertices, about 0.3–0.8 MB with their indices, kept per kind and shared by every rock of
  that kind. Building the models runs on the main thread: 0.5–3.4 ms per kind in the editor (`FracturedRocks` logs it once per kind).
- **Each rock placed:** 10–30 hulls of up to 42 corners on the zone's static body, where before there was one triangle mesh. Those hulls
  go through the same per-frame budget as buildings' (half the streamer's 3 ms). There is also a `WorldBuilding`. A broken rock is drawn as
  its pieces, which adds 2–3 times the whole rock's triangles while it lies in pieces. Loading round Parker with rocks cut showed no slow
  frames of their own beyond the hull budget's.

### Cut when loaded, or on the first hit?

Cut each kind ahead of time, on a thread, as the prototype does. Cutting on the first hit would put the cut, about 20 model builds and the
change from one mesh to hulls into the frame that is already the busiest: the explosion's, with its effects and everything else it breaks.
The links also have to exist before the blast's damage can be worked out.

The one thing worth delaying is the per-placement part. Most rocks are never hit, but each one near the player pays for 10–30 hulls. A
next step could keep each rock's single mesh until a blast's crumble radius reaches it, then swap in its structure, whose cut is already
made, before applying the damage. The streamer already finds what a blast reaches, so that would take a small hook in `WorldDamage`.

## Foundations the same way

Foundations already have pieces and links. To let them break:

1. Behind a ConVar, give foundation pieces their material's strength and hold instead of `0x20`'s infinite ones. This would be one
   condition where `Structure` reads the flags, or a rewrite of the flags when the piece file is read.
2. Cut the big ones, the 321 pieces over 25 m², with `RockFracture`, using the piece's own mesh (`object_uid.meshes`, which `PieceMeshes`
   reads) and its hull. Each cell replaces the piece in the `PieceFile`. The old piece's links to its neighbours are shared among the cells
   whose boxes touch each neighbour, split by the area that touches. A building piece's mesh isn't always closed, so cells would fall back
   to their clipped hull where the mesh has gaps.
3. Foundations are what holds a building to the ground, so breaking one breaks the building's hold under it. Then the stress rules
   (`StructureStress`) decide what stays up. Without that, a whole building would drop off a cut foundation.

## With the voxel terrain

The voxel terrain (`rfg_terrain_voxels`) drops and tilts boulders over a crater, then makes them static. That's because releasing a whole
half-buried rock as one body threw it out of the slope. It finds them through `WorldStreamer.Rocks`, which leaves out rocks that are
structures. A cut rock doesn't need dropping: the voxel terrain lets go of the pieces of a building whose ground a crater took
(`Structure.LetGo`), and a cut rock is one. What no longer leads to the ground then falls, each piece a small convex hull, and the rest
stays static.

## Next steps

1. Swap on hit, as described above: it would also keep rocks that are never blasted out of `WorldBuilding`'s per-frame work.
2. Tune how much one charge takes: 1–7 of a big rock's 25 pieces now. A multiplier on Stone-Normal's strength would do it.
3. Let loose rock pieces break buildings less: a 20 t piece thrown by a blast goes through whatever building is in its way.
4. Heaps: a cut rock's loose pieces are drawn one by one, as heaps are built from the mount's piece meshes, which a cut rock hasn't got.
5. Use a darker "inside" look for the cut faces: the same texture, tinted, or the rock's material with no detail layer.
6. Foundations, as above, behind their own ConVar.
