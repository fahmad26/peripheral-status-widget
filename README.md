# Peripheral Status

Version 1.1.1

A small Windows 11 widget in the bottom-right corner of the desktop that shows the battery and connection of your wireless devices, with an icon in the system tray.

Built for a Logitech G733 headset, a Keychron K6 keyboard and a Fantech gamepad, but devices are configured in `devices.json`.

## Installing

1. Install the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (x64) if you don't have it.
2. Download `PeripheralStatus-vX.Y.Z.zip` from the [latest release](https://github.com/fahmad26/peripheral-status-widget/releases/latest) and unzip it into a folder that will stay put, for example `%LOCALAPPDATA%\PeripheralStatus`.
3. Right-click `install.ps1` → **Run with PowerShell** (or run the command below in that folder). It turns on "Start with Windows", adds a "Peripheral Status" Start Menu shortcut and starts the widget:

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1
   ```

4. Edit `devices.json` for your own devices (see below). Devices that aren't listed still show up when they connect over Bluetooth or USB.

## Updating

The widget checks GitHub for a newer release once a day (an anonymous request to the public GitHub API; nothing about you or your devices is sent). When there is one, a notice appears once and the tray menu shows **Update available: vX.Y**; click it to open the download page. Then:

1. Right-click the tray icon → **Exit**.
2. Download the new zip and copy `PeripheralStatus.exe` over the old one. Keep your own `devices.json`; your settings, history and hidden devices are in other files and stay as they are.
3. Start the widget again (Start Menu → Peripheral Status).

**Coming from v1.0?** It was called "Battery Widget" then. Put `PeripheralStatus.exe` in the same folder as the old `BatteryWidget.exe` and start it once: it moves "Start with Windows" and the Start menu shortcut over to the new name by itself, and keeps your settings, history and hidden devices. You can then delete `BatteryWidget.exe`.

## Building from source

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download).
2. Build it into `App\`:

   ```powershell
   cd PeripheralStatus
   dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o ..\App
   ```

3. Run `install.ps1` as above.

## Releasing a new version (for the maintainer)

Version numbers follow [Semantic Versioning](https://semver.org/), MAJOR.MINOR.PATCH:

- **PATCH** (1.1.0 → 1.1.1): fixes and small tweaks that change nothing about how you use it.
- **MINOR** (1.1.x → 1.2.0): new features, still working with your existing `devices.json` and settings.
- **MAJOR** (1.x → 2.0.0): changes that need you to redo something, such as a new `devices.json` format.

Each part is a plain number, so 1.1.10 comes after 1.1.9. A trailing `.0` is left off in tags and names (v1.1 = 1.1.0).

1. Raise `<Version>` in `PeripheralStatus/PeripheralStatus.csproj` (and the "Version" line at the top of this file), commit and push.
2. Run `.\release.ps1`. It builds `dist\PeripheralStatus-vX.Y.Z.zip` and refuses to if the exe contains a local path or user name.
3. Tag and publish it: `git tag -a vX.Y.Z -m "Peripheral Status X.Y.Z"`, `git push origin vX.Y.Z`, then `gh release create vX.Y.Z dist\PeripheralStatus-vX.Y.Z.zip --verify-tag --title "Peripheral Status vX.Y.Z"` (or on GitHub: Releases → **Draft a new release**, attach the zip, **Publish release**).

Widgets already installed pick it up within a day.

## Using it

- **—** button on the widget: hide it to the system tray. **⟳** refreshes now.
- Left-click the tray icon: show / hide the widget.
- Right-click the tray icon: a dark menu with Show/Hide widget, Refresh now, Reset widget position, **Devices ›** (a side menu with the connected devices: click one to show or hide it), "Always on top", "Start with Windows", "Update available" (only when there is one), the version, and Exit.
- Only connected devices are shown; a device appears as soon as it connects and disappears when it disconnects.
- Any other device you connect is added automatically: Bluetooth devices (with their battery % if Windows knows it) and keyboards, mice, game controllers, headsets and USB audio devices (such as a USB microphone) on a dongle or cable (connection only). Devices already in `devices.json` are never added twice.
- To hide a device, right-click the tray icon, point at **Devices ›** and click its row (✓ = shown on the widget; the menu stays open so you can change several). A hidden device stays off the widget even when connected; click it again to show it.
- Drag the widget to move it; the position is remembered (it grows upward from its bottom edge).
- Opening the exe again while it runs brings the widget back.
- Status refreshes every 60 seconds (`refreshSeconds` in `devices.json`), and right away when a device is plugged in, unplugged, or (dis)connects over Bluetooth.
- Notifications: "Low battery" at `lowBatteryPercent` (default 20%), and "Fully charged" when a charging device reaches 100%. Each fires once per event.

### What a row shows

- **Value**: the battery % (`~70%` when it is an estimate), `Wired` for the K6 on its cable, nothing for a device that sends no battery data.
- **Detail**: how it is connected (`Wireless`, `Bluetooth`, `Dongle / cable`), or `Charging · was 40%`, `Fully charged · was 40%`, or why it is not connected.
- **Bar**: green/amber/red by level. While charging, green up to the level when charging started and blue (with a moving light) for the part gained since. Fully charged is plain green.

## How each device is read

| Device | Method | What it shows |
|---|---|---|
| Logitech G733 | HID++ 2.0 through the Lightspeed receiver | The headset only reports voltage; it is turned into % with G HUB's own battery model (`battery_<pid>.xml` in `C:\ProgramData\LGHUB\depots`, with a built-in copy of the G733 curve if G HUB is not installed). While charging the % is estimated by time (`chargeMinutes`, default 150); 100% comes from the headset's "charge complete" flag. |
| Keychron K6 | Bluetooth HID "Battery Strength" report (Windows receives it but does not show it), plus USB cable detection | % over Bluetooth. The keyboard only measures it when it (re)connects, for example after waking from sleep, so the value stays the same in between. On the cable it shows `Wired` with a charging bar from the last Bluetooth %. |
| Fantech gamepad | Windows.Gaming.Input, XInput, Bluetooth | The gamepad sends no battery data on the dongle or over Bluetooth, so the row only shows how it is connected. |

## Configuring devices

Edit `App\devices.json` and restart the widget. Types:

- `logitech-hidpp`: `vendorId`, `productIds` (receiver PIDs, hex), optional `chargeMinutes`.
- `bluetooth`: `bluetoothName` (part of the name in Windows), `usbMatch` (e.g. `VID_05AC&PID_024F`) for cable detection, `stepped` (`true` shows High / Medium / Low instead of a %).
- `gamepad`: `nameContains` (empty = first gamepad found), optional `bluetoothName`, optional `usbMatch` (the dongle's USB id, e.g. `VID_045E&PID_028E`; without it the first XInput controller is used).

`icon`: `headset`, `keyboard`, `gamepad`, `mouse`, `audio`, `mic`, or `device`.

## Data kept on disk

Next to the exe (or in `%APPDATA%\PeripheralStatus` if that folder is not writable). Nothing is sent anywhere.

- `settings.json`: widget position, always-on-top, hidden.
- `history.csv`: every battery reading, kept for the last 30 days (devices without battery data are not logged).
- `error.log`: errors only, capped at 1 MB.
- `last-*.txt`: last known % per device, so "was X%" survives restarts.

## Command-line options

- `--hidden`: start in the tray.
- `--dump`: read every device once, write `dump.txt`, and exit (works while the widget is running).
- `--demo`: add a fake charging row.
- `--states [g733|k6|fantech|other]`: show every possible state of each device as fake rows, to check the look.
- `--log-events`: write what triggered each refresh and what it found to `events.log` (to check how fast changes show up).
- `--menu-preview`: open the tray menu (and its Devices side menu) by itself, for screenshots.
- `--fake-update v9.9`: show the "Update available" row without asking GitHub, to check its look.

See `AGENTS.md` for the technical details and findings behind each device.
