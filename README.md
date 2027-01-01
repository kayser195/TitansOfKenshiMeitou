# Titans of Kenshi Meitou

`TitansOfKenshiMeitou`: a [MeitouClient](https://github.com/VlcekM/MeitouClient) code mod for Kenshi (0.61.0 or later) that adds giant raid
bosses to the world. Version 1 has the first one, an ancient leviathan on the Leviathan Coast. Each later major version adds one more
finished titan.

![The ancient leviathan](_TitansOfKenshiMeitou.img)

> **Spoilers.** This page keeps some things for you to find in the game. The code and the file names don't.

## The fight

- **You choose what to hit.** Point at a leg, the head, the chest or the belly and right-click. The part under the mouse lights up, and the
  squad goes for exactly that part, up to three fighters at a leg.
- **Bring it down first.** While it stands, its head, chest and belly take 90% less damage. When a leg breaks, it falls and lies open for a
  short time.
- **Nothing can be blocked.** Its attacks can be seen coming, so move your people out of the way. They don't do that on their own.
- **Two broken legs** start its second stage, with new attacks. Broken legs don't stop it, and four broken legs don't either.
- **Crossbows only support.** Bolts lose 50% of their damage at the legs while it stands and 20% while it lies, 90% and 50% at the head and
  body. Melee does 20% more to the head, chest and belly while it lies.
- **Only crossbows? It comes for them.** When nobody fights it by hand, it growls and charges every 12 to 15 seconds.
- **Bring about 30 well trained fighters.** Losing is part of it. The game can be saved at any moment of the fight.
- **Or go alone.** The setting *Solo mode* makes it a fight for one strong fighter who can get out of the way of nearly everything.
- **It has its own music**, which changes with the second stage.

Every kill gives leviathan pearls, ten Edge grade weapons and one random Meitou polearm. The weapons can be any polearm, katana, sabre or
hacker that somebody in your game sells or makes, also those of your other mods. It can be fought again, but how is for you to find out.
Barmen know somebody who can tell you more.

## Requirements

- Kenshi with MeitouClient **0.61.0** or later. It does not work on vanilla Kenshi or RE_Kenshi.
- [Vanilla Style Music Expanded](https://steamcommunity.com/sharedfiles/filedetails/?id=3436247219) by Daichin and its
  [Meitou Client port](https://steamcommunity.com/sharedfiles/filedetails/?id=3845877854) by Kureamono, for the music of the fight.
  Without them everything works, just without battle music.
- It works in a running game, without a new game or an import.
- To build: the .NET 11 SDK and an installed MeitouClient.

## Install

Subscribe on the Steam Workshop, or copy the folder `TitansOfKenshiMeitou` from the
[latest release](https://github.com/kayser195/TitansOfKenshiMeitou/releases) to `<Kenshi>/mods/`. Enable the mod in the MeitouClient
launcher and approve the prompt to trust it.

The mod can be taken out of a save. The titan, its loot and what you left at the coast for it are gone then.

## Settings (Mods page)

- **Fit the damage to my game:** on by default. Mods that make characters tougher, such as KenshiPatchesAndFixes or Forgiving Toughness,
  also make the fight easier. The mod notices them and sets the titan's damage to match.
- **Leviathan damage:** your own number from 0.8 to 1.5, used only while the switch above is off.
- **Solo mode:** off by default. Your hits on the titan count far more, and it uses all of its attacks against one person. A
  knockdown never lasts longer than six seconds: a hit while you lie hurts, but doesn't keep you down. It can be switched at any time.
- **Battle music:** on by default. Off, the game's own music goes on as ever.
- **Shake the camera:** the ground shakes a little under the heavy blows. On by default, can be turned off.

## Other mods and updates

- **Mods that change the leviathan's body**, such as KenshiPatchesAndFixes, are fine: the mod looks its body parts up in the loaded game.
- **Area Guard** and similar mods don't protect against titans. That is on purpose, because of their size.
- **Normal leviathans** stay as they are.
- **After a MeitouClient update** the mod stays on. If a part no longer fits, only that part turns off, with a notice.

## Add loot from your own mod

Any mod can add things to what a kill leaves, without code. Put a text file named `titans-loot.json` into your mod's folder, next to its
`.mod` file:

```json
{
  "loot": [
    { "boss": "leviathan", "item": "10-MyMod.mod", "chance": 25 },
    { "boss": "leviathan", "item": "11-MyMod.mod", "chance": 100, "amount": 3 }
  ]
}
```

- `boss`: which titan. So far there is only `leviathan`. `"*"` means every titan, also those that come later.
- `item`: the item's id as the Forgotten Construction Set shows it (*String ID*). Weapons, armour, crossbows, backpacks, robot limbs, maps,
  blueprints (the id of the research) and all other items work, from your mod or the base game.
- `chance`: in percent, above 0 and up to 100. Without it the item always comes.
- `amount`: how many, from 1 to 100. Without it one.

Every entry is rolled by itself, and nothing the titan gives anyway is taken away. Weapons come in an Edge grade, armour, crossbows and robot
limbs in Specialist grade. An entry with a mistake is left out, and a line in the log that starts with `loot:` says why. The player needs no
setting: it works as soon as both mods are on. A polearm, katana, sabre or hacker that a shop sells can already be among the titan's weapons
without this file.

### Grade and quality

```json
{ "boss": "leviathan", "item": "12-MyMod.mod", "grade": "Meitou" },
{ "boss": "leviathan", "item": "13-MyMod.mod", "grade": "Edge Type 3", "maker": "Edgewalkers" },
{ "boss": "leviathan", "item": "14-MyMod.mod", "quality": 100 }
```

- `grade`: only for weapons. The weapon model's id or name, such as `"Meitou"` or `"Edge Type 3"`. Without it the weapon comes in a random
  Edge grade.
- `maker`: only for weapons, and only with `grade`. The weapon manufacturer's id or name. Without it the game's usual maker of that grade.
- `quality`: only for armour, crossbows and robot limbs, from 0 to 100. Without it 80 (Specialist).

A wrong `grade`, `maker` or `quality` is ignored: the thing still comes, as it does without it, and a line in the game's log says why.

### One of several

```json
{ "boss": "leviathan", "chance": 30, "pick": [
    { "item": "20-MyMod.mod", "weight": 3 },
    { "item": "21-MyMod.mod", "weight": 1, "grade": "Meitou" },
    { "item": "22-MyMod.mod", "quality": 95 }
] }
```

`pick` takes the place of `item`. The chance is rolled once; if it comes, one of the list comes, and `amount` of it. `weight` says how often
one comes against the others (above 0, without it 1): above, the first comes three times as often as each of the others. Every entry can have
its own `grade`, `maker` or `quality`. An entry with a mistake is left out of the list; the line is left out only when none is left.

### Keep weapons out of the titan's own

```json
{
  "exclude": ["30-MyMod.mod", "31-MyMod.mod"],
  "loot": []
}
```

`exclude` lists weapons of your own mod (ids that end in its name, others are ignored) that should not come among the titan's Edge weapons and its Meitou, for example one that only your own
boss should give. It does not stop an entry under `loot` from giving them. A file may have `exclude` without `loot`.

## Multiplayer

Not supported and never tested. Use it at your own risk.

## What is in it

The titan's body is drawn from your own Kenshi installation. The mod adds its own things on top: a shell with plates and old weapons, a
shader for the skin, animations that hold movements but no model, sounds and data. One thing is made from the game's: the picture of the
titan's hide (`tok_leviathan_d.dds` and `tok_leviathan_n.dds`) is the game's own, made sharper and with finer detail added.

## Build

```
dotnet build -c Release -p:MeitouGameDir=/path/to/MeitouClient
```

Without the path it looks for MeitouClient 0.61.0 in `~/.local/share/Meitou/versions/`, the oldest version the code builds against. The output
folder `bin/Release/TitansOfKenshiMeitou/` is the finished mod.

- `src/`: the code. `src/data/` holds numbers read from the mod's own animations (where the feet, the belly and the mouth are).
- `files/`: the mod's own shapes, textures, shader, animations, dust, sounds and place in the world.
- `tests/`: tests of the loot file, run with `dotnet test tests/TitansOfKenshiMeitou.Tests -p:MeitouGameDir=/path/to/MeitouClient`.
- `tools/modheader.py` makes `TitansOfKenshiMeitou.mod` from `tools/description.txt`.

## Reporting a bug

Open an [issue](https://github.com/kayser195/TitansOfKenshiMeitou/issues) with the bug report form. The version of MeitouClient and the
mod's lines from the log help the most.

## Changes

See [`CHANGELOG.md`](CHANGELOG.md).

## Credits

Whale and sea lion recordings in the titan's voice: NOAA Office of National Marine Sanctuaries and U.S. Navy, 2021, SanctSound,
https://doi.org/10.25921/saca-sp25

The music of the fight comes from [Vanilla Style Music Expanded](https://steamcommunity.com/sharedfiles/filedetails/?id=3436247219) by Daichin,
which plays in MeitouClient through [Kureamono's port](https://steamcommunity.com/sharedfiles/filedetails/?id=3845877854). This mod contains none of it.

The loot file's grades, pick lists and exclusions are by [TheIvoryDisaster](https://github.com/TheIvoryDisaster).

## Licence

MIT ([`LICENSE`](LICENSE)), copyright 2026 kayser195. The recordings named under *Credits* are not kayser195's and not covered by it.
MeitouClient, which the mod runs in, is GPLv3 and its own. The mod calls MeitouClient's code and contains none of it. Kenshi is made by Lo-Fi
Games, who have nothing to do with this mod.
