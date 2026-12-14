# AGENTS.md: Peripheral Status

Context for any AI agent (or human) changing this project. Read this before editing.

## What it is

A small Windows desktop widget (bottom-right corner, always-on-top, minimizes to the system tray) showing the battery level and charging status of the owner's wireless devices:

| Device | Connection used | What can be read |
|---|---|---|
| Logitech G733 headset | Lightspeed USB receiver, VID 046D PID **0AFE** | Voltage + flags over HID++ → % (G HUB curve), charging, fully charged |
| Keychron K6 keyboard | Bluetooth classic (VID 05AC PID 024F, it imitates an Apple keyboard) and/or USB cable | Bluetooth HID "Battery Strength" value → shown as % (only refreshed when the keyboard reconnects). Cable → "Wired" with a charging bar from the last Bluetooth % |
| Fantech gamepad ("WGP15V2S", pairs over Bluetooth as "Fantech EOS PRO V2S") | 2.4 GHz dongle or Bluetooth | **No battery data in any mode** → row shows only the connection ("Dongle / cable" or "Bluetooth"), no value, no bar (`NoBattery`) |

Platform: Windows 11, single user. Stack: **C# / .NET 10 / WPF** (+ WinForms only for `NotifyIcon`), NuGet `HidSharp` 2.1.0, WinRT APIs via `net10.0-windows10.0.19041.0`.

## Owner preferences (keep these)

- **Widget UI text is in English.** The owner chats in Indonesian, but the UI stays English.
- Owner wants honest values: never show a made-up %. A device that sends no battery data shows only how it is connected (owner's request for the Fantech), not "N/A".
- G733 numbers should match Logitech G HUB as closely as possible.
- Auto-start at sign-in is ON. Start Menu shortcut "Peripheral Status" exists.
- Tray icon = the app icon (not a dynamic status icon). Status is in the tray tooltip and in the right-click menu.
- Tray right-click menu is styled like the Claude desktop app's tray menu: dark (#2B2B2B), rounded corners (Windows 11 DWM), roomy rows, no check boxes (toggles show a drawn check mark on the right). Order: Show/Hide widget, Refresh now, Reset widget position | "Devices ›" (only when a device is connected; opens a side menu, so many devices don't make the main menu long: gray "Click a device to show or hide it", then one row per connected device with the name only, owner found the status too long there; ✓ = shown, hidden ones gray without ✓), "Updated X min ago" | Always on top, Start with Windows | "Update available: vX.Y" (only when a newer release exists), gray "Peripheral Status v1.1.2", Exit.
- Row text rules (keep consistent): value = % (or "~X%" estimate, "Wired" for K6 on cable, empty for a device with no battery data, "—" when not connected). Detail = connection only ("Wireless", "Bluetooth", "Dongle / cable"), or "Charging · was X%" (K6: "Charging · was X% on BT"), "Fully charged · was X%", or why it is not connected. No mV or other technical text. The bar has the same length on every row (spans the text and value columns); fully charged = plain green.
- Only connected devices get a row (widget, tray menu, tooltip); "No devices connected" when none. A dragged widget is anchored by its bottom edge (`settings.json` `bottom`), so it grows upward as rows appear.
- Other connected devices show up by themselves (`Providers/DeviceDiscovery.cs`):
  - paired Bluetooth devices that are connected: % from the Windows battery property if it has one, otherwise connection only ("Bluetooth");
  - external USB input devices (dongle or cable): HID collections whose instance id starts `HID\VID_`, whose parent is a `USB\` device (drops G HUB's virtual keyboard), and whose container is not the computer's own `{00000000-0000-0000-FFFF-FFFFFFFFFFFF}` (drops the laptop's ITE keyboard etc). Only keyboard / mouse / joystick / gamepad / consumer-control usages; a consumer-control-only device is shown as audio (USB microphones and speakers, e.g. the owner's Thronmax MDrill One Pro mic, which Windows lists under Audio). One row per device container, named by Windows' container name, detail "Dongle / cable", no battery (`NoBattery`).
  - Never twice: configured devices are skipped by exact name (plus the paired names their providers matched, `BluetoothProvider.ClaimedNames`, so a "Keychron K6 Pro" is not swallowed by a configured "Keychron K6") and by USB VID/PID (`usbMatch`, the Logitech receiver PIDs); XInput "IG_" collections are left to a gamepad entry that has no `usbMatch`; Bluetooth classic + LE sides and USB collections are deduplicated by address, container and name.
  - Read-only: it never connects, disconnects or pairs, and sends nothing to a device.
- Hide / unhide: the tray menu's "Devices ›" side menu lists every connected device (✓ = shown on the widget); clicking a row toggles it and keeps both menus open (flag set in the side menu's `ItemClicked`, which comes before the menus close, and cleared with `BeginInvoke` after the click; a row's `Click` comes too late, checked on .NET 10). Hidden names are saved in `settings.json` `hiddenDevices`. A hidden device stays off the widget and the tooltip and gets no notices, but is still logged in history.csv.
- Charging look: bar is green up to the level when charging started and blue for what was gained since, with a light sweeping left → right over the blue part.

## Version

- Name: **Peripheral Status** (`PeripheralStatus.exe`, `App.AppName`). Up to v1.0 it was "Battery Widget" (`BatteryWidget.exe`). The source folder, project file and C# namespace were renamed to `PeripheralStatus` too (v1.1.1+). Kept on purpose: the single-instance mutex / show event names `BatteryWidget.*` (an old and a new copy never run together) and the fallback data folder `%APPDATA%\BatteryWidget` when it already exists (else `%APPDATA%\PeripheralStatus`). On start, `TrayIcon.MigrateFromOldName()` moves the HKCU Run value `BatteryWidget` → `PeripheralStatus` (pointing at the running exe) and the Start menu shortcut "Battery Widget.lnk" → "Peripheral Status.lnk"; install.ps1 does the same.
- Current: **1.1.2** (git tag `v1.1.2`; v1.0 was the "Battery Widget" build). Numbering is Semantic Versioning MAJOR.MINOR.PATCH (owner asked for it): fix / small UI tweak = PATCH, new feature = MINOR, breaking devices.json or settings = MAJOR; a trailing `.0` is dropped in tags and names (v1.1 = 1.1.0). `UpdateChecker` compares as `System.Version`, so 1.1.10 > 1.1.9. The only place to change it is `<Version>` in `PeripheralStatus.csproj`; the widget footer (bottom right, "v1.1.2") and the tray menu ("Peripheral Status v1.1.2", gray, above Exit) read it from the assembly (`App.VersionText`). Bump it, update README, and tag `vX.Y` when releasing a change.
- Releases: `release.ps1` builds `dist\PeripheralStatus-vX.Y.zip` (exe, devices.json, install.ps1, README.md; `dist/` is git-ignored) and refuses if the exe contains the user name or the project folder name. Release builds are deterministic with `ContinuousIntegrationBuild` + embedded pdb, so source paths become `/_/...` (checked: no local path in the v1.0 exe). The zip is attached to a GitHub Release (`gh release create`).
- Update check (`Core/UpdateChecker.cs`): one anonymous GET to `api.github.com/repos/fahmad26/peripheral-status-widget/releases/latest` 1 min after start, then every 24 h; generic User-Agent, no personal data. Drafts and pre-releases are ignored. A newer tag shows a notice once and the tray row "Update available: vX.Y" (opens the release page; only URLs on this repo are opened). No release (404) counts as checked; offline or rate-limited (60 anonymous requests/hour per IP, shared with others on the same address) = try again in 1 h. v1.0 is published: https://github.com/fahmad26/peripheral-status-widget/releases/tag/v1.0 (`gh` is installed and logged in on this PC, so `gh release create vX.Y dist\PeripheralStatus-vX.Y.zip --verify-tag` works).

## Layout

```
AGENTS.md            this file
README.md            user-facing usage
.gitignore           keeps App/, bin/, obj/ and runtime data (history, logs, settings) out of git
release.ps1          builds the GitHub release zip into dist\ (checks the exe holds no local paths)
install.ps1          sets auto-start (HKCU Run "PeripheralStatus"), creates Start Menu shortcut, starts the app; uses PeripheralStatus.exe next to it (release zip) or in App\
App/                 published build that actually runs (PeripheralStatus.exe + devices.json + runtime data files); not in git, build it
PeripheralStatus/    source
  PeripheralStatus.csproj
  devices.json       device list (copied to App/ on publish)
  App.xaml(.cs)      startup, single instance, timers, refresh loop, notifications, history/error logs
  Core/Models.cs     DeviceStatus, DeviceConfig, AppConfig, UserSettings, JSON source-gen context
  Core/DeviceChangeWatcher.cs   WM_DEVICECHANGE (arrival/removal only) → refresh
  Providers/LogitechHidppProvider.cs   HID++ 2.0 reader + receiver event listener
  Providers/LogitechBatteryModel.cs    voltage → % using G HUB's power model file
  Providers/BluetoothProvider.cs       BT connection, Windows battery property, HID Battery Strength, USB cable
  Providers/DeviceDiscovery.cs         other connected Bluetooth and USB/dongle devices, added automatically
  Providers/GamepadProvider.cs         Windows.Gaming.Input → XInput → Bluetooth fallback
  Providers/DemoProvider.cs            fake charging row for `--demo`, StateProvider for `--states`
  UI/MainWindow.xaml(.cs)   the widget (dark card, rows, bars, shimmer animation, drag to move)
  UI/DeviceRow.cs           view model per row (value text, bar segments, colors)
  Core/ReadGuard.cs         time limit + no overlap for every read
  Core/UpdateChecker.cs     GitHub latest-release check
  UI/TrayIcon.cs            NotifyIcon, dark custom-rendered menu (DarkMenuRenderer), tooltip, balloons, "Start with Windows"
  Assets/app.ico, app-256.png, make-icon.ps1   app icon (regenerate with the script)
```

## Build, run, test

```powershell
cd PeripheralStatus
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o ..\App
```

- The running exe locks `App\PeripheralStatus.exe`: stop it first (`Get-Process PeripheralStatus | Stop-Process`), publish, start it again.
- `PeripheralStatus.exe --dump` reads every device once, writes `dump.txt`, and exits (works while another instance runs). Use it to check providers without the UI.
- `PeripheralStatus.exe --demo` adds a fake charging row to preview the charging bar/animation.
- `PeripheralStatus.exe --hidden` starts in the tray.
- `PeripheralStatus.exe --states [g733|k6|fantech|other]` shows one fake row per state each provider can produce (no notices, no history), to check the rows look consistent. `StateProvider` in `Providers/DemoProvider.cs` must be kept in step with the providers' texts.
- `PeripheralStatus.exe --menu-preview` opens the tray menu and its Devices side menu by itself after 4 s (stays 15 s) so it can be screenshotted.
- Tray menu sizing: the drop-down's auto size ignores item sizes, so `TrayIcon.SizeItems(menu)` sets every item and the menu size by hand (main menu and Devices side menu) (DPI-scaled). Without that, the right side (check marks) gets cut off.
- Single instance: a second launch signals the first (named event `BatteryWidget.ShowWidget`) to show the widget, then exits.
- Runtime files (next to the exe, or `%APPDATA%\PeripheralStatus` if that folder is not writable): `settings.json` (topmost, hidden, position, hiddenDevices; written to a .tmp file first, then moved), `history.csv` (every reading of a device that has battery data; connection-only devices are not logged; use it to verify accuracy over time; rows older than 30 days are pruned at start and every 6 h, no more history.old.csv), `error.log` (capped at 1 MB: trimmed to the newest ~500 KB), `last-logitechg733.txt` (last on-battery %), `dump.txt`.
- No automated tests. Verify by `--dump`, screenshots, and `history.csv`.
- Note for agents running inside a sandboxed shell: registry (HKCU) and `%APPDATA%` writes may be virtualized. Run `install.ps1` or registry changes from the owner's real terminal.

## Refresh model

- Timer every `refreshSeconds` (60) from `devices.json`.
- Immediate refresh on `DBT_DEVICEARRIVAL` / `DBT_DEVICEREMOVECOMPLETE` for all device interface classes: read after 0.3 s, then again 2.5 s and 5 s later (Bluetooth and the receiver need a few seconds; a full read takes < 1 s). A new event restarts the steps. `DBT_DEVNODES_CHANGED` is deliberately ignored (Windows sends it every ~30 s).
- `Core/BluetoothConnectionWatcher.cs`: WinRT `DeviceWatcher` on paired Bluetooth classic + LE association endpoints, watching `System.Devices.Aep.IsConnected`. A paired device that (dis)connects often only flips that flag with no arrival message, which made the widget wait for the 60 s timer (owner noticed the delay). Restarts itself 30 s after an abort. Read-only.
- `--log-events` writes each trigger and each refresh result with millisecond times to `events.log` (git-ignored), to measure delays.
- Logitech receiver listener: background readers on the receiver's HID++ collections; HID++ 1.0 connection notices (0x41) or HID++ 2.0 events (swid 0) trigger a refresh, at most every 15 s. Not yet confirmed with a real headset on/off.
- Overlapping refresh requests are queued (`_pending`), never run in parallel.
- Every read (each configured provider, and discovery) goes through `Core/ReadGuard.cs`: 10 s limit; a read still running is waited on again instead of starting a second one (providers keep state and must never run twice at once); a timeout or exception is written to error.log and the last good result is used (else the device is treated as not connected). Do not call providers directly from new code.
- The Logitech listener stops all its readers together when one ends (receiver unplugged) and swallows the expected unplug errors, so nothing piles up and error.log stays quiet.
- The Logitech read skips a device index as soon as its first request gets no reply at all, and tries the index that answered last time first, so a read with the headset off stays well under the 10 s limit.

## Device details and findings

### Logitech G733 (HID++ 2.0)

- Long report 0x11, 20 bytes, device index 0xFF (also tries 1-3). Our software id is 0x0D (G HUB uses 0x0A) so replies can be told apart.
- Feature lookup through root (index 0, fn 0) for 0x1004 Unified Battery, 0x1000 Battery Status, then 0x1F20 ADC Measurement. **The G733 only has 0x1F20** (feature index 8 on this unit).
- 0x1F20 fn 0 reply: bytes 4-5 = millivolts (big endian), byte 6 = flags. Verified on this headset:
  - bit0 = reading valid
  - bit1 = on USB power (charging)
  - bit2 = **charge complete** (seen as flags 0x07 exactly when G HUB showed 100% on the cable)
- **Voltage → %**: G HUB ships a power model per device: `C:\ProgramData\LGHUB\depots\<n>\g733_0afe\battery_0afe.xml`. Its `<discharge>` table is time, voltage (V), energy used (mWh), and % left = 1 − used/total (total ≈ 3122 mWh). ≥ 3.871 V = 100%. `LogitechBatteryModel` loads `battery_<pid>.xml` at runtime from the G HUB depots and falls back to a built-in copy of the G733 table. **Do not go back to a generic Li-ion curve**: it showed 67% at 3.903 V while G HUB showed 100%.
- The curve is very flat (about 1% per mV), so the provider averages the last 3 readings and, while on battery, does not let the % go back up (noise).
- **Charging %**: the voltage is useless while charging (G HUB's own `<charging>` table sits at ~3.99 V from 7% to 100%). The estimate is time-based: start % (last on-battery %) + elapsed / `chargeMinutes` (default 150, **a guess, not yet calibrated against G HUB**). Never decreases, capped at 99. 100% only from the charge-complete flag.
- The last on-battery % is saved to `last-logitechg733.txt` so "charging from X%" survives restarts.

### Keychron K6 (Bluetooth HID)

- Windows has no battery property (`{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2`) for it.
- Its BT HID collection `col04` declares Input report **id 3, usage 0x00060020 (Generic Device Controls: Battery Strength)**, 8 bits, 0-100. Read with `HidD_GetInputReport` (open with access 0).
- The keyboard answers GET_REPORT with whatever report it has cached (ids 0x2C, 0x17 appear), so retry until `buf[0] == 3`.
- It reported 100 for a long time, then 99 on 2026-12-12 after a cable charge, so it does move. The owner asked to see the % over Bluetooth, so `"stepped": false` now: the widget shows the raw % with detail just "Bluetooth" (owner found a longer note unnecessary). `"stepped": true` would show **High (≥70) / Medium (30-69) / Low (<30)** instead. Marked `PercentReliable = false`, so it never triggers "Fully charged".
- Over the USB cable the K6 exposes **no** battery usage at all (checked every collection; there is only a vendor collection FFFF0001 and a 65-byte feature report, likely the firmware updater: do not poke). Cable mode (owner's design): value text "Wired", detail "Charging · was X% on BT" (just "Charging" with an all-blue bar when no Bluetooth % is known yet), bar green up to the last Bluetooth % and animated blue from there to 100% (`ChargeStartLevel` = last %, `ApproxLevel` = 100, `PercentReliable = false`). The last Bluetooth % is saved to `last-keychronk6.txt` whenever the K6 is on Bluetooth without the cable. Community QMK for the K6 disables Bluetooth, so firmware is not a route to a real %.
- **The K6 only computes the battery value when it (re)connects over Bluetooth**, e.g. after waking from its auto-sleep. GET_REPORT returns that same value until the next reconnect; a 2-minute passive listen got no spontaneous reports. history.csv 2026-12-12: 97 → (reconnects) 79 → 78 → 64. **Do not try to force a reconnect.** Tested once with the owner's OK (2026-12-12): `BluetoothSetServiceState` (HID service off, then on) works without admin, but the K6 did not reconnect by itself and Windows **dropped the pairing** (remembered/authenticated = false, no services); the owner had to re-pair. Disabling the devnode needs admin and also drops typing. If a read fails while connected, the last saved value is shown instead of "N/A".
- USB present (`USB\VID_05AC&PID_024F` with `System.Devices.Present`) → wired look (see above).
- Keychron says Macs can't read the keyboard's battery % and its Fn+B check is "inaccurate": treat the value with suspicion. `history.csv` is there to confirm whether it ever drops.

### Fantech gamepad

- Dongle mode: enumerates as a **wired Xbox 360 controller (045E:028E)**. XInput reports `BATTERY_TYPE_WIRED`, and Windows.Gaming.Input returns a fake "full" report for non-wireless controllers. That fake 100% was a past bug: wired/dongle controllers are now skipped in WGI and shown as "Dongle / cable". With `usbMatch` set (`VID_045E&PID_028E`), the dongle is detected by its own USB id instead of "the first XInput controller", so another controller is not shown under the Fantech name and can be found by discovery instead (a genuine wired Xbox 360 pad has the same id and would still count as the Fantech). Without `usbMatch` the first XInput controller is used and discovery leaves XInput ("IG_") collections alone. The dongle and the USB cable both enumerate as 045E:028E with bus description "Controller" and port-based instance ids, so they cannot be told apart yet (not tested with the cable).
- Bluetooth mode: "Fantech EOS PRO V2S", VID 1949 PID 0402 (Fire TV-style HID). Descriptor has only buttons/axes (report id 7) and consumer keys (id 2): no battery usage, no feature/output reports, GET_REPORT fails (error 87), no Windows battery property. Shown as just "Bluetooth".
- It also has a BLE side (same name, its own BLE address) with only vendor GATT services (d7f010e0-660d-46e9-96c3-19c4148bdab5: write/notify; 0xFF12: FF13 write, FF14 notify, FF15 read = 00000000). No Battery Service (0x180F); passive notify listen for 25 s got nothing. Sending unknown commands to the write characteristics was deliberately not tried (could change settings or firmware state). No Fantech PC/phone app exists for this pad.
- The other Fantech device on this PC, "HELIOS NEO UX3V2S" (B6A4:40A0), is a mouse and is **not** in the widget.

## Notifications (App.Notify)

- "Low battery": % or coarse level ≤ `lowBatteryPercent` (20) while not charging. Once per event, re-armed after charging or rising 5 points above the threshold.
- "Fully charged": `Full` flag, or 100% while charging (only if `PercentReliable`), or charging stopped by itself at ≥95%. Once per charge. (Restarting the app while a device is full shows it once more.)

## devices.json

```json
{ "refreshSeconds": 60, "lowBatteryPercent": 20, "devices": [
  { "name": "Logitech G733", "type": "logitech-hidpp", "icon": "headset", "vendorId": "046D", "productIds": ["0AFF","0AFE","0AB5"], "chargeMinutes": 150 },
  { "name": "Keychron K6", "type": "bluetooth", "icon": "keyboard", "bluetoothName": "Keychron K6", "usbMatch": "VID_05AC&PID_024F", "stepped": false },
  { "name": "Fantech WGP15V2S", "type": "gamepad", "icon": "gamepad", "nameContains": "", "bluetoothName": "Fantech EOS PRO", "usbMatch": "VID_045E&PID_028E" } ] }
```

`chargeMinutes` is optional (default 150). Icons: headset, keyboard, gamepad, mouse, audio, mic, device.

## Known gaps / ideas

- Calibrate `chargeMinutes` against G HUB during a real charge.
- Confirm the receiver listener catches headset on/off.
- Persist "fully charged already notified" so restarts don't repeat the notice.
- `history.csv` is UTF-8 without BOM (Excel may show "·" wrongly).
- Fantech dongle vs USB cable cannot be told apart yet (both show "Dongle / cable").

## Git

- Repo: https://github.com/fahmad26/peripheral-status-widget (public; renamed from `widget_wireless_devices` on 2026-12-13 because non-wireless devices are shown too. The v1.0 exe still asks the old API address: GitHub redirects renamed repos, so it keeps working, but never create a new repo under the old name). Never commit `App/`, `bin/`, `obj/` or runtime data: they hold the owner's readings and local paths. Keep device MAC addresses out of committed files.
