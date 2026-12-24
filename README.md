# Lumos

Lumos is a Windows tray app by Shadow Studio that synchronizes RGB lighting across a motherboard, graphics card and memory. It uses the devices' own static mode and draws animated effects on a shared clock. Closing the window keeps Lumos running in the tray.

## Download

Get the latest build from [Releases](https://github.com/ShadowStudioApps/Lumos/releases). Download `Lumos.exe` (or the zip with the license files), run it and approve the administrator prompt. Then turn on **Settings → Start with Windows** to install it into `Program Files\Lumos`. Lumos is beta software, and the executable is not code-signed, so Windows may warn before running it.

## Screenshots

Selecting an effect previews it on a drawing of the PC at full brightness. The lights change only when you press **Apply to all devices**.

![Choosing an effect: the preview, the Apply to all devices and Cancel preview buttons and the Library](docs/screenshots/preview-before-apply.png)

![The Library with an effect running on the lights](docs/screenshots/lighting-library.png)

![About: Lumos by Shadow Studio](docs/screenshots/about.png)

## Verified hardware

Testing is limited to one owner's PC with these three devices.

| Device | Connection |
| --- | --- |
| Gigabyte RGB Fusion 2 motherboard with IT5711 controller | USB HID |
| Gigabyte GeForce RTX 5070 Ti Eagle OC ICE | NVAPI I²C |
| Kingston FURY DDR5 RGB memory, two sticks | SMBus through PawnIO |

Other hardware is untested or experimental. A similar model name does not guarantee compatibility.

For unsupported hardware or experimental test results, see [Contribute a device to Lumos](docs/adding-devices.md).

If L-Connect 3 is using the Lian Li 8.8" screen, open **Devices → …** to exclude it or confirm stopping L-Connect to control the frame LEDs. Fan and pump control may be interrupted.

### Experimental HID LampArray

Lumos can try the standard HID LampArray interface on devices that advertise usage page `0x59` and usage `0x01`. Enable **HID LampArray** on the **Devices** page to opt in. A dedicated Lumos driver takes precedence when it claims the same USB VID/PID. The device card reports shared access. If Windows denies access, **Device errors** explains that Dynamic Lighting or another lighting app may be using the collection.

To test the Gigabyte IT5711 board, exit Lumos from the tray first. From PowerShell in the repository root, run

~~~powershell
.\build.cmd testapp
Start-Process .\bin\test\Lumos.Test.exe -ArgumentList '--test-lamparray=048D:5711'
~~~

The test session uses an isolated profile and enables only the selected LampArray. Fusion 2 and the other Lumos drivers are suspended for that session. Try a few static colors and **Off**, then check sleep/wake and exit from the tray. With the lights-off setting enabled, Lumos sends black on shutdown, sleep, or sign-out and closes the collection with autonomous mode still disabled. Ordinary release, including exit from the tray, restores autonomous mode. Exit the test app and launch Lumos normally to resume your saved profile and Fusion 2.

### Optional OpenRGB SDK bridge

Install OpenRGB separately and start its SDK server with SDK protocol 6 or later. In Lumos, turn on **Settings → Lighting bridge → OpenRGB SDK bridge**. The bridge is off by default and connects only to `127.0.0.1` on port `6742`. For a different local port, close Lumos and set `openRgbPort` in `%APPDATA%\Lumos\settings.ini`. Lumos leaves installation and server startup to you. [OpenRGB SDK documentation](https://github.com/CalcProgrammer1/OpenRGB/blob/master/Documentation/OpenRGBSDK.md#device-ids)

Open the controller's menu on **Devices** and choose **Enable OpenRGB control** for each controller you want Lumos to drive. Enable it only after confirming that a native driver or another lighting app isn't driving the same hardware. Lumos can drive controllers that report per-LED colors and a Direct or Custom mode.

Lumos saves a hash of the controller's name, location and LED count in settings. Approval survives restart, reconnect and **Auto Detect** when that identity still matches. **Disable OpenRGB control** removes the saved approval. If multiple controllers share an identity, all of them stay disabled while the identity is ambiguous. Lumos hides a controller whose Windows device path matches an active native driver, including locations OpenRGB prefixes with `HID: `.

With **Turn lights off on shutdown and sleep** enabled, Lumos sends black to approved controllers while the SDK server is reachable. Check the bridge status in **Settings** if the server stops responding.

## Build and run

Use 64-bit Windows with .NET Framework 4.8. Kingston RAM control requires administrator access and the signed [PawnIO driver](https://pawnio.eu/). Install the official edition. The repository includes the SMBus module and its [license](modules/COPYING-PawnIO.Modules).

From PowerShell in the repository root, with Lumos closed, run

~~~powershell
.\build.cmd
.\bin\Lumos.exe
~~~

The build uses the Windows compiler at `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe` and C# 5. No NuGet restore is needed. `devices.json` and the signed `SmbusPIIX4.bin` module are built into `Lumos.exe`, so it runs on its own. Copies placed beside the exe take priority, which lets you edit `devices.json`.

To replace a running build, run the following command from the repository root and approve the Windows elevation prompt. The script stops Lumos and legacy Prism processes, builds Lumos, runs DetectCheck and relaunches the app. If **Start with Windows** is enabled, the newly built `bin\Lumos.exe` refreshes the protected copy in `Program Files\Lumos` and hands off to it automatically after a few seconds (while keeping `bin\Lumos.exe` in place).

~~~powershell
Start-Process cmd.exe -Verb RunAs -ArgumentList ('/k ""{0}""' -f (Resolve-Path .\tools\rebuild-elevated.cmd).Path)
~~~

## Lighting and custom effects

- **Settings → Turn lights off on shutdown and sleep** is on by default and also covers restart and sign-out. Lumos restores your saved lighting at startup, on wake or after a cancelled shutdown. A controller on standby power may relight on its own. Lumos never saves an off state to its firmware.
- Select a different effect to preview it at full brightness. **Apply to all devices** changes the lights. **Cancel preview** returns to the active effect.
- The **Library** shows the 38 built-in designs followed by your own effects. Open any card's **…** menu to **Edit**, **Duplicate**, or **Export...** (plus **Delete** for your own effects). Editing a built-in Library design lets you customize its colors and **Use Lighting color first** setting; edited Library cards show an **Edited** tag and add **Reset to default** in their menu.
- Choose **New effect** to create a gradient wave, comet, pulse, sparkle, color fade, scanner, meteor rain, color wipe, collide, twinkle, ripple, heartbeat, aurora or fireflies. Pick two to five colors (or use **Suggest colors** for harmonious palettes) and adjust the motion in the editor. Twinkle and fireflies also support a single color.
- Choose **Export...** from a card menu to save a JSON file (exporting an edited Library design includes its current colors). Use **Import effect...** on the Lighting page to load one. If a personal effect already has that ID, choose whether to replace it or keep a copy.

Custom effects are data-only JSON files, one per effect, up to 64 KiB each. Lumos saves user effects in `%APPDATA%\Lumos\effects`, Library color overrides in `%APPDATA%\Lumos\effects\overrides`, and also reads `effects` beside the executable. See the [examples](samples/). The [Library reference files](samples/library/) use reserved IDs. Give a new design a fresh GUID.

## Start with Windows and protected install

Enabling **Settings → Start with Windows** installs a copy of `Lumos.exe` (plus license/readme files) into `Program Files\Lumos\Lumos.exe`, restricts permissions so only `SYSTEM` and `Administrators` can modify it (`Users` have read and execute), adds an all-users Start Menu shortcut, and registers the elevated logon task strictly at that path. Lumos copies (never moves) itself and hands off to the installed copy after starting up cleanly.

For security, Lumos never copies `drivers\`, `effects\`, `devices.json`, or PawnIO modules from a portable folder. Valid custom effect `*.json` files beside the old executable are preserved as data only in `%APPDATA%\Lumos\effects`.

On every startup, Lumos checks the `Lumos` logon task. If it points outside `Program Files\Lumos\Lumos.exe`, Lumos installs and re-registers it (or deletes the unsafe task and shows a warning if installation fails). Legacy `Prism` startup entries use the same protected install routine. When launching a copy outside `Program Files\Lumos` while the task already points to the installed copy, Lumos refreshes the installed copy only if the launched copy is newer (or the same version with a different hash); an older copy hands off without downgrading. Turning **Start with Windows** off removes only the scheduled task and keeps the installed files.

## Version, updates and problem reports

The **About** page shows the version and build date. Automatic update checks are on by default (at most once per 24 hours, including prereleases), and you can turn them off or check manually on the **About** page. Lumos never downloads or installs an update until you click **Update**. Choosing **Later** silences notifications for that version while keeping the **Update** button on the **About** page. Updates download `Lumos.exe` over HTTPS from `ShadowStudioApps/Lumos` releases on GitHub, always install to `Program Files\Lumos\Lumos.exe` (leaving any portable copy unchanged and never downgrading a newer installed copy), verify the release's `sha256:` digest on the copy inside `Program Files\Lumos` after closing Lumos, keep a backup of the previous executable (`Lumos.exe.bak`), and restart Lumos automatically from a visible Windows PowerShell console.

**Settings → Diagnostics → Device report → Export report** saves hardware details and model-level IDs. **Report a problem** includes the Windows build and up to 200 recent log lines. Both exports redact the current Windows user and computer names, local paths, labeled serial numbers, and device instance paths. Review the file for personal information before attaching it to a GitHub issue. Nothing is uploaded automatically.

## Privacy and security

Lumos does not load external code plugins. All hardware drivers are built in; data-only custom JSON effects and `devices.user.json` remain supported. Any legacy DLL files left in `drivers\` or `effects\` beside the executable are ignored and left untouched (logged once at startup).

Native libraries load only from `System32` and the verified `Program Files\PawnIO` folder. Running from the protected `Program Files\Lumos` install is the safe way to use Lumos: anyone who can write to a portable folder can replace the executable itself or plant files that load before `Main`. While elevated, Lumos accesses user-writable folders (`%APPDATA%` and `%TEMP%`) under a de-elevated copy of its own token, reads built-in `devices.json` and `SmbusPIIX4.bin` from memory (never writing them to `%APPDATA%`), and leaves old `Prism` logs in `%APPDATA%\Prism\logs` during migration.

Lumos keeps its diagnostic log locally at `%APPDATA%\Lumos\logs\prism.log` and sends no telemetry. Use **Settings → Open log** to inspect it.

Lumos is an independent project and is not affiliated with Gigabyte, Kingston, Lian Li or NVIDIA.
