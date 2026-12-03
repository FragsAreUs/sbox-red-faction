# Red Faction mounts for s&box: notes for AI coding agents

Mounts for Red Faction: Guerrilla and Red Faction: Armageddon, meant for a pull request to
[sbox-mounts](https://github.com/Facepunch/sbox-mounts), and a test game. What is where: `README.md`.

## Guidance this repo follows

- s&box's [contribution guidelines](https://github.com/Facepunch/sbox-public/blob/master/CONTRIBUTING.md) and
  [AGENTS.md](https://github.com/Facepunch/sbox-public/blob/master/AGENTS.md).
- Docs index for agents: https://sbox.game/llms.txt. Any docs page is markdown with `.md` added. Start with
  https://sbox.game/dev/doc/game-mounts/creating-mounts.md.

## Conventions

- Style: `.editorconfig` (s&box's own). Run `dotnet format whitespace <project>/Code --folder` before committing.
- Keep changes small and in scope. Concise commit messages; group what belongs together.
- `GeoMod/` holds what would go to sbox-mounts. Nothing there may depend on `TestGame/`.
- Code in `GeoMod/` and `TestGame/` must pass s&box's code rules: run `Check` after changing it.
- Never commit the games' files or anything converted from them, and no paths of one machine.
- Read files as the games store them. Say where a value's meaning comes from, and check it over every file of its kind.
- Ask the user before starting s&box, its editor or any of its tools.

## Things that cost time

- `ModelBuilder.AddBone`'s position is documented as relative to the parent, but the skin is made from it as the place in the model.
  Animation frames are relative to the parent.
- A texture with mip levels needs `WithStaticUsage()`, and its data starts with the smallest level.
- The games' axes are right, up, forward in metres, left-handed; s&box's are forward, left, up in inches (`Units`).
- An open editor keeps the models it has loaded: `Check/Editor/remount.csx` reads a mount again after its code changed.
- Assets are listed in the editor only for mounts in the project's `Mounts`.
