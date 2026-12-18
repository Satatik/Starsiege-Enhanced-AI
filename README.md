# Starsiege Enhanced AI

Enhanced AI gives your recruited squadmates in the Starsiege Human campaign better aim, more selective missile launches and coordinated target selection. You still decide when the squad engages. This unofficial Windows mod covers all 18 Human missions and keeps stock formation spacing.

**[Download Alpha 3 for Windows](https://github.com/Satatik/Starsiege-Enhanced-AI/releases/download/v0.10.0-alpha.3/Starsiege-Enhanced-AI-Alpha-3.zip)** · [Release notes](https://github.com/Satatik/Starsiege-Enhanced-AI/releases/tag/v0.10.0-alpha.3) · [Installation and troubleshooting](release-src/README.txt)

## Install

1. Get **Starsiege - Installer (SSP 7-1-2021).exe** from the [Starsiege Men in Black downloads page](https://www.starsiegemeninblack.com/downloads.html). Setup requires the included alternate **Starsiege_1004.exe** and matching unmodified game files. The game is distributed separately.
2. Close Starsiege. Extract the Alpha 3 ZIP, read **README.txt**, then run **Starsiege-Enhanced-AI-Alpha-3-Setup.exe**. The installer is unsigned.
3. Select the original game folder and a new, separate destination. Start the mod from **Play Enhanced AI.cmd** in the new folder so the sensor helper runs alongside the game.

Upgrading from Alpha 1 or 2? Install from the original game into a new folder. With both copies closed, copy your chosen briefing saves from the old savedGames directory to the new one. Keep backups. The manager can verify or uninstall the mod.

## What changes in combat

- The squad shares sensor contacts with your radar and asks for permission on first contact. It can defend itself if attacked after a refusal or timeout.
- Squads prioritize dangerous targets, coordinate fire, and consider their current weapons. Explicit player orders take priority.
- Squadmates consider range, facing and motion before launching missiles. Direct-fire weapons favor damaged components.
- Pilots can stop to fire, try to clear blocked firing lanes, regroup and adjust shield focus under crossfire. An equipped, charged Shield Capacitor can trigger below 10% shields.

## Alpha 3 and known issues

The Windows startup fix is included. The OpenGL preset preserves the bundled DxWnd wrapper and your resolution. Setup creates the required runtime folders. No separate startup patch is needed.

**Operation Jailbreak** can still fail to carry rewards into Under the Gun. Alpha 3 includes an optional manual repair for the missing Predator and five recruit unlocks. Check the saved inventory first and follow the [repair instructions](release-src/README.txt). The repair does not run automatically or grant extra weapons.

The campaign bridge has no 45-minute cutoff. We need testers for extended sessions across multiple missions, blocked firing lanes, loadout-based target selection and shield capacitor use. Terrain flicker can still occur. Cybrid missions and multiplayer are unsupported.

[Report an issue](https://github.com/Satatik/Starsiege-Enhanced-AI/issues) with your mission, equipment, orders, expected result and what happened. Logs stay on your PC. Remove personal details before sharing excerpts.

## Build from source

Use Windows, Python 3.10 or newer, the .NET Framework 4.x C# compiler and Visual Studio 2022 Community with x86 C++ tools. The tested MSVC toolset is 14.44.35207. If installed elsewhere, adjust COMPILER_DIR in tools/build_missile_gate.py and VCVARS in tools/test_engagement_native.py. The player installer needs neither Python nor Visual Studio.

~~~powershell
python release-src/build_release.py --game "C:\Dynamix\Starsiege"
python -m unittest discover -s tools -p test_predator_repair.py
python release-src/test_release.py --game "C:\Dynamix\Starsiege"
~~~

The build verifies the game hashes, derives mission edits locally, compiles the native additions and sensor helper, and packages the installer in **dist/**. The integration test creates an isolated game copy under **.build/** and checks installation, verification, uninstall and save preservation. Neither command starts Starsiege. Keep .build/ private as it contains local game data and may contain copied saves.

The mod scripts are in **mod/**, the native AI and sensor sources in **tools/**, and the setup and manager sources in **release-src/**. See [validation notes](docs/validation.md) for the limits of testing.

Starsiege and its assets belong to their respective owners. This fan project is unaffiliated with Dynamix, Sierra and the community installer maintainers.
