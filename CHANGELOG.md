# Changelog

## v0.3.0 · December 25, 2026

### Your Nanosuit

- The adjustable forearm HUD puts a hexagonal radar, directional contacts, ammo, and suit energy on your arm. Armor and Cloak each have their own visual effect.
- Once unlocked, double-tap the left thumb rest for Armor or the right for Cloak. Double-click the left stick to open Modules. Press Left Trigger at your left temple for Nanovision.
- The attachment menu now shows weapon stats, and the Modules menu shows descriptions. Holographic sights have a brighter dot aligned with the game's predicted impact point.

### Campaign and controls

- Use arm strokes to swim and look up or down to change depth. Alternate hands to climb or crawl during scripted sequences. Grenade throws now follow your hand motion.
- Navigate startup and return to the main menu in VR. Checkpoint thumbnails make it easier to pick up where you left off.
- Animated prompts and updated Left Grip interactions cover the submarine hatch, doors, pickups, resupply crates, elevators, and terminals. An optional keyboard fallback is available for stubborn interactions.
- Restored Nanosuit boot and DNA integration overlays, improved first-person cutscene framing, and fixed issues with mounted weapons, vehicle turrets, the Swarmer, and the Warehouse to Downtown transition.

### Graphics

Choose SMAA, NVIDIA DLAA, or DLSS on supported hardware. This release also updates stereo rendering and adds experimental Pimax support. If distant moving characters look soft with DLAA or DLSS, try SMAA.

### Two optional experiments

Both start **off** under **VR Settings → Experimental**. You can enable either one independently.

- **Independent Hands** lets you hold different props in each hand and pass supported objects between hands.
- **Manual Weapons** adds manual reloads for the SCARAB, SCAR, CELL SCAR, Feline, CELL Feline, and Grendel. DSG-1 and sidearm support is partial.

### Special thanks

Thank you, **Martysl1 (Martin)**, for your Advanced AA work, including DLAA and DLSS with separate image history for each eye, stereo rendering corrections, and contributions to experimental Pimax support. Your work made a big difference to this update.

Thanks to everyone who played through the campaign, shared logs, and pointed out exactly where you got stuck. Please keep the [feedback](https://github.com/Archi3KGB/crysis2-vr/issues/new?template=preview-feedback.yml) coming!

## v0.2.1 · December 12, 2026

### Controls and interactions

- The left thumb rest opens the suit selector on supported controllers. Left-stick click starts manual sprint while moving. Controllers without a thumb rest can hold the sprint button while stopped to open the selector. Lowering a two-handed rifle still starts a sprint.
- Controls and the in-headset guide share a page. Rebind Reload, Weapon Cycle, Visor, Pause, Sprint, or Fire Mode. The menu warns before taking a button from another action and before leaving an action unbound. Prompts for remappable actions use the current bindings.
- The Battery Park keypad shows its Left Grip prompt when it is close enough and in focus. The grip can activate the keypad while the player is holding a weapon.
- Grabbing props and enemies keeps the scene in 3D. Props follow the left hand. Soldiers and Ceph are held in front at the neck. Release Left Grip to toss a held prop or enemy.

### VR menus and hands

- The suit selector floats above the left hand at an adjustable height. Armor and Cloak show color-matched honeycomb flashes, and the tracked hands stay visible when the selector or Modules opens.
- Modules floats at eye level above the left hand. Weapon Setup moves with the weapon, with cards anchored near the optics, fire selector, muzzle, and underbarrel. Both menus support left-hand pointing and fingertip selection. Weapon Setup stays open across selections and has a Close button.
- Nearby fingers correctly cover attachment cards during touch selection. Hand and weapon poses persist through brief controller tracking interruptions while the menus are open.
- Free hands have a more relaxed resting pose, progressive grip curl, and independent index and thumb movement on supported controllers. Foregrip poses were refined, including the SCARAB's placement in the supporting palm.
- Left Trigger zooms with the visor active or while supporting a weapon with the left hand. In Weapon Setup and Modules it selects menu entries.

### Windows Setup

- Updates detect an existing VR installation and ask before overwriting files. Setup reuses the installed game and SDK and copies changed or missing mod files while retaining saves, profiles, and VR settings.
- For fresh installs, Setup warns about possible third-party changes in the selected original game folder. Archive and loader differences are advisory because store editions can legitimately differ. The original 2011 game on patch 1.9 and Mod SDK 1.1 are still required.
- Added custom installer artwork and a Crysis 2 VR shortcut icon. The README, tester guide, and feedback form explain installation and where to send reports.

## v0.2.0-preview.1 · December 11, 2026

[Windows Setup and SHA-256](https://github.com/Archi3KGB/crysis2-vr/releases/tag/v0.2.0-preview.1)

- Added **VR Settings → How to Play** in English and Russian. It covers movement, weapons, suit modules, grenades, interactions, and vehicles.
- The Roadblock ICV shows a Left Grip entry prompt. Its driver camera follows the chassis while the turret turns, and Left Trigger fires rockets from the driver’s seat.
- Brightened the Reflex dot. The magnified scope keeps a round view with a fade as you move in or out.
- Pause offers Recruit, Soldier, Veteran, and Supersoldier. **Quit Game** closes the game after confirmation, and **Return to Main Menu** is available separately.
- The Windows installer checks the original game and SDK and installs a separate VR copy. The local upgrade and uninstall checks preserved saves and VR settings.

See the [tester guide](docs/TESTING.md) and [validation record](docs/VALIDATION.md).
