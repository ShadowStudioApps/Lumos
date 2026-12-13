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

- Select a different effect to preview it at full brightness. **Apply** changes the lights. **Cancel** returns to the active effect.
- The **Library** contains 26 read-only designs. Open a card's **…** menu and choose **Duplicate** to make an editable copy in **My effects**.
- Choose **New effect** to create a gradient wave, comet, pulse, sparkle, color fade, scanner, meteor rain, color wipe, collide or twinkle. Pick two to five colors and adjust the motion in the editor. Twinkle also supports a single color.
- Choose **Export** from a card menu to save a JSON file. Use **Import effect...** on the Lighting page to load one. If a personal effect already has that ID, choose whether to replace it or keep a copy.

Custom effects are data-only JSON files, one per effect, up to 64 KiB each. Lumos saves them in `%APPDATA%\Lumos\effects` and also reads `effects` beside the executable. See the [examples](samples/). The [Library reference files](samples/library/) use reserved IDs. Give a new design a fresh GUID.

## Version, updates and problem reports

**Settings → About** shows the version and build date. Check GitHub manually or enable automatic checks (off by default, at most once per 24 hours). Checks include prereleases and only offer to open the release page.

**Settings → Diagnostics → Report a problem** saves a single text file with the version, Windows build, device report and up to 200 recent log lines. Lumos removes Windows user and computer names and user profile paths. Review the file before attaching it to a GitHub issue. Nothing is uploaded automatically.

## Code plugins and privacy

**Code plugins are off by default.** Lumos runs as administrator, so a plugin DLL can run code with administrator privileges. Enable **Settings → Code plugins** only for files you trust, then restart Lumos. Plugin DLLs go directly in `drivers` or `effects` beside `Lumos.exe`. JSON effects work with plugins disabled.

Lumos keeps its diagnostic log locally at `%APPDATA%\Lumos\logs\prism.log` and sends no telemetry. Use **Settings → Open log** to inspect it.

Lumos is an independent project and is not affiliated with Gigabyte, Kingston, Lian Li or NVIDIA.
