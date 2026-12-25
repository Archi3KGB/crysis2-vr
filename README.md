# Crysis 2 VR

A free, unofficial PCVR mod for the original 2011 Crysis 2 campaign. The mod adds stereoscopic rendering, tracked hands, two-handed weapons, an adjustable forearm HUD, and VR menus.

[What's new in 0.3.0](https://github.com/Archi3KGB/crysis2-vr/releases/tag/v0.3.0) · [Controller guide](installer/Readme.txt)

## Download and install

1. Download the **Windows Setup** executable and its SHA-256 from [GitHub Releases](https://github.com/Archi3KGB/crysis2-vr/releases).
2. Use Windows x64, the original Crysis 2 patched to **1.9**, and **Crysis 2 Mod SDK 1.1** installed in the game folder. Choose that folder in Setup. If you need the SDK, Setup links to a download and checks the exact SHA-256 of the installer you select before offering to run it. You can also use a verified copy you already have.
3. For a fresh install, choose a separate destination with about 10 GB free. Setup copies files from your own installation and includes its own .NET Desktop Runtime. To update, select your current Crysis 2 VR folder and accept the overwrite confirmation. Setup replaces changed or missing mod files and keeps your saves and settings. Setup is unsigned.
4. Connect your headset and wake both controllers before launching. From the Start menu, choose **Crysis 2 VR** for Virtual Desktop, **Crysis 2 VR (Quest Link)** for Link, or **Crysis 2 VR (System OpenXR)** for the system runtime. Focus the windowed game if input stops. On the first-run brightness screen, select **Apply**.

Open **VR Settings → How to Play** for the controller guide. It covers movement, weapons, suit shortcuts and modules, visor, grenades, and vehicles. Open Pause with **Y** on foot. **Quit Game** closes the app after confirmation.

## Saves and feedback

The mod stores checkpoints in `game/USER/SaveGames`, profiles in `game/USER/Profiles`, and VR preferences in `game/vr-settings.json` under the mod installation. Uninstall through Windows Installed Apps. Saves and preferences are retained.

Use the [feedback form](https://github.com/Archi3KGB/crysis2-vr/issues/new?template=preview-feedback.yml) for bug reports or working setups. The [tester guide](docs/TESTING.md) has a normal play checklist and explains which log to attach for each kind of problem.

Campaign testing is ongoing. See the [changelog](CHANGELOG.md) for changes and the [validation record](docs/VALIDATION.md) for what was checked.

## Support the project

Crysis 2 VR is free. If you enjoy the mod and would like to support its continued development, you can buy me a coffee. Contributions are entirely optional.

[![Buy Me a Coffee](https://img.shields.io/badge/Buy%20Me%20a%20Coffee-FFDD00?style=for-the-badge&logo=buymeacoffee&logoColor=black)](https://buymeacoffee.com/archi3)

## Source and credits

`native/` is the 64-bit launcher and game integration. `bridge/` contains the OpenXR integration and VR menus. `launcher/` contains the Start menu launcher, and `installer/` contains the Windows Setup project. The 0.3.0 source snapshot includes the rendering code and campaign scripts. Building the release also requires external tools, the NVIDIA NGX SDK and a configured build environment. Setup requires a built mod payload, the redistributable Windows Desktop Runtime, and a compatible x64 Crysis 2 Mod SDK source installation for validation.

Special thanks to **Martysl1 (Martin)** for Advanced AA, per-eye DLAA and DLSS, stereo corrections, and experimental Pimax compatibility work.

The launcher builds on [Rowelka's 64-bit launcher](https://github.com/Rowelka/crysis2-64bit). See [licenses](licenses/) for the Crytek SDK agreement and third-party credits.

This site is not endorsed by or affiliated with Crytek or Electronic Arts. Trademarks are the property of their respective owners. Game content © 2011 Crytek GmbH.
