# Changelog

## Unreleased

- Loot files from other mods (`titans-loot.json`, see the README) can give a weapon a fixed grade and maker (`grade`, `maker`), and armour,
  crossbows and robot limbs their own quality (`quality`).
- A loot entry can give one of several things, chosen by weight (`pick`).
- `"boss": "*"` gives loot at every titan.
- A loot file can keep its own mod's weapons out of the titan's Edge weapons and Meitou (`exclude`).
- A wrong grade, maker or quality is ignored and the thing still comes.
- When a thing of a loot entry with an amount cannot be made, the log says how many came.
- Files that worked before give the same as before.

## 1.1.0

For MeitouClient 0.61.0 or later.

- Pointing at a part works on every spot of the body and in every attack. The part that lights up is always the one a right-click attacks.
- People who stand in front of the titan can be clicked again.
- The Edge weapons and the Meitou come from every polearm, katana, sabre and hacker that is sold or made in your game, also from other mods.
- Other mods can add their own loot with a small text file, see the README.
- Against a team that only shoots, the titan charges every 12 to 15 seconds until somebody fights it by hand.
- It growls before every charge.
- Smoother shrine roof, inside and outside.
- Sharper skin.
- New mod picture.

## 1.0.0

First release, for MeitouClient 0.57.0: the ancient leviathan of the Leviathan Coast.
