STARSIEGE ENHANCED AI — ALPHA 3
Version 0.10.0-alpha.3 | Windows
Unofficial single-player Human campaign mod

REQUIRED GAME VERSION AND DOWNLOAD

Install the Starsiege Players community release dated July 1, 2021:
"Starsiege - Installer (SSP 7-1-2021).exe".
Download page: https://www.starsiegemeninblack.com/downloads.html
Choose the entry named "Starsiege (Latest Community-Patched Version)" and confirm
the filename above. Community project: https://starsiegeplayers.com/

The required executable is Starsiege_1004.exe, the community-patched 1.004
alternative INCLUDED in that installer. The package's default Starsiege.exe is
1.003; this mod does not patch or launch that default executable. A retail/UK/
other 1.004 build is not automatically compatible just because it says 1.004.

Required Starsiege_1004.exe size: 3,615,232 bytes.
Required SHA-256:
59f6d94e38d3e8a98598bea2714aec06127aa253635613d1001dcd18a69b2e37

Setup checks this executable and the stock Human mission scripts before writing
anything. If the download page changes versions, use the named 7-1-2021 release;
do not bypass a mismatch. The external download is maintained by the community,
not by this mod. The mod installer contains patches and AI files, not the game.
The download listing and local base-game readme were checked December 3, 2026.

INSTALL AND PLAY

1. Install the supported base game and confirm it runs. Close the game.
2. Extract this ZIP, then run Starsiege-Enhanced-AI-Alpha-3-Setup.exe.
3. Select the ORIGINAL game directory, normally C:\Dynamix\Starsiege.
4. Choose a NEW, separate, writable alpha folder. Setup copies the game there.
   Use a short local path with English characters, outside Program Files.
   Allow space for another complete copy of your game plus about 150 MB.
5. Optional: import your existing saves. Originals are never modified. Use new
   save slots for alpha play; keeping saves made before mission deployment is
   recommended. Already-deployed older saves may not initialize new scripts.
6. Optional: add U/K shield-focus keys to the keyboard + mouse keymap.
7. Optional: use the Windows 11 OpenGL preset if your current renderer fails.
   It preserves your chosen resolution and the bundled DxWnd compatibility
   wrapper. It does not change your original game.
8. Click Install. Setup does NOT launch the game automatically.
9. In the NEW folder, run Play Enhanced AI.cmd. Keep the launcher open while
   playing. It prepares and starts the sensor bridge before the game.

Windows 10/11 with .NET Framework 4.5 or newer is required (Windows 11 includes
the needed runtime). Python, Visual Studio and administrator rights are not
required when using a writable destination. This alpha installer is unsigned.
No automatic downloads, online telemetry, account setup or registry changes.

Use the dedicated launcher each time; directly running the patched executable
omits the shared-sensor bridge. Do not use this alpha executable for multiplayer.
Run the original installation for multiplayer and unsupported campaigns.

WHAT IS INCLUDED

* All 18 Human campaign missions wired for recruited SquadMate1..3. Solo missions
  and unrecruited story allies do not acquire squad AI. Scripted ownership is
  respected, including later-campaign handoffs. Stock formation spacing remains.
* Missile-aware launch decisions: alignment, distance, target motion and weapon
  parameters, retaining stock readiness/ammunition rules. Supported families:
  Viper, Sparrow, SWARM, Minion, SHARK and APHID. AML/turrets remain stock.
* Shared squad sensors plus player radar, early engagement permission, accurate
  contact grouping, immediate approved engagement, and new prompts after battle.
  Rejected/timed-out permission still allows self-defense when attacked.
  Stealth checks remain; detecting an enemy is not unconditional permission.
* Threat/combat-value priorities, coordinated focus fire and weapon-aware target
  assignment among approved enemies.
* Stationary firing, friendly-fire/splash avoidance, post-kill reacquisition and
  regrouping, damage-aware protective movement and limited firing-lane recovery.
* Precision aiming with native lead and projectile physics retained; direct-fire
  guns favor surviving damaged components, with critical-part preference.
* Intelligent shield-modulator focus/orientation and balancing under crossfire.
* Shield Capacitor automation: once per second, below 10% shields, with working
  equipped hardware, stored charge and switched-on shields. Stock damage/failure
  behavior remains. A Shield Modulator alone is not a capacitor.
* The Windows startup patch is built in. Setup creates Temp, Recordings and
  savedGames, and preserves the bundled DxWnd wrapper and screen resolution.
* An optional Operation Jailbreak repair for affected Under the Gun saves is
  installed alongside the mission scripts. See the instructions below.
* Optional laptop shield keys and the optional OpenGL compatibility preset.

Your direct squad orders retain priority. The permission choices use the game's
existing command popup; use the numbers actually shown by that menu.

ALPHA LIMITS AND TEST STATUS

Core missile use, engagement approval, shared sensors, threat priorities,
stationary firing and precision aim have positive user gameplay reports.
Blocked-lane recovery is inconclusive; weapon-aware reassignment, the complete
18-mission rollout, automatic reward carryover and new capacitor automation need
broader gameplay coverage. Offline tests are not proof every mission is safe.

Alpha 2 removed the 45-minute recorder cutoff and the finite mission heartbeat
sampling limits. The bridge now rotates 32 fixed-size, request-validated mailbox
files instead of exhausting a one-use pool. The recorder remains active until
the game exits. Main diagnostic JSON logs rotate at 32 MB, retaining the current
file and three older parts; script text logs remain available separately.

These changes passed offline long-session, rollover and stale-response checks.
Actual engine file reuse and multi-mission play still need gameplay testing.
If the bridge fails, use explicit Attack My Target or the "Restore normal squad
fire" menu option, then finish safely and report the local logs.

No new pathfinding is added: steep terrain and crowded formations can still
cause trouble. Missiles are not guaranteed hits; the policy does not fully model
terrain occlusion, ECM or every seeker behavior. Precision aiming can change
difficulty substantially. Cybrid campaign, multiplayer and other mods are not
supported. Mission selection/unlocks, personal saves, development probes and
one-off save-repair commands are not auto-applied by this public installer.

White terrain patches were observed before precision aiming. The optional
OpenGL preset is not a verified fix for that flicker. Existing graphics settings
are preserved unless the preset is selected; no experimental texture fix is
forced. Report renderer/settings alongside a rendering bug.

JAILBREAK REWARD REPAIR (OPTIONAL)

Automatic rewards can still fail after Operation Jailbreak. This manual recovery
worked on a reported save. Use it only once, on a fresh Under the Gun (HA5)
briefing save that is missing both Harabec's Predator and the new recruits.
It adds one Predator and unlocks the five HA4 pilots. It does not change weapon
or component quantities. Do not use it after selling or assigning the tank.

1. Keep the old save. At the HA5 briefing, press the grave key (below Esc).
   If the console is disabled, close the game, add Console::enable(true);
   at the end of Scripts\autoexec.cs in the MOD COPY and restart. Remove the
   added line after the repair to restore the previous console setting.
2. Run inventoryList(-1,41); and inventoryList(mars,10); separately. Proceed
   only if Vehicle 41 is 0 and Pilot 10 is false. Check the depot and roster too.
3. Run this once, with both backslashes in each separator:
   exec("Campaign\\Human\\seai_restore_predator.cs");
4. Confirm Vehicle 41 is 1 and Pilot 10 is true. Save to a NEW slot and reload.
   Verify the depot and recruitment screen. If the counts are wrong, stop and
   keep the original save. The receipt records an attempt, even if you quit
   without saving. It blocks further attempts in that installation.

UNINSTALL / RETURN TO STOCK

Close the game, open Manage Enhanced AI.cmd and choose Uninstall AI. It restores
backed-up mission scripts and settings when they still match the installed
versions, and removes unchanged AI files. Files you subsequently changed are
preserved and listed in SEAI\UNINSTALL-REPORT.txt. Saves, logs, backups, the
manager and the copied game remain. Do not launch a preserved modified mission
as stock without reviewing the report. The original installation is untouched.

For the simplest return to stock, use your original game folder. To remove the
entire alpha copy later, save any campaigns/logs you want first, then delete the
separate alpha folder yourself. Upgrades currently require a new destination. To move an Alpha 1 or 2 campaign,
install Alpha 3 from the original supported game, then copy the saves you want
from the old alpha savedGames folder into the new copy while both games are
closed. Keep the old saves as backups and prefer a briefing-screen save.

BUG REPORTS / LOCAL DATA

Please include: alpha version; mission; new deployment vs loaded save; squad
loadouts; exact order/permission sequence; expected vs actual behavior; and a
screenshot if useful. For capacitor testing, equip component Shield Capacitor
and watch for a recharge below 10%; a log request alone does not prove success.

Logs stay in the alpha game directory: seai-engagement-*.jsonl (and .1/.2/.3 rotated parts), seai-ha3.log,
seai-ha4.log, seai-human.log, and seai-ha4-rewards.log when relevant. Nothing is
uploaded. Inspect logs before sharing; do not publish personal save files unless
you intend to. Do not include the complete installed game folder in a report.

The sensor helper reads only the matched local AI game process and communicates
through validated script mailboxes. Executable changes are applied offline to
the separate copy. Source is available on GitHub. The ZIP includes SHA256SUMS.txt
to identify the build; checksums are not an Authenticode signature.

Unofficial fan project, not affiliated with Dynamix/Sierra or the community game
installer maintainers. Starsiege and bundled game components belong to their
respective owners. This package does not grant rights to redistribute the game.
