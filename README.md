# Lumos

Lumos is a Windows tray app by Shadow Studio that synchronizes RGB lighting across a motherboard, graphics card and memory. It uses the devices' own static mode and draws animated effects on a shared clock. Closing the window keeps Lumos running in the tray.

## Screenshots

Selecting an effect previews it on a drawing of the PC at full brightness. The lights change only when you press **Apply**.

![Choosing an effect: the preview, the Apply and Cancel buttons and the Library](docs/screenshots/preview-before-apply.png)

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

If L-Connect 3 is using the Lian Li 8.8" screen, open **Devices → …** to exclude it or confirm stopping L-Connect to control the frame LEDs. Fan and pump control may be interrupted.

## Build and run

Use 64-bit Windows with .NET Framework 4.8. Kingston RAM control requires administrator access and the signed [PawnIO driver](https://pawnio.eu/). Install the official edition. The repository includes the SMBus module and its [license](modules/COPYING-PawnIO.Modules).

From PowerShell in the repository root, with Lumos closed, run

~~~powershell
.\build.cmd
.\bin\Lumos.exe
~~~

The build uses the Windows compiler at `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe` and C# 5. No NuGet restore is needed. `devices.json` and the signed `SmbusPIIX4.bin` module are built into `Lumos.exe`, so it runs on its own. Copies placed beside the exe take priority, which lets you edit `devices.json`.

To replace a running build, run the following command from the repository root and approve the Windows elevation prompt. The script stops Lumos and legacy Prism processes, builds Lumos, runs DetectCheck and relaunches the app.

~~~powershell
Start-Process cmd.exe -Verb RunAs -ArgumentList ('/k ""{0}""' -f (Resolve-Path .\tools\rebuild-elevated.cmd).Path)
~~~

## Lighting and custom effects

- **Settings → Turn lights off on shutdown and sleep** is on by default and also covers restart and sign-out. Lumos restores your saved lighting at startup, on wake or after a cancelled shutdown. A controller on standby power may relight on its own. Lumos never saves an off state to its firmware.
- Select a different effect to preview it at full brightness. **Apply** changes the lights. **Cancel** returns to the active effect.
- The **Library** shows the 38 built-in designs followed by your own effects. Open any card's **…** menu to **Edit**, **Duplicate**, or **Export...** (plus **Delete** for your own effects). Editing a built-in Library design lets you customize its colors and **Use Lighting color first** setting; edited Library cards show an **Edited** tag and add **Reset to default** in their menu.
- Choose **New effect** to create a gradient wave, comet, pulse, sparkle, color fade, scanner, meteor rain, color wipe, collide, twinkle, ripple, heartbeat, aurora or fireflies. Pick two to five colors (or use **Suggest colors** for harmonious palettes) and adjust the motion in the editor. Twinkle and fireflies also support a single color.
- Choose **Export...** from a card menu to save a JSON file (exporting an edited Library design includes its current colors). Use **Import effect...** on the Lighting page to load one. If a personal effect already has that ID, choose whether to replace it or keep a copy.

Custom effects are data-only JSON files, one per effect, up to 64 KiB each. Lumos saves user effects in `%APPDATA%\Lumos\effects`, Library color overrides in `%APPDATA%\Lumos\effects\overrides`, and also reads `effects` beside the executable. See the [examples](samples/). The [Library reference files](samples/library/) use reserved IDs. Give a new design a fresh GUID.

## Version, updates and problem reports

**Settings → About** shows the version and build date. Check GitHub manually or enable automatic checks (off by default, at most once per 24 hours). Checks include prereleases and only offer to open the release page.

**Settings → Diagnostics → Report a problem** saves a single text file with the version, Windows build, device report and up to 200 recent log lines. Lumos removes Windows user and computer names and user profile paths. Review the file before attaching it to a GitHub issue. Nothing is uploaded automatically.

## Code plugins and privacy

**Code plugins are off by default.** Lumos runs as administrator, so a plugin DLL can run code with administrator privileges. Enable **Settings → Code plugins** only for files you trust, then restart Lumos. Plugin DLLs go directly in `drivers` or `effects` beside `Lumos.exe`. JSON effects work with plugins disabled.

Lumos keeps its diagnostic log locally at `%APPDATA%\Lumos\logs\prism.log` and sends no telemetry. Use **Settings → Open log** to inspect it.

Lumos is an independent project and is not affiliated with Gigabyte, Kingston, Lian Li or NVIDIA.
