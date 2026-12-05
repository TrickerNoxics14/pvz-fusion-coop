# FusionMP: co-op for PvZ Fusion

> **This branch is the Fusion 4.2 version** (PvZ Fusion 4.2 English, MelonLoader 0.7.3, with PvZ Fusion+). It is newer and less tested, and does not play with the 4.0.5.2 version on `main`. See `PLAY-TOGETHER-4.2.txt`; build with `dotnet build -c Release src/FusionMP -p:GameDir=<your 4.2 game folder>`. Some of the status-effect, plant-level and wave-sound work follows ideas from spider12223's 4.2 mod. The text below describes the 4.0.5.2 version.

An unofficial co-op multiplayer mod for **Plants vs. Zombies Fusion 4.0.5.2** (multi-language build by Blooms), for up to 6 players over Radmin VPN or a local network. The host runs the game; friends mirror it and send their actions to the host.

**This repository holds only the mod's source code. It contains no game files, and none are provided here.** You need your own copy of the game with MelonLoader.

This is a fan project, not affiliated with or endorsed by PopCap, Electronic Arts, LanPiaoPiao (PvZ Fusion) or Blooms. "Plants vs. Zombies" is a trademark of its owners.

## What plays together

- Adventure
- Normal and most special-rule challenges
- "I, Zombie" puzzles
- Vasebreaker (one random-rule level stays single player)
- Conveyor belt minigames (boss fights stay single player)
- Survival, except travel levels

Other modes are played by the host alone.

This is early software. Most modes have only had short two-copy tests on one PC, so expect bugs.

## Install

1. Build the mod (below), or use a `FusionMP.dll` built from the same source as the other players.
2. Put `FusionMP.dll` in the game's `Mods` folder.
3. Everyone must run the exact same `FusionMP.dll` and game files, or the host refuses the join.
4. Host: click **Multiplayer** on the main menu and press Host. Friends: enter the host's IP and press Join.

The mod backs up your save before each session, but keep your own backup too.

## Build

Needs the .NET SDK (6.0 or newer) and a copy of the game that MelonLoader has already started once, so its `MelonLoader/Il2CppAssemblies` folder exists.

```powershell
dotnet build src/FusionMP -c Release -p:GameDir="C:\path\to\Game Files"
```

The result is `src/FusionMP/bin/Release/net6.0/FusionMP.dll`.

The game-independent logic has its own tests, which run without the game:

```powershell
dotnet run --project tests/FusionMP.Core.Tests
```

## Layout

| Folder | Contents |
|---|---|
| `src/FusionMP.Core` | Networking, session and play rules, with no game dependency |
| `src/FusionMP` | The MelonLoader mod: game hooks, mirroring, UI |
| `tests` | Tests for the core logic |
| `tools` | Developer scripts for running test copies. They assume the author's folder layout, so read them before running anything |

## License

MIT, see [LICENSE](LICENSE). The license covers this repository's code only, not the game or any third-party mod.
