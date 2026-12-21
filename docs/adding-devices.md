# Contribute a device to Lumos

## Send a device report

Open **Settings → Diagnostics → Device report → Export report**. Review the text file before posting. Keep the exact model, revision, and model-level hardware IDs such as USB VID/PID or PCI device and subsystem IDs. Remove any personal information you see, including user names, paths, serial numbers, and device instance paths.

- Use [Add my device](https://github.com/ShadowStudioApps/Lumos/issues/new?template=add-my-device.yml) when Lumos does not control the device. Include what worked in Lumos or in the manufacturer's app.
- Use [Test result for an experimental device](https://github.com/ShadowStudioApps/Lumos/issues/new?template=experimental-device-result.yml) after opting in. Include what you tried, which colors or zones responded, and any errors.

## Reported by others, not tested with Lumos

These are leads for owner reports. The existing USB match entries already cover some of the controller IDs below. An ID match alone does not establish protocol compatibility or validate every lighting zone.

| Family | Externally reported models | What is known |
| --- | --- | --- |
| Gigabyte RGB Fusion 2 | Z490 VISION D (`048D:5702`), X570 AORUS ELITE rev. 1.0 (`048D:8297`), X870 AORUS STEALTH ICE (`048D:5711`), and B650M C V3-Y1 (`048D:5702`) | Public reports describe working lighting on the VISION D and X570 and show the STEALTH ICE's basic HID color frames. The STEALTH ICE's independent connector-cover control needs testing. The B650M owner reported that Windows vendor control worked while third-party writes on Linux did not visibly change the LEDs. [Controller guide](https://github.com/liquidctl/liquidctl/blob/main/docs/gigabyte-rgb-fusion2-guide.md) · [STEALTH ICE capture](https://gitlab.com/CalcProgrammer1/OpenRGB/-/work_items/5618) · [B650M owner report](https://github.com/ianepreston/nixos/issues/111) |
| Gigabyte RTX 50 | AORUS RTX 5090 MASTER (`1458:416E`), MASTER ICE (`1458:4199`), and RTX 5080 AERO OC SFF 16G (reported `1458:4179`) | Lumos blocks lighting I²C on PCI `10DE:2B85`, including both 5090 models, because a bench test reported that reading the RGB controller at `0x75` can hang the I²C engine. The 5080 needs evidence of a compatible identification reply and confirmed zone count. [5090 MASTER bench notes](https://github.com/CodeTorchAI/AorusLcd/blob/main/docs/PROTOCOL.md#1-transport--addressing) · [MASTER ICE hardware notes](https://github.com/Maheidem/gigabyte-gpu-lcd/blob/main/docs/hardware-notes.md#validated-card) · [5080 subsystem listing](https://manuals.plus/devices/pci/10de/device/2c02) |
| Kingston FURY DDR5 | `KF556C36-16`, Beast RGB `KF560C36BBEAK2-32`, and Renegade RGB `KF568C36RSAK2-32` | An owner observed the FURY signature and model code on `KF556C36-16` using an Intel host. Lumos uses the AMD/PIIX4 SMBus path and checks that Windows reports a Kingston module before probing `0x60–0x67`. The two kits still need controller and lighting evidence from their exact modules. [Owner report](https://github.com/KeyofBlueS/kfrgb/issues/34) · [Beast part record](https://www.kingston.com/en/memory/search/discontinuedmodels?partid=KF560C36BBEAK2-32) · [Renegade data sheet](https://www.kingston.com/datasheets/KF568C36RSAK2-32.pdf) |
| Lian Li screens | 8.8-inch Universal Screen US88v1 (`SM088X` and `SM088W`; frame `0416:8050`) and LANCOOL 207 Digital (reported LCD `1CBE:A065`) | The 8.8-inch report covers the LED frame on a sampled hardware revision. Lumos's existing driver drives the frame only. The LANCOOL report identifies an LCD and does not establish a compatible LED frame. [US88v1 models](https://lian-li.com/product/8-8inch-universal-screen/) · [Public USB device list](https://github.com/Najibra/LumaLi#supported-hardware) |

## Add a database entry

The database selects a driver for a device. A matching VID/PID or a similar product name alone does not establish that a device speaks the driver's protocol. Check the driver match and limitations in the [shipped database](../devices.json) and [built-in drivers](../src/Hardware/BuiltInDrivers.cs) before enabling an entry. Stop at the report if the protocol is unknown.

- For a local addition or override, use `%APPDATA%\Lumos\devices.user.json`.
- For a repository change, edit [devices.json](../devices.json) and rebuild. At runtime, the copy beside `Lumos.exe` takes priority over the embedded database.
- Both files use a top-level `devices` array. Use a unique `id` for a new entry. An entry in `devices.user.json` with the same `id` replaces the shipped entry. Include the whole entry when overriding it.
- Set `status` to `experimental` and `driver` to the exact driver ID. Use the existing driver's `match` and `params` layout with confirmed identifiers and parameters. Confirm the zone count if the driver requires it.

This `devices.user.json` example overrides the existing Lian Li screen entry. It changes the display name and keeps the same driver, match, and experimental status.

~~~json
{
  "version": 1,
  "devices": [
    {
      "id": "lianli-universal-screen-88",
      "name": "Lian Li 8.8-inch Universal Screen (frame LEDs, local test)",
      "category": "other",
      "driver": "lianli-screen-led",
      "match": { "usb": { "vid": "0416", "pid": "8050" } },
      "status": "experimental"
    }
  ]
}
~~~

## Test an experimental entry

1. Exit Lumos from the tray. Run `.\build.cmd testapp` from the repository root. The test app starts with a fresh profile each launch.
2. To test just the candidate, put a `devices.json` containing only its entry next to `bin\test\Lumos.Test.exe` **after** building. The build copies the shipped database into that directory. Startup can apply lighting to verified devices in the loaded database.
3. Launch `bin\test\Lumos.Test.exe`. Check **Devices** and export the report. Enable the experimental entry only after confirming the model, match, and protocol. Enabling it can send commands immediately during detection or when Lumos applies lighting.
4. Test a static color and **Off** first. Check each expected zone, brightness, and any effects the driver supports. Try sleep and wake and tray exit when practical. Stop if an unexpected device responds. Another RGB app may contend for the device. The L-Connect takeover menu can interrupt fan or pump control.
5. Export a fresh device report and use the experimental-result form. Record the behaviors you actually tested. Exit the test app when finished.

## Write a driver plugin

Use a plugin when the hardware needs a different protocol. Read the [driver interfaces](../src/Core/Drivers.cs) and [plugin loader](../src/Ui/CodePlugins.cs).

1. Target **.NET Framework 4.8** and reference the assembly built by Lumos. Its managed assembly name and namespace are both `Prism`.
2. Export a public, non-abstract class that implements `IDriver` and has a public parameterless constructor. Give it a unique `Id`. Keep hardware access out of the constructor. `Detect` receives the matching `DeviceEntry` and a `DetectContext`. Validate the match, parameters, and device protocol before creating and returning an `IDevice`.
3. Implement `Set`, `SetColor`, `Off`, `MaxFps`, and `Dispose` on the device. Use a stable `Key` for settings. Keep serial numbers and instance paths out of `Name`, `Detail`, and diagnostics. Limit the write rate, release handles on `Dispose`, and handle unplug and I/O failures. Implement `ILedDevice` if you expose addressable strips.
4. Place the DLL directly in the `drivers` directory beside the Lumos executable. Add an experimental database entry whose `driver` equals your plugin's `Id`. In the regular app profile, enable **Settings → Code plugins**, then restart Lumos. Plugins load at startup and run with Lumos's administrator privileges. Enable only DLLs you trust.

This example registers a driver without opening a device. Save it as `ExampleDriver.cs`.

~~~csharp
using System.Collections.Generic;
using Prism;

public sealed class ExampleDriver : IDriver
{
    public string Id { get { return "example-driver"; } }
    public string Description { get { return "Registration example"; } }
    public bool NeedsAdministrator { get { return false; } }

    public IEnumerable<IDevice> Detect(DeviceEntry entry, DetectContext context)
    {
        yield break;
    }
}
~~~

Build the DLL from the repository root after running `.\build.cmd` with Lumos closed. Use the regular app profile to verify registration. It retains the code-plugin opt-in when you restart, while each test app launch starts a fresh profile.

~~~powershell
New-Item -ItemType Directory -Force .\bin\drivers | Out-Null
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /langversion:5 /target:library /r:bin\obj\Prism.exe /out:bin\drivers\ExampleDriver.dll ExampleDriver.cs
~~~
