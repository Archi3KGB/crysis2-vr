# Release validation

## Crysis 2 VR 0.3.0

The public installer manifest matches all 522 files in RC1. Testing combined Quest Link play sessions with VRLab checkpoint replays through the ending. Some replays used positioning and combat assistance. SteamVR with simulated Touch controllers passed movement and jump after the game regained desktop focus. Close the SteamVR dashboard and focus the game window if input stalls. Physical Pimax testing and a fresh installation on a separate PC remain unverified.

## Crysis 2 VR 0.2.1

| Item | Result |
| --- | --- |
| Windows Setup | `Crysis2VR-0.2.1-Setup.exe` |
| SHA-256 | `6404557c3d98d5309f23fcccaa7867544b1ce8dd15dfc77e333002dd0853fad3` |
| Existing-install upgrade | Setup completed with exit code 0 and no reboot. The final package reused the installed game and SDK, and all 515 bundled file hashes matched. Saves, profiles, and settings matched their pre-install hashes. Windows showed the new product name and version. |
| Quest via Virtual Desktop | Development builds were checked for the suit selector, tracked Modules and Weapon Setup menus, fingertip selection and occlusion, relaxed hands, the SCARAB foregrip, and soldier and Ceph grabs. |
| PC checks | Controller settings and remaps, hand gestures, support grips, pistol bracing, weapon swaps, and interaction checks passed. |
| Compatibility | The installer can warn about source files that differ from the reference copy. Steam Maximum Edition compatibility remains under community testing. |

## December 11, 2026 release

| Item | Value |
| --- | --- |
| Release | [v0.2.0-preview.1](https://github.com/Archi3KGB/crysis2-vr/releases/tag/v0.2.0-preview.1) |
| Source used for the release | [7cc7665](https://github.com/Archi3KGB/crysis2-vr/commit/7cc76651d0d4de9c9de885777b51bb80517eb58b5e794ad20392b9c7213e71c1) |
| Windows Setup | `Crysis2VR-Preview-2026-12-11-Setup.exe` |
| Setup SHA-256 | `e29c47d1976541336d6cb9bf618df9329d584ea32f65445de223b091b7ec62f8` |
| Test date | December 11, 2026 |

## Checks completed

| Check | Result |
| --- | --- |
| Public download | GitHub’s installer digest matched the published checksum, and the download responded without sign-in. |
| Clean install on Windows | Installed in a disposable folder using a local Crysis 2 1.9 and Mod SDK 1.1 installation. The packaged runtime started the game and the game generated the three local optic overrides. |
| Checkpoint on the clean install | The installed build loaded the Roadblock checkpoint and completed the PC fixture’s vehicle exit and scoped weapon check. |
| Uninstall on Windows | Removed the disposable installation’s executable and generated optic files. The test saves and VR settings retained their hashes. |
| Public installer upgrade | Ran the published Setup over a registered VR installation. Setup returned exit code 0. Installed binaries matched the release payload. The Start menu link pointed to the installed launcher, and saves, profiles, VR settings, and checked source-game files retained their hashes. |
| Normal play from Start | The player launched the installed mod from its Start menu shortcut, checked the VR menu, and confirmed that Quit Game closed the app. |
| Quest via Virtual Desktop | The player confirmed Left Grip tank entry, Left Trigger rockets, the Reflex dot, and that the driver camera stayed behind the tank while aiming. They also saw all four difficulty choices and confirmed Quit Game. |
| How to Play guide | The PC checks covered all five topics, English and Russian rendering, Next and Previous navigation, and controller hit targets. |

This record covers the checks above. Reports from other PCs, OpenXR runtimes, and later checkpoints are welcome through the [feedback form](https://github.com/Archi3KGB/crysis2-vr/issues/new?template=preview-feedback.yml).

## Selected log lines

These are excerpts from the setup and checkpoint checks. Local paths and timestamps have been removed.

```text
[Published installer upgrade]
Installation process succeeded.
Need to restart Windows? No

[Clean install checkpoint]
Roadblock fixture exited the transport and is on foot.
Roadblock fixture equipped the DSG-1 with its sniper scope.

[Disposable install uninstall]
Uninstallation process succeeded.
Need to restart Windows? No
```
