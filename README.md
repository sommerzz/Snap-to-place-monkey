# Snap to Place Monkey

A **MelonLoader + BTD6 Mod Helper** mod for Bloons TD 6 that makes pixel-perfect tower placement and rapid upgraded monkey spamming effortless.

## Features

- **Pixel-Perfect Snap (`Tab`):** While holding a tower, insta-monkey, or power in placement mode, press `Tab` to snap the cursor to the closest valid placement pixel.
- **Auto-Place & Rapid Repeat (`Shift + Tab`):** Hold `Shift` and press `Tab` to snap **and automatically place** the monkey immediately — keeping the same tower selected so you can move your cursor and press `Shift + Tab` again without re-selecting it from the shop.
- **Cancel on Mouse Move:** Moving the mouse while a snap search is running immediately cancels the search (useful if the nearest valid spot is far away).
- **Copy Upgraded Monkeys (`Shift` on Selected Tower):** Click any existing upgraded monkey on the map and press `Shift`. If you can afford the base tower plus all of its upgrades, you immediately enter placement mode for a copy — placing it (via click or `Shift + Tab`) spawns the monkey and automatically applies all copied upgrades for the real in-game cost. Hold `Shift` to place multiple upgraded copies in a row!

## Installation

1. Install **MelonLoader** (0.6+) and **BTD6 Mod Helper**.
2. Download `SnapToPlaceMonkey.dll` from [Releases](https://github.com/sommerzz/Snap-to-place-monkey/releases/latest) and place it in your `BloonsTD6\Mods\` folder.
3. *(If you previously had `PlacementSnap.dll` installed, remove it so the two mods don't both listen to `Tab`.)*

## Building from Source

Requires **.NET 6.0 SDK** and BTD6 with MelonLoader + Mod Helper installed:

```powershell
dotnet build SnapToPlaceMonkey.csproj -c Release
```
