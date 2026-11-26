# SpellForce Weather Fix

Source code of the **SpellForce Weather Fix** installer (version 1.0) for
*SpellForce – Platinum Edition* (Steam 1.61, GOG 1.54, CD/JoWooD 1.52).

## The bug

When a map is loaded, the game rolls its weather once immediately. At that moment the
weather object's random value is still 0 (it is only refreshed every game tick later),
so the roll always picks the first weather type – a clear sky – even on maps where that
weather has a 0 % chance. The map's real weather only appears after 90 seconds plus a
30-second fade.

## What the patch does

The installer changes a few bytes of `SpellForce.exe` (and `SpellForce_mod.exe` on
Steam). It locates the code by byte patterns (one profile for the Steam build, one for the
GOG/CD build) and refuses to patch unless every pattern matches exactly once. It uses only
relative jumps; the one absolute address that is needed is read at runtime from an
instruction of the game itself, so ASLR and relocations are not affected.

Four small hooks are added:

1. **Weather roll** (Steam `0x705510`, GOG `0x672580`, CD `0x6725a0`): if the weather
   state is still fresh (last change = next change = 0), the game clock is already
   running and the map's weather table is loaded, use a random value 1..100 from `rdtsc`
   (not the game's own random generator, so gameplay randomness and multiplayer sync are
   untouched) and set a marker.
2. **End of the roll:** with the marker, subtract 300 ticks from "last change", so the new
   weather is shown without the 30-second fade.
3. **`Atmosphere:WeatherActivate`** (Steam `0x8ce870`, GOG `0x774070`, CD `0x774090`): if a
   script resets the sky before the first regular weather change, reset the roll state so
   the fixed roll happens again in the next frame.
4. **Weather table loader** (chunk 44; Steam `0x705920`, GOG `0x672810`, CD `0x672830`): the
   same reset when a new map's weather table is loaded.

All later weather changes (every 90–209 seconds, 30-second fade) work exactly as in the
original game.

The extra code is placed in unused `int3` padding between functions (Steam) or in the
unused zero tail of the `.text` section (GOG/CD; its VirtualSize is raised, but never
beyond SizeOfRawData). A backup of the original file is written next to it
(`SpellForce.exe.weatherfix-backup`). The result is checked before the file is written.

## Files

| File | Content |
|------|---------|
| `src/Patcher.cs` | Patch logic: PE parsing, byte patterns, code caves, hooks |
| `src/Wizard.cs` | Two-step Windows Forms installer UI |
| `src/AssemblyInfo.cs` | Version information |
| `src/app.manifest` | Application manifest (`asInvoker`, DPI aware, common controls 6) |
| `src/make_res.py` | Turns `app.manifest` into `app.res` (only needed for the Mono build) |
| `src/build.sh` | Build script used for the released binary (Mono) |
| `src/SpellForceWeatherFix.csproj` | Project file for building with the .NET SDK on Windows |

Code comments are in German.

## Building

The program targets .NET Framework 4.x (included in Windows 10 and 11) and has no
dependencies besides `System.Windows.Forms` and `System.Drawing`.

### Windows, .NET SDK

```
cd src
dotnet build -c Release
```

The result is `src/bin/Release/net48/SpellForceWeatherFix.exe`.

### Linux, Mono (how the released binary was built)

Mono 6.8 (`mcs` 6.8.0.105), compiled against the .NET Framework 4.8 reference
assemblies (`/usr/lib/mono/4.8-api`) so that only APIs available on Windows are used:

```
cd src
python3 make_res.py
sh build.sh
```

The compiler embeds a random module ID, so a rebuild is not byte-identical to the
release, but contains the same code.

SHA-256 of the released `SpellForceWeatherFix.exe` (version 1.0):
`b81ec6c2e1e55189f003d1da65e30a81414acea3a50ff41a55218fd6f42fc256`

## Uninstall

Delete `SpellForce.exe` and rename `SpellForce.exe.weatherfix-backup` back to
`SpellForce.exe`. "Verify integrity of game files" (Steam) or "Verify / Repair"
(GOG Galaxy) also restores the original file.

## Credits

SpellForce is © THQ Nordic. This project contains no game files.
The code in this repository is released under the MIT License (see `LICENSE`).
The analysis and the code were made with the help of Claude (Anthropic).
