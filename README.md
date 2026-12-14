# Wireless Battery Tray

A tiny Windows tray app that shows the battery level of your wireless devices.
Hover over the taskbar icon to see every connected device. You get a small alert
when one drops to 10%.

![Popup](docs/popup.png)

## Features

- **One glance:** the tray icon shows the lowest battery among your devices.
- **Hover popup:** a bar, the percentage and charging state for each connected device.
- **Choose devices:** right-click → *Choose devices*. Only the devices you pick, and only while they are connected, are shown.
- **Low-battery alert:** one small alert per device at 10% or lower. It re-arms after charging or above 25%.
- **Light:** about 1–3 MB of RAM and near-zero CPU. No internet, no telemetry, nothing leaves your PC.
- **Starts with Windows** (can be switched off in the menu).

![Alert](docs/alert.png)

## Supported devices

| Device | How the battery is read |
|---|---|
| Bluetooth mice, keyboards, headphones | Battery level that Windows already gets from the device |
| Apple AirPods / Beats | Apple's Bluetooth broadcast (left, right and case) |
| Sony DualSense (PS5) controller | Its own HID input report (Bluetooth or USB) |
| Logitech G733 headset | Logitech HID++ over the receiver (voltage → %) |
| Lenovo Legion M600s mouse | Bluetooth, or its 2.4 GHz receiver (command `0x0B`) |

Some devices never report their battery to Windows. Those show as connected without a percentage.

## Install

1. Download `DeviceBattery.zip` from [Releases](../../releases).
2. Unzip it into a folder of its own, e.g. `Documents\DeviceBattery`.
3. Run `DeviceBattery.exe`. The app is not code-signed, so Windows may show *"Windows protected your PC"*. Click **More info → Run anyway**.

Requires Windows 10 or 11 (.NET Framework 4.8, built in).

## Build from source

No SDK needed. The build uses the C# compiler that ships with Windows:

```bat
build.bat          :: builds DeviceBattery.exe here
build.bat dist     :: builds into dist\ for sharing
```

`make-icon.ps1` regenerates `app.ico`.

Useful command-line switches:

| Switch | What it does |
|---|---|
| `--snapshot` | Saves the popup with live readings to `snapshot.png` |
| `--dump` | Writes every known device and its reading to `dump.txt` |
| `--alerttest` | Shows a sample low-battery alert for 10 seconds |
| `--preview` | Renders the popup with sample data to `preview.png` |

## Uninstall

Right-click the icon → untick **Start with Windows** → **Exit**, then delete the folder.
Settings live under `HKCU\Software\DeviceBattery`.

## Credits

The Legion receiver battery command comes from
[Keksuccino/Legion-M600-Manager-MacOS](https://github.com/Keksuccino/Legion-M600-Manager-MacOS) (protocol notes).
The AirPods broadcast layout follows the community-documented Apple "proximity pairing" message.

## License

[MIT](LICENSE)
