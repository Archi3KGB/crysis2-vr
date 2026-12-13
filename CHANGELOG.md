# Changelog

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
