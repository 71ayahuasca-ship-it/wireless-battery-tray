![The popup above the Windows taskbar, showing AirPods, a controller, a mouse and a headset with their battery levels](docs/hero.png)

# Wireless Battery Tray

See the battery of your mouse, keyboard, headset, earbuds and controller from the Windows taskbar.

**[Download for Windows 10 / 11](../../releases/latest/download/DeviceBattery.zip)** · under 50 KB, free, no installer

- **Tray icon:** shows the lowest battery among your devices.
- **Hover:** every connected device with its percentage and charging state.
- **You choose:** right-click → *Choose devices* to pick which ones appear.
- **Light and private:** about 1–3 MB of RAM and near-zero CPU. No internet, no telemetry, nothing leaves your PC.
- **Starts with Windows**, and you can switch that off in the menu.

### Bluetooth or dongle? It tells you

![The same mouse shown twice: once on Bluetooth, once on its 2.4 GHz receiver](docs/connection.png)

### One small alert when a battery runs low

![A low battery alert above the taskbar: Legion M600s Mouse, 9%](docs/low-battery.png)

One alert per device at 10% or lower. It re-arms after charging or above 25%.

<sub>Images show the app's own windows with sample readings.</sub>

## Supported devices

**Tested on real hardware**

| Device | How the battery is read |
|---|---|
| Bluetooth mice, keyboards, headphones | Battery level that Windows already gets from the device |
| Apple AirPods | Apple's Bluetooth broadcast (left, right and case) |
| Sony DualSense (PS5) controller | Its own HID report over Bluetooth |
| Logitech G733 headset | HID++ over the receiver (voltage → %) |
| Lenovo Legion M600s mouse | Bluetooth, or its 2.4 GHz receiver |

**Should work, not yet tested on real hardware** — written from documented protocols and checked against simulated devices. Please [open a device report](../../issues/new?template=device-report.yml) to say whether yours works, and attach the text from right-click → **Save device report**.

| Brand | Devices |
|---|---|
| Logitech | Any HID++ mouse or keyboard on a Unifying, Bolt, Nano or Lightspeed receiver, including PRO X SUPERLIGHT / SUPERLIGHT 2, G903, G703, G502 Lightspeed, G915 and MX; HID++ USB headsets such as PRO X Wireless and G935 |
| Razer | Viper Ultimate / V2 Pro / V3 Pro / V4 Pro, DeathAdder V2 Pro / V3 Pro / V4 Pro, Basilisk Ultimate / V3 Pro / X HyperSpeed, Naga Pro / V2, Cobra Pro, Orochi V2, Pro Click, Mamba, Lancehead; BlackWidow V3 / V4 and DeathStalker V2 Pro wireless keyboards |
| SteelSeries | Aerox 3 / 5 / 9, Prime and Prime Mini Wireless, Rival 3 and 650 Wireless; Arctis 1, 7, 9, Nova 5, Nova 7, Nova Pro Wireless |
| HyperX | Pulsefire Haste Wireless, Haste 2, Haste 2 Core; Cloud II Wireless (HP version), Cloud Alpha Wireless |
| VXE, ATK, Kysona, Pulsar, Hitscan | Mice whose receiver uses the shared Compx protocol |
| Glorious | Model O, O-, D, D-, O 2 and D 2 PRO Wireless |
| Corsair | Void, Void Pro and Void Elite Wireless headsets |
| Ultimate Ears | BOOM 3, MEGABOOM 3 (battery from the speaker's Bluetooth broadcast) |

**Not supported:** Corsair mice and keyboards, ASUS ROG, Keychron receivers and other brands not listed. There is no common
battery standard for 2.4 GHz receivers, so every brand needs its own code. Some Bluetooth devices also never report a battery;
they show as connected without a percentage.

The app only asks listed devices for their status. It never changes settings and never probes brands it does not know.
A sleeping mouse or keyboard shows its last reading for up to 30 minutes.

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

`make-icon.ps1` regenerates `app.ico`. `tests\run.bat` runs the receiver code against simulated devices.

Useful command-line switches:

| Switch | What it does |
|---|---|
| `--snapshot` | Saves the popup with live readings to `snapshot.png` |
| `--dump` | Writes every known device and its reading to `dump.txt` |
| `--report file.txt` | Same as *Save device report*: what each receiver was asked and answered |
| `--alerttest` | Shows a sample low-battery alert for 10 seconds |
| `--preview` | Renders the popup with sample data to `preview.png` |

## Uninstall

Right-click the icon → untick **Start with Windows** → **Exit**, then delete the folder.
Settings live under `HKCU\Software\DeviceBattery`.

## Credits

Protocol knowledge comes from these projects; the code here is written separately.

- Logitech HID++: [Solaar](https://github.com/pwr-Solaar/Solaar) and the Linux `hid-logitech-hidpp` driver
- Razer: [OpenRazer](https://github.com/openrazer/openrazer)
- SteelSeries mice: [rivalcfg](https://github.com/flozz/rivalcfg); headsets: [HeadsetControl](https://github.com/Sapd/HeadsetControl)
- Corsair Void: the Linux `hid-corsair-void` driver
- HyperX, Compx and Glorious: [BatteryHub](https://github.com/krisgfx9/Wireless-Device-Battery-Monitor) and [mow](https://github.com/korkje/mow)
- Ultimate Ears: [pyueboom](https://github.com/milliamp/pyueboom)
- Legion receiver: [Legion-M600-Manager-MacOS](https://github.com/Keksuccino/Legion-M600-Manager-MacOS)

## License

[MIT](LICENSE)
