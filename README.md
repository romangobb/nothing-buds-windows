![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)
![Platform: Windows 10/11](https://img.shields.io/badge/platform-Windows%2010%2F11-0078D4?logo=windows)
![Release: v1.2.1](https://img.shields.io/badge/release-v1.2.1-orange)
![Unofficial](https://img.shields.io/badge/unofficial-not%20affiliated%20with%20Nothing-informational)

# NothingBuds for Windows

A desktop dashboard for Nothing and CMF earbuds and headphones. Battery, noise
control, EQ, touch controls, find my buds and a set of automations, straight
from your Windows PC. No phone, no account, no internet connection.

![Overview](docs/screenshots/overview.png)

> **Unofficial.** This is a community project. It is not affiliated with,
> sponsored by or endorsed by Nothing Technology Limited. It does not update
> firmware; use the official app for that.

## Contents

- [Features](#features)
- [Screenshots](#screenshots)
- [Supported devices](#supported-devices)
- [Install](#install)
- [Uninstall](#uninstall)
- [Usage](#usage)
- [Troubleshooting](#troubleshooting)
- [Build from source](#build-from-source)
- [Privacy](#privacy)
- [Contributing](#contributing)
- [License, credits and assets](#license-credits-and-assets)

## Features

**Everyday control**
- Battery for the left bud, right bud and case, with a low battery
  notification at 15%.
- Noise cancelling, Transparency or off, and the ANC strength (low, mid, high,
  adaptive).
- EQ presets and a custom bass, mid and treble curve, plus Ultra bass with its
  level.
- Low lag mode for games and video.
- Touch controls: choose what each tap, pinch, press or hold does on each bud
  (or each button on headphones). Saved on the buds, so it works with your
  phone too.
- Dual connection: see the devices your buds know, and connect or disconnect
  them.
- Find my buds: ring the left or right bud, or use the radar, which shows how
  close the buds are from their Bluetooth signal.

**Automations**
- Scenes: one click sets noise control, EQ, bass and low lag together
  (Commute, Focus, Outdoors, Gaming).
- Per-app sound profiles: the buds switch settings while a chosen app is in
  front, and switch back after.
- Smart auto-ANC: uses the PC's built-in microphone to measure room noise and
  switches between ANC and Transparency. Sound is measured in memory only.
- Pause when taken off: when a bud goes into the case or the buds disconnect,
  every playing app is paused; taking them out plays again.
- Game mode: low lag turns on while a full-screen game is in front.
- Sound follows the buds: Windows switches its output to the buds the moment
  they connect.
- Walk-away lock: locks the PC when the buds have been out of range for 30
  seconds (not when they go into the case).
- Earbuds as a PC remote: give a tap signal a PC job, such as mute the mic,
  next slide, screenshot or lock.
- Ctrl+Alt+N hotkey cycles ANC, Transparency and off from anywhere.

**Health and stats**
- Hearing guard: an estimate of how much of the WHO weekly safe listening limit
  (80 dB for 40 hours a week) you have used, with warnings at 80% and 100%.
- Battery health: charge cycles and battery used per hour of listening, week
  by week.
- Weekly report: listening time, top apps and time in each noise mode, with a
  summary notification on Sunday evenings.

**On screen**
- A dark dashboard with five pages, plus a tray icon that shows battery.
- Right-click the tray icon for quick controls.
- A Nothing-style dot-matrix pop-up when the noise mode or EQ changes away from
  the dashboard.
- An optional mini widget, always on top, with battery and noise mode.
- Now playing: the current track from any app, with previous, play and next.

## Screenshots

| Overview | Sound |
|---|---|
| ![Overview](docs/screenshots/overview.png) | ![Sound](docs/screenshots/sound.png) |

| Touch and remote | Automation |
|---|---|
| ![Touch and remote](docs/screenshots/touch-remote.png) | ![Automation](docs/screenshots/automation.png) |

| Health and stats | Devices and app |
|---|---|
| ![Health and stats](docs/screenshots/health.png) | ![Devices and app](docs/screenshots/devices.png) |

| Installer | Uninstaller |
|---|---|
| ![Installer](docs/screenshots/installer.png) | ![Uninstaller](docs/screenshots/uninstaller.png) |

## Supported devices

Models are recognised by their Bluetooth name (renamed buds still work), and the
app finds each one's control channel by itself. Features a model does not have
are hidden rather than shown broken.

| Model | Model ID | Touch controls | Notes |
|---|---|---|---|
| CMF Buds 2a | B185 | Tap | **Tested.** No in-ear sensor; dual connection works |
| CMF Buds Pro 2 | B172, B187, B195 | Tap | Tested by the original author |
| CMF Buds | B168 | Tap | |
| CMF Buds 2 | B179, B197 | Tap | |
| CMF Buds 2 Plus | B184 | Tap | |
| CMF Buds Pro | B163 | Tap | |
| CMF Buds Neo | B193 | Not mapped yet | |
| CMF Neckband Pro | B164 | Press | |
| CMF Clip Pro | B189 | Press | Three-step Ultra bass |
| CMF Headphone Pro | B175 | Button, slider, roller | |
| Nothing Ear (1) | B181 | Tap | |
| Nothing Ear (stick) | B157 | Pinch | |
| Nothing Ear (2) | B155 | Pinch | Personalised ANC |
| Nothing Ear | B171 | Pinch | |
| Nothing Ear (a) | B162, B183 | Pinch | |
| Nothing Ear (open) | B174 | Pinch | |
| Nothing Ear (3) | B173, B201 | Pinch | |
| Nothing Ear (3a) | B190 | Press | |
| Nothing Headphone (1) | B170 | Button, roller | |
| Nothing Headphone (1) Pro | B192 | Button, roller | |
| Nothing Headphone (a) | B186, B198 | Button, roller | Three-step Ultra bass |

Only the CMF Buds 2a and CMF Buds Pro 2 have been tested on real hardware. The
other models follow the command tables of the open-source
[ear-web](https://github.com/radiance-project/ear-web) project. If something
misbehaves on your model, please open an issue and attach the log (see
[Troubleshooting](#troubleshooting)).

**Not included:** firmware updates, and phone-side features such as LDAC and
spatial audio.

## Install

1. Install the free [.NET 9 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/9.0)
   (x64) if you do not have it.
2. Download `NothingBuds-Setup-<version>.exe` from the
   [Releases page](https://github.com/romangobb/nothing-buds-windows/releases)
   and run it.
3. Choose whether it starts with Windows and whether you want a desktop
   shortcut, then press **Install**.

It installs for your user only, with no admin rights, into
`%LocalAppData%\Programs\NothingBuds`, and adds a Start menu entry. Running a
newer setup over an existing install shows **Update** and keeps your settings.

**Requirements:** Windows 10 version 2004 or later, or Windows 11, with
Bluetooth. Pair your earbuds once in Windows Bluetooth settings first: open the
case, hold the setup button for about 2 seconds until the light blinks, then
choose *Add device*.

## Uninstall

Any of these works:

- **Settings, Apps, Installed apps**, find NothingBuds, then **Uninstall**.
- Run `NothingBuds-Uninstall-<version>.exe` from the Releases page.
- Run `Uninstall NothingBuds.exe` in the install folder.

The uninstaller removes the app, its shortcuts and its start-up entry. Your
settings and stats are kept unless you switch on **Also delete my settings and
stats**. Your earbuds stay paired with Windows.

## Usage

1. Open the app, go to **Devices and app**, press **Add device** and pick your
   earbuds. After that, they connect by themselves every time.
2. **Overview** shows battery and noise control; **Sound** has scenes, EQ and
   Ultra bass; **Touch and remote** sets your gestures; **Automation** and
   **Health and stats** hold the rest.
3. Closing the window keeps the app in the tray. Right-click the tray icon for
   quick controls, or choose **Quit** to exit.

## Troubleshooting

- **No device found:** the buds must be paired in Windows and awake (out of the
  case, or in the case with the lid open).
- **Connect fails or keeps dropping:** only one app can hold the control
  connection at a time. Close the Nothing X app on your phone, or a second copy
  of this one.
- **Smart auto-ANC says the microphone is blocked:** allow it in Windows
  Settings, Privacy and security, Microphone, *Let desktop apps access your
  microphone*.
- **Something else:** the log is at `%AppData%\NothingBuds\app.log`. Please
  attach it to bug reports.

## Build from source

You need the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0).

```powershell
git clone https://github.com/romangobb/nothing-buds-windows
cd nothing-buds-windows
dotnet run --project NothingBuds.csproj
```

To build the installer and the uninstaller:

```powershell
powershell -ExecutionPolicy Bypass -File build-installer.ps1 -Version 1.2.1
```

This writes `installer\NothingBuds-Setup-1.2.1.exe` and
`installer\NothingBuds-Uninstall-1.2.1.exe`.

## Privacy

Everything runs on your PC. The app makes no network requests, has no account
and no telemetry. Settings, stats and logs stay in `%AppData%\NothingBuds`. The
smart auto-ANC microphone level is measured in memory and never recorded.

## Contributing

Issues and pull requests are welcome, especially reports from owners of models
other than the CMF Buds 2a and Buds Pro 2. The wire protocol lives in
[Bluetooth/Protocol.cs](Bluetooth/Protocol.cs), the model list in
[Bluetooth/DeviceCatalog.cs](Bluetooth/DeviceCatalog.cs) and the touch control
tables in [Bluetooth/Gestures.cs](Bluetooth/Gestures.cs).

The app has **no third-party dependencies**; please keep it that way. The only
download at build time is Microsoft's own Windows API reference pack, which
`dotnet restore` fetches once.

## License, credits and assets

Released under the MIT license.

The product renders and the Ndot typeface bundled in `Assets/` were taken from
the official Nothing app, and are the part of this project I am least happy
about. Nothing has every right to ask for them to be removed, and they will be
if they do. Everything else here, the protocol implementation and the app, was
written from scratch, with reference to the open-source `ear-web` and `ear-pc`
projects and to traffic observed on real earbuds.
