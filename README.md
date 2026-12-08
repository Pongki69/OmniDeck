<div align="center">

<img src="Branding/icon.png" width="120" alt="OmniDeck icon" />

# OmniDeck

**Play your PC games on your Android phone, and keep track of every hour you play.**

[![Latest release](https://img.shields.io/github/v/release/Pongki69/OmniDeck?label=download&color=2ea043)](https://github.com/Pongki69/OmniDeck/releases/latest)
![Windows 10/11](https://img.shields.io/badge/PC-Windows%2010%20%7C%2011-0078D4)
![Android 8+](https://img.shields.io/badge/phone-Android%208%2B-3DDC84)
![Encrypted](https://img.shields.io/badge/stream-AES--256--GCM-8A2BE2)

[Download](https://github.com/Pongki69/OmniDeck/releases/latest) · [Screenshots](#screenshots) · [How it works](#how-it-works) · [Playtime stats](#playtime-stats-and-google-sign-in) · [Security](#security) · [Development](#development)

<br/>

<img src="docs/screenshots/pc-home.jpg" width="900" alt="OmniDeck on the PC: the home page" />

</div>

---

OmniDeck has two parts: a **Windows app** that captures your screen and sound, and an **Android app** that shows the stream and sends your touches, controller and keyboard back. In the background the PC app also works as a **playtime tracker**. It records every session of every game, whether or not you stream, and the phone shows the stats as charts.

## Features

| | |
|---|---|
| 🎮 **Stream games** | Up to 4K and 120 FPS with hardware encoding (NVIDIA NVENC or AMD AMF) in H.264, HEVC or AV1, with sound. |
| 🕹️ **Controls** | Touch controller with a layout editor, Bluetooth/USB gamepads, touchpad mouse, and a full PC keyboard with Ctrl, Alt, Win and F-keys. Input reaches the PC as a virtual Xbox 360 controller. Use one input at a time, or the controller and mouse together for games that don't switch by themselves. |
| 📚 **Game library** | Finds Steam and Epic games by itself. Add any other game by hand, give each game its own stream settings, and launch games from the phone. |
| ⏱️ **Playtime tracker** | Counts time per game, per session and per day while OmniDeck sits in the tray. It can pause when the game isn't in front or you stop playing. |
| 📊 **Stats on PC and phone** | Today as one bar per session, plus week, month and year charts with per-game bars. Pick any colour for each game with a drag-and-drop colour picker. |
| ☁️ **Google sign-in** | Stats sync to the cloud and are backed up to your own Google Drive. Plays recorded offline upload when the PC is back online. |
| 📈 **Performance** | Game FPS, frame time, CPU/GPU usage, temperature and power, plus an optional on-screen overlay. |
| 🔐 **Private** | PIN or password pairing, end-to-end encryption, and no hooks into games. |

## Screenshots

### PC app

| | |
|:---:|:---:|
| <img src="docs/screenshots/pc-library.jpg" alt="Library" /> | <img src="docs/screenshots/pc-game-page.jpg" alt="A game's page" /> |
| **Library**: your games, with playtime and the last 7 days | **Game page**: trailer, stats and a stream profile per game |
| <img src="docs/screenshots/pc-stats.jpg" alt="Stats" /> | <img src="docs/screenshots/pc-stats-colours.jpg" alt="Colour picker" /> |
| **Stats**: playtime ranked by game | **Colours**: drag to pick each game's chart colour |
| <img src="docs/screenshots/pc-stream.jpg" alt="Stream page" /> | <img src="docs/screenshots/pc-performance.jpg" alt="Performance page" /> |
| **Stream**: address and PIN to pair the phone | **Performance**: game FPS, CPU and GPU |
| <img src="docs/screenshots/pc-settings.jpg" alt="Settings" /> | <img src="docs/screenshots/pc-quick-menu.jpg" alt="Quick menu" /> |
| **Settings**: display and sound while streaming | **Quick menu**: Ctrl+G or a controller, from any page |

### Phone app

<p align="center">
  <img src="docs/screenshots/phone-connect.jpg" width="300" alt="Connect to a PC" />
  &nbsp;
  <img src="docs/screenshots/phone-settings.jpg" width="300" alt="Phone settings" />
</p>
<p align="center">
  <img src="docs/screenshots/phone-on-screen-controls.jpg" width="620" alt="On-screen controls over the stream" />
</p>
<p align="center">
  <img src="docs/screenshots/phone-controller-layout.jpg" width="620" alt="Controller layout editor" />
</p>

<p align="center"><sub>Connect with one tap · settings · on-screen controls · the controller layout editor and button mapping</sub></p>

## How it works

```mermaid
flowchart LR
    subgraph PC["🖥️ Windows PC: OmniDeck.exe"]
        CAP["Screen + sound capture<br/>(FFmpeg, NVENC / AMF)"]
        PAD["Virtual Xbox controller<br/>(ViGEmBus)"]
        TRK["Playtime tracker"]
        LIB[("Library + stats<br/>on the PC")]
        TRK --> LIB
    end

    subgraph PHONE["📱 Android: OmniDeck app"]
        VIEW["Video player"]
        CTRL["Touch controls, gamepad,<br/>touchpad, keyboard"]
        STATS["Stats charts"]
    end

    subgraph CLOUD["☁️ Your Google account"]
        FS[("Firestore:<br/>your stats")]
        DRIVE[("Google Drive<br/>app folder backup")]
    end

    CAP -- "encrypted video + audio (UDP)" --> VIEW
    CTRL -- "encrypted input (UDP)" --> PAD
    LIB -- "upload after each change" --> FS
    LIB -- "hourly backup" --> DRIVE
    FS -- "download when you open stats" --> STATS
```

1. **Pairing.** The phone finds the PC on your Wi-Fi, or you type its address. You enter the 6-digit PIN shown on the PC, or set an access password once and skip the PIN from then on. Both sides agree on fresh encryption keys for every connection.
2. **Streaming.** The PC captures the monitor with Windows' Desktop Duplication and encodes it on the graphics card. It sends the video and sound to the phone over UDP. The phone decodes it in hardware and sends input back the same way.
3. **Input.** Taps, sticks and buttons become a virtual Xbox controller on the PC, so games see an ordinary gamepad. Mouse and keyboard from the phone are off until you allow them on the PC.
4. **Tracking.** The tracker watches which programs are running and which window is in front, and writes sessions to the library on the PC. It runs whenever OmniDeck is open, tray included, so you don't need to stream.
5. **Syncing.** When you're signed in with Google, the PC uploads your stats to your Firebase database and backs them up to a hidden app folder in your Google Drive. The phone signs in with the same account and downloads them. It keeps a copy, so the stats still show offline.

> [!NOTE]
> The phone and PC connect directly: on the same Wi-Fi, or from anywhere with [Tailscale](https://tailscale.com) on both. The stream never passes through a cloud server. Only your stats go to the cloud, and only after you sign in.

## Getting started

### 1. Install on the PC

1. Download **`OmniDeck-Setup.exe`** from the [latest release](https://github.com/Pongki69/OmniDeck/releases/latest) and run it.
2. Keep these options in Setup if you want them:
   - **ViGEmBus**: needed for the phone's controls to appear as an Xbox controller. It's a third-party kernel driver whose project is [retired](https://docs.nefarius.at/projects/ViGEm/End-of-Life/). Streaming works without it, but controller input doesn't.
   - **Game FPS readings**: adds your Windows account to the built-in *Performance Log Users* group, which PresentMon needs. It takes effect after you next sign in to Windows.
   - **Secure Desktop Helper**: lets the phone see and answer UAC prompts and the lock screen. See [below](#uac-prompts-and-the-lock-screen).
3. Setup adds a firewall rule for UDP port 9050, limited to private networks and your local subnet. Windows asks for administrator approval.

### 2. Install on the phone

Download **`OmniDeck.apk`** from the same release and install it. Android may ask you to allow installs from your browser.

### 3. Connect and play

1. Open OmniDeck on the PC. The **Stream** page shows the PC's address and PIN.
2. On the phone, tap the PC in the list, or enter its address, then type the PIN.
3. Pick resolution, frame rate and quality in the phone's **Settings**. For 120 FPS the PC monitor has to run at 120 Hz or more.

### 4. Use it as a tracker (optional)

In the PC app's **Settings**, turn on **Start with Windows**, **Start hidden in the tray** and **Keep running when closed**. OmniDeck then sits in the tray and records your playtime. While it's hidden, animations stop and memory goes back to Windows, so it uses close to 0% CPU.

## Playtime stats and Google sign-in

| Where | What you see |
|---|---|
| **PC → Library** | Each game's playtime, last played, and session history |
| **PC → Stats** | Totals, a ranking and charts across all your games. **Today** shows one bar per session. **Colours** sets each game's colour. |
| **Phone → Account & stats** | **Today / Week / Month / Year / All** charts with per-game coloured bars. Tap a bar for that day's games, tap a game to see the days you played it, and use ‹ › to step back to earlier periods. **Colours** picks each game's colour on the phone. |

**Sign in** with Google on both apps: on the PC under *Settings → System → Google account*, on the phone under *Account & stats*. Use the same account on both.

What goes to the cloud:
- Game names, small icons, playtime, sessions and the PC's name.
- Never your passwords, game paths, cover art, or anything about the stream.

You can also **export and import** stats as a JSON file on either app, without an account. Setting up your own Firebase project is covered in [docs/CLOUD_SETUP.md](docs/CLOUD_SETUP.md).

## Phone controls

<details>
<summary><b>Layout editor</b></summary>

Settings → **Edit control layout** moves, resizes and hides every control. Start from Full, Compact or Left-handed, then change each button's text, shape, colour, opacity or artwork. Group controls into drawer folders if you like. The **Game screen** tab sizes the stream preview and places touch controls over it.
</details>

<details>
<summary><b>Camera, sensitivity and gamepads</b></summary>

- Drag on any free area to move the camera.
- Tap **Sens** during a stream to set left/right and up/down sensitivity separately (up to 400%) and the video size (50–100%).
- The right camera can be a joystick or **Touch drag**.
- Bluetooth and USB gamepads, Guide button included, go to the PC through the same virtual Xbox controller.
</details>

<details>
<summary><b>Mouse and keyboard</b></summary>

Allow mouse and keyboard on the PC first, under **Allow mouse and keyboard from phone** or with `--mouse`. Then:

- **Pad** turns the free area into a touchpad: drag to move, tap to click, two-finger tap to right-click.
- **Kbd** opens the phone keyboard. Each key goes to the PC as you type; nothing is shown or saved on the phone.
- The key toolbar has sticky **Ctrl / Alt / Shift / Win** (long-press to lock), **Fn** for F1–F12, Esc, Tab, Home/End, PgUp/PgDn, PrtScr, arrows, and shortcuts like Ctrl+C, Ctrl+V and Alt+Tab.

Modifiers are pressed and released with each key in one go, so a key can never stay stuck down on the PC.

By default the PC uses one input at a time: touching the mouse hides the virtual controller, and a controller button brings it back. Some games only notice a controller that stays plugged in. For those, turn on **Controller and mouse together** in the phone's *Display & controls* settings, and both stay connected.
</details>

## PC app

| Page | What's on it |
|---|---|
| **Stream** | Address, PIN, live stream details, connection quality and **End stream** |
| **Library** | Your games, filters, search, launch, per-game stream profiles, display and sound settings, trailers (paused while a game runs or OmniDeck is in the background) |
| **Performance** | Game FPS and frame time, stream FPS, CPU/GPU usage, temperature and power, and the on-top overlay |
| **Stats** | Playtime totals and charts |
| **Settings** | Stream profile, display and sound while streaming, playtime rules, controller shortcuts, theme, startup and tray, Google account, export diagnostics |

<details>
<summary><b>Display and sound while streaming</b></summary>

OmniDeck can switch the streamed monitor to another resolution or refresh rate, mute the PC or move its sound to another output, and stream a virtual display. Everything is put back when the stream ends, or on the next start if the PC crashed mid-stream. Changes are only made after the phone has paired.

- Virtual displays need a driver you install yourself, such as Virtual Display Driver or Parsec VDD.
- On some PCs muting also silences the stream. Use "Play on another device" with an output nobody listens to instead.
- Moving the sound uses an undocumented Windows interface. If an update breaks it, OmniDeck logs that and leaves the sound alone.
</details>

<details>
<summary><b>CPU temperature and power</b></summary>

OmniDeck reads sensors only through what Windows exposes, without installing its own kernel driver, because anti-cheat systems block those drivers. Many PCs, especially AMD Ryzen desktops, don't report CPU temperature or power to Windows. To fill those in, run [HWiNFO](https://www.hwinfo.com) in Sensors-only mode with **Shared Memory Support** turned on, and OmniDeck reads its values. GPU temperature and power come from the AMD or NVIDIA driver.
</details>

<details>
<summary><b>Controller shortcuts</b></summary>

A controller on the PC, or the phone's virtual one, moves around OmniDeck. You can change these hold shortcuts in Settings:

| Shortcut | Does |
|---|---|
| View + Menu | Back to the library |
| View + RB | Toggle the overlay |
| View + Menu + LB + RB (1.5 s) | End the stream |
</details>

<details>
<summary><b>Command-line options</b></summary>

Most settings are in the apps. These apply when the phone leaves them unset:

| Option | Default | Meaning |
| --- | --- | --- |
| `--encoder auto\|nvenc\|amf` | `auto` | `auto` tests NVENC, then AMF |
| `--codec h264\|hevc\|av1` | `h264` | Video codec |
| `--bitrate <Mbps>` | `30` | Lower it if the picture breaks up on weak Wi-Fi |
| `--fps <n>` | `60` | Capture rate |
| `--max-height <px>` | `1080` | Larger desktops are scaled down to this |
| `--output <n>` | `0` | Monitor index |
| `--port <udp>` | `9050` | Streaming port |
| `--pin <digits>` | random | Fixed PIN instead of a new one each launch |
| `--no-pad`, `--no-audio` | off | Stream without the controller or sound |
| `--mouse` | off | Allow mouse and keyboard from the phone at start |
| `--tray` | off | Start hidden in the notification area |
</details>

Settings, the library, stats and cover art are stored in `%LOCALAPPDATA%\OmniDeck`. Logs are in its `logs` folder, and **Export diagnostics** zips them (never the PIN or keys).

## Anti-cheat friendly

OmniDeck **never opens, reads or injects into a game process**:

- Playtime only checks which programs are running and which window is in front.
- Game FPS comes from Intel's [PresentMon](https://github.com/GameTechDev/PresentMon), which reads Windows' own event tracing. It's included in the installer.
- Input arrives as a normal Xbox controller, mouse and keyboard.

This avoids the techniques anti-cheat looks for. Each game's rules are still up to its publisher, and no remote-play tool can promise that every game allows it.

## Security

- **Pairing** needs the PIN, or the PC's access password. One phone connects at a time, and five wrong PINs lock that address out for 30 seconds.
- **Encryption.** Everything after the key exchange is encrypted with **AES-256-GCM**, using keys from a fresh P-256 exchange per connection. That covers the PIN, controls, typed text, video and sound.
- **PC identity.** The PC has a permanent identity key, encrypted to your Windows account. The phone remembers it after the first pairing and refuses to connect if it changes. Do the first pairing on a network you trust.
- **Access password.** The password never leaves the phone; both sides derive the same key from it. It's stored with DPAPI on the PC and the Android Keystore on the phone, and never uploaded.
- **Port 9050.** Never forward it to the internet. Use Tailscale for play away from home.

### UAC prompts and the lock screen

Windows draws UAC prompts and the lock screen on a separate secure desktop that normal apps can't see, so the stream pauses there by default. The optional **Secure Desktop Helper** works like other remote-desktop tools:

- A Windows service (LocalSystem) keeps a helper in your session. It captures and types on the secure desktop only while one is showing.
- It only talks to an OmniDeck copy an administrator approved, checked by SHA-256 hash. After an update, Settings asks you to approve the new version once.
- It never changes Windows' UAC settings. Its log is `%ProgramData%\OmniDeck\secure-desktop-helper.log`.

A program already running as you could misuse the helper through OmniDeck, and anything running as administrator can do far more anyway. Remove the helper in Settings if you don't need it.

## Updates

Both apps check GitHub Releases when they open and offer **Update to x.y.z**. Update both together, because their versions need to match. The PC only installs a download signed with the release key. Android only installs an APK signed with the same key as the one already installed.

## Development

| | Path | Stack |
|---|---|---|
| PC app | `HostServer/` | C#, .NET 8, WPF. Tests in `HostServer.Tests/` (xUnit) |
| Phone app | `MobileClient/` | Kotlin, Jetpack Compose. Tests in `app/src/test` |
| Installer | `Installer/OmniDeck.iss` | Inno Setup |

```powershell
dotnet test HostServer.Tests -c Release
cd MobileClient; $env:JAVA_HOME = "..\.tools\jdk"; ..\.tools\gradle-8.9\bin\gradle testDebugUnitTest assembleDebug
```

Toolchains for the phone app live in `.tools/`, which isn't checked in. The wire format is in `HostServer/Network/Protocol.cs` and `MobileClient/.../net/Protocol.kt`. Both test suites check the same golden bytes, so the two sides can't drift apart. Set `OMNIDECK_DATA_DIR` to run a development copy with its own data beside the installed one.

<details>
<summary><b>Publishing a release</b></summary>

Pushing a version tag runs `.github/workflows/release.yml`. It tests both apps, builds them, adds FFmpeg and PresentMon, signs everything and publishes the release.

```powershell
git tag v1.2.3
git push origin v1.2.3
```

Repository secrets (Settings → Secrets and variables → Actions):

| Secret | For |
|---|---|
| `ANDROID_KEYSTORE_BASE64`, `ANDROID_KEYSTORE_PASSWORD` | Signing the APK |
| `UPDATE_SIGNING_KEY` | Signing the PC update download |
| `CLOUD_PROJECT_ID`, `CLOUD_API_KEY`, `CLOUD_WEB_CLIENT_ID` | Google sign-in in the phone app ([setup](docs/CLOUD_SETUP.md)) |

Back up the signing keys outside this repository. Without the Android key, new APKs can't update installed apps. Without the update key, the PC app won't accept new versions.
</details>

<details>
<summary><b>Changing the app icon</b></summary>

Save the artwork as `Branding/icon.png`, run `python Branding/apply_icon.py`, and rebuild.
</details>

## Third-party components

[FFmpeg](https://ffmpeg.org) (GPL build), [PresentMon](https://github.com/GameTechDev/PresentMon) (MIT), [ViGEmBus](https://github.com/nefarius/ViGEmBus) (BSD-3-Clause) and [Microsoft Edge WebView2](https://developer.microsoft.com/microsoft-edge/webview2/). See [Installer/THIRD_PARTY_NOTICES.txt](Installer/THIRD_PARTY_NOTICES.txt).
