# Testing Crysis 2 VR

Use the [current preview installer and checksum](https://github.com/Archi3KGB/crysis2-vr/releases/tag/v0.2.0-preview.1) and follow the [setup steps](../README.md#download-and-install). The preview uses the original 2011 PC game patched to 1.9 and Mod SDK 1.1.

## A normal play session

1. Connect the headset and wake both controllers. Launch the Start menu shortcut for Virtual Desktop, Quest Link, or System OpenXR.
2. On a new install, select **Apply** on the first-run brightness page. Open **VR Settings → How to Play** and try **Next**, **Previous**, and **Back**. [Guide preview](images/how-to-play.png)
3. Start or continue the campaign. Check the first transition from a flat video to a 3D scene, how readable prompts are, and whether aiming and moving feel steady.
4. Once you have the equipment, try a foregrip grab, the suit selector, a weapon attachment, and a belt grenade. Report the mission and checkpoint if something behaves differently from the guide.
5. Let the game reach an autosave. Open Pause with **Y** on foot, check **Change Difficulty**, and use **Quit Game**. Relaunch from the same shortcut and use **Continue** to check the save.

When you reach the Roadblock ICV, try **Left Grip** to get in, **Left Trigger** for rockets, and aim side to side to check that the driver camera stays behind the chassis. These checks can wait until you reach that part of the campaign.

## Send feedback

Use the [preview feedback form](https://github.com/Archi3KGB/crysis2-vr/issues/new?template=preview-feedback.yml) for a setup problem, a bug, or a working configuration. Include the release version, headset and OpenXR runtime, Windows version, and GPU. For gameplay issues, include the mission or checkpoint, the steps, what you expected, and what happened. If an issue affects one eye or appears only in the headset, mention which.

Attach a short excerpt when it helps:

| Problem | Useful log |
| --- | --- |
| Setup rejects the game or fails to install | The newest Inno Setup log in `%TEMP%` that references Crysis 2 VR |
| Startup, headset, or tracking | The latest folder under `sessions` in the VR installation, especially `quest-1.err` or `quest-1.log` if present |
| Campaign or checkpoint | `game/Game.log` from the VR installation |
| Stutter or a blurry scene | The mission and approximate time, whether the PC window shows it too, and the runtime’s performance readings if available |

Before posting, remove personal paths, account details, and unrelated log lines. A short clip or screenshot is optional. The [validation record](VALIDATION.md) shows what this preview has already been checked on.
