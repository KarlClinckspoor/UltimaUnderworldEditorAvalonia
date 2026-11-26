# Export for the web (UltimaCartographer)

`UwEditor.Cli export-web` writes the levels of Ultima Underworld or Ultima Underworld II for
two readers in the UltimaCartographer project: a 3D viewer and the top-down maps. The request
is that project's `docs/uw-export.md`; this file says what is written and where it differs
from the request. The code is `src/UwEditor.Core/Export/WebExport.cs`.

```
UwEditor.Cli export-web --game <uw1|uw2> --data <game folder or game.gog> --out <dir>
                        [--level 1,2,...] [--save <SAVEn folder>]
```

- `--data`: the game folder (or its DATA folder), or GOG's `game.gog`. From a `game.gog` the
  game asked for is copied to a temporary folder, read there, and the copy removed.
- `--level`: the levels, with commas between. Without it, every level the game has (9 in UW1;
  in UW2 the slots of `LEV.ARK` that hold a level).
- `--save`: a saved game's folder; the levels are read from it, the rest from `--data`.
- `--out`: files an earlier export wrote there are replaced or removed (`manifest.json`,
  `light.json`, `tex-*.png`, `sprites-*.png`, and the six files of each `levels/<n>`); any
  other file is left alone.
- It prints the size report (bytes for each kind of file, for each level, in all) and ends
  with exit code 0. A failure gives exit code 1 and the reason on standard error; a wrong
  command line gives 2.
- The same game files give the same bytes.

The scene is the 3D view's (`LevelScene.Build`), with the ceiling, the models, and the
invisible objects, traps and triggers, which are flagged so that a reader can hide them.

## Files

```
manifest.json            game, record sizes, texture strips, sprite page, levels
tex-<k>.png              the texture layers, 64 x 64 each, stacked top to bottom, 256 a file
sprites-0.png            the object pictures (OBJECTS.GR), one page
light.json               the game's light tables
levels/<n>/mesh.bin      the level's surfaces
levels/<n>/models.bin    the objects drawn as 3D models
levels/<n>/sprites.bin   the objects drawn as pictures
levels/<n>/tiles.bin     the 64 x 64 tiles
levels/<n>/objects.json  the objects
levels/<n>/map.png       the 2D map, 1024 x 1024, north up
```

Binary files are little-endian and have no header. Coordinates are x east, y up, z north, in
tiles; tile (tx, ty) covers x tx..tx+1 and z ty..ty+1. Heights are in tiles (a floor step is
0.25, the ceiling is at 4).

### manifest.json

| Field | Meaning |
| --- | --- |
| `format`, `version` | `"uwweb"`, 1 |
| `game` | `"uw1"` or `"uw2"` |
| `axes`, `winding` | the conventions, in words |
| `bytes` | the record sizes: `meshVertex` 24, `modelVertex` 28, `sprite` 36, `tile` 8 |
| `textures.files`, `count`, `size`, `perFile` | the strips, how many layers in all, 64, 256 |
| `textures.animated` | per animated layer: `layer`, its `frames` (layer numbers, the first is the layer itself) and `ms` a frame |
| `sprites.files`, `width`, `height` | the sprite page and its size |
| `levels[]` | `id`, `name`, `realm` (UW2's world; null in UW1), `vertices`, `triangles`, `modelVertices`, `sprites`, `objects`, `light`, `minLight`, and `start` on the level a new game begins on |

The texture set holds each picture once, whichever level or model uses it: a level's walls,
its floors (32 x 32 floors scaled to 64 x 64, nearest neighbour), the grey checkerboard of a
missing texture, the models' textures, and the further frames of the animated layers.

`start` is `x`, `y` (the floor's height there), `z` and `heading` in degrees.

### mesh.bin

Three vertices a triangle, in the order `LevelGeometry.Build` makes them. 24 bytes a vertex:

```
f32 x, y, z     tiles
f32 u, v        repeating texture coordinates
u16 layer       into the texture set
u8  shade       LevelVertex.Shade * 255
u8  kind        0 floor, 1 wall, 2 ceiling
```

Then one u16 a triangle: its tile, x + 64 y. It starts at `vertices * 24`.

### models.bin

Three vertices a triangle. 28 bytes a vertex:

```
f32 x, y, z
f32 u, v        onto the picture within its layer
u16 layer       into the texture set, or 0xFFFF for a flat colour
u16 rgb565      the colour
u16 object      index in objects.json
u16 flags       bit 0: the object is invisible
```

A picture smaller than its 64 x 64 layer is stored with see-through rows or columns around
it (the gravestone's 64 x 48 has 16 empty rows on top; doors lose a few rows and a pixel or
two at the sides). A textured face is mapped onto the layer's rectangle that is not
see-through, not onto the whole layer: the gravestone's v runs from 16/64 to 1. So a reader
that ignores alpha on models draws no margin. (UW1 layers 62, 66, 67, 70, 73, 75, 81, 122,
123, 161, 162, 164, 165, 179, 181 and UW2 layers 52, 61, 62, 129, 168, 172, 184, 211, 261,
292, 294, 295 have one, doors and gravestones all.)

### sprites.bin

36 bytes a sprite:

```
f32 x, y, z     the base (bottom centre), tiles
f32 w, h        size in tiles
u8  page        0
u8  alpha       0-255 (140 for invisible objects, traps and triggers: the 3D view's 0.55)
u16 x, y, w, h  the picture's rectangle in the page
u16 object      index in objects.json
u8  flags       bit 0 invisible, bit 1 trap or trigger, bit 2 critter
u8  0
u16 0
```

Objects inside a container or carried by a creature have no sprite; they are in the holder's
`contents`.

### tiles.bin

Row by row from y = 0 (south), 8 bytes a tile:

```
u8  type        0 solid, 1 open, 2 open SE, 3 open SW, 4 open NE, 5 open NW,
                6 slope up N, 7 slope up S, 8 slope up E, 9 slope up W
u8  floor       floor height, 0-15
u16 floorLayer  into the texture set
u16 wallLayer   into the texture set
u8  flags       bit 0 door, bit 1 has objects, bit 2 magic disabled, bit 3 the tile's light bit
u8  0
```

### objects.json

An array of 1024, indexed by the level's object index; null where no object is in use.

| Field | Meaning |
| --- | --- |
| `name` | the game's name with its article; a stack as its count and plural name |
| `item` | the item number |
| `x`, `y`, `fine` | the tile and the place in it (0-7 each way); for a contained object, its holder's tile |
| `z`, `h` | the height as stored (0-127) and in tiles |
| `heading`, `quality`, `owner` | as stored |
| `flags` | any of `invisible`, `enchanted`, `trap`, `trigger` |
| `in` | the object that holds it, when it is not on the floor |
| `of`, `charges`, `cursed`, `note` | what an identified object's look adds, see below |
| `desc` | for a trap or trigger, what it does in a few words |
| `lock` | `locked`, the lock `number`, and the `key`'s description where the game has one |
| `contents` | what it holds: names, or `{name, contents}` for a container inside it |
| `critter` | `name`, `hp`, `attitude`, `whoami` and `talksAs` (the name it talks under) |
| `text` | what a book, scroll, writing or text trap says |
| `link` | what it does, see below |

`link.kind` is one of:

- `teleport`: `level`, `x`, `y` and `z` (the floor's height where it lands). On a trigger,
  `via` lists the objects of its chain up to the teleport trap.
- `door`: `object` is the door a door trap works, `text` says what it does to it, `via` the
  chain up to the door trap.
- `trap`: `object` is the first trap a trigger fires (or the next one after a trap), `trap`
  its kind, `text` what it does, `via` the rest of the chain.
- `lever`: `object` is the trigger a lever, button or switch works, and `does` is that
  trigger's own link.

A link to a level that is not in the export is left out.

The enchantment is what the game's look says of an identified object (obj/LOOK.C `do_of`,
with the spell as `decode_obj_spell` finds it: a spell object, item 0x120, inside the
object, or the object's own link when it is enchanted and is-quantity):

- `of`: the enchantment's name ("Unsurpassed Protection", "Fireball"), as in "chain
  gauntlets of Unsurpassed Protection". A UW2 potion holding a poison trap (0x180) has
  "Poison". "UNNAMED" where the game has no name, as the game says.
- `charges`: the charges of the spell object inside ("a wand of Fireball with 8 full
  charges"; 0 is "no full charges"). A UW2 potion shows 1, as the game does.
- `cursed`: true for a curse, which the look does not name (UW1 says "cursed" before the
  name).
- `note`: for a UW2 melee weapon's Accuracy or Damage enchantment (effects 0-7), what it
  really does: the game swaps the two (combat/COMBAT.C `DoPlayerWeapon`).

### light.json

| Field | Meaning |
| --- | --- |
| `brightness` | how bright each of the 16 light maps leaves the palette (`LIGHT.DAT`), 1 for map 0 |
| `mono` | the same for `MONO.DAT`, used at light level `monoAtLevel` (5) |
| `shades` | for each light level 0-7, the map at each whole-square distance 0-8; 15 is not drawn |
| `range` | for each light level, how many squares it reaches |
| `names` | the light levels' names (candle, torch and so on) |
| `levelLight` | UW2's minimum light for a level (`DL.DAT`), by level number; empty in UW1 |

## Where it differs from the request

1. **A sprite is 36 bytes, not 32.** The fields the request lists come to 34 bytes; two zero
   bytes follow so that every record's floats start on a multiple of 4. `manifest.bytes`
   gives the sizes.
2. **Wall winding is corrected.** `LevelGeometry` winds the east and south edge walls and
   two of the diagonal walls the other way round, which the 3D view never shows because it
   draws both sides. The export turns them, so every front faces the open space and a reader
   can cull back faces.
3. **Models are not wound consistently:** draw both sides of them.
4. **Critters are their `OBJECTS.GR` picture**, scaled to 0.6 tile high, as the 3D view
   draws them. The editor does not draw the animation frames in the view.
5. **`levels[].light` is null in UW1 and where UW2 sets no minimum.** The editor has no
   light of a level: its light comes from what the player carries. `minLight` is the
   `DL.DAT` minimum or -1.
6. **Level names are the game profile's** ("Level 1"; "Talorus 2 (34)"), not
   `GameLight.LevelNames`, which are the light levels' names; those are in `light.json`.
7. **`models.bin`'s last u16 is a flags word** (bit 0 invisible), where the request has 0.
8. **`tiles.bin` flag bit 3 is the tile's light bit.** The editor reads no "no-magic-drop"
   bit.
9. **`link`'s `lever` carries the trigger it works and that trigger's link** under `does`.
10. **Added:** `manifest.axes`, `winding`, `bytes`, `textures.perFile`, the sprite page's
    size, `levels[].triangles`; `h` and `in` on objects; `monoAtLevel`, `range` and `names`
    in `light.json`.
11. **Asked for later (2026-11-25), done in 0.1.59:** model UVs onto the picture, not the
    padded layer; and the enchantment words (`of`, `charges`, `cursed`, `note`) on objects.

## Checked

`tests/UwEditor.Core.Tests/WebExportTests.cs` checks, for two levels of each game and for
every level of both: that two exports are the same bytes; that the counts match the files'
sizes; that every layer is in the texture set, every sprite rectangle inside its page, every
object reference a real entry and every link's level in the export; that floors face up and
ceilings down; that textured model UVs stay in 0-1 and some start below the layer's top (the
gravestone); that enchanted objects carry `of` and wands `charges` (and UW2 a `note`); and
that an export over an older one removes only its own files.

Not checked: the export has not been drawn by the viewer, so the comparison with the
editor's 3D view from the same camera is still to do. Reading a `game.gog` uses the same code
as the editor's File menu but was not run from the command line against a real image.
