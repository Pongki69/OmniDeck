# OmniDeck

Streams a Windows PC's screen and audio to an Android phone over local Wi-Fi, and sends the
phone's touch controls back as a virtual Xbox 360 controller (ViGEmBus). The game process is
never hooked, inspected or modified.

## First-time setup

1. Download and run `OmniDeck-Setup.exe` from the [latest GitHub release](https://github.com/Pongki69/OmniDeck/releases/latest). It installs the self-contained Windows app and FFmpeg, and adds a private-network-only, local-subnet firewall rule for the streaming port. Windows asks for administrator permission for this rule.
2. Keep the optional ViGEmBus driver selected in Setup if you want phone touch controls to appear as an Xbox controller on the PC. It is a third-party kernel driver, so its installer asks for administrator permission. The ViGEmBus project is retired; see its [end-of-life notice](https://docs.nefarius.at/projects/ViGEm/End-of-Life/). OmniDeck streaming can still run without this driver, but virtual controller input will not work.
3. Install `OmniDeck.apk` on the phone.

## Running

1. Open OmniDeck from the Start menu or desktop shortcut. The installer includes FFmpeg and the .NET runtime.
2. Put the phone on the same network, open the app, and enter the PC address and PIN shown in the
   window. The PIN changes on each launch unless you pass `--pin`.

Uninstalling OmniDeck removes its firewall rule but leaves ViGEmBus installed because other controller apps may use it. Logs are shown in the window and saved in `%LOCALAPPDATA%\OmniDeck\logs`.

For 120 FPS, set the PC monitor to 120 Hz or higher in Windows display settings and choose 120 FPS
in the app. The stream can't exceed the monitor's refresh rate.

To change the app icons, save the artwork as `Branding/icon.png`, run
`python Branding/apply_icon.py`, and rebuild.

The virtual controller exists only while the phone is connected. Mouse and keyboard input from
the phone are off each time the host starts. Tick **Allow mouse and keyboard from phone** in the
host window (or start it with `--mouse`) before the phone connects.

Physical Android controllers are forwarded as ordinary controller button and stick state to the
same virtual Xbox 360 device. OmniDeck does not inspect or modify game processes, inject into a
game, automate inputs, or add game-specific integrations. This design avoids those techniques,
but each game's current terms and anti-cheat rules are controlled by its publisher and can change;
no remote-input tool can guarantee a publisher will permit it.

Resolution, frame rate, bitrate, codec and sound are chosen in the app's Settings screen. The
resolution, frame rate, bitrate and codec options below only apply if a client leaves them unset.

| Option | Default | Meaning |
| --- | --- | --- |
| `--encoder auto\|nvenc\|amf` | `auto` | `auto` tests NVENC, then AMF, and uses the first that works |
| `--codec h264\|hevc` | `h264` | Video codec |
| `--bitrate <Mbps>` | `30` | Lower this if the picture breaks up on weak Wi-Fi |
| `--fps <n>` | `60` | Capture rate |
| `--max-height <px>` | `1080` | Larger desktops are scaled down to this |
| `--output <n>` | `0` | Monitor index |
| `--no-pad`, `--no-audio` | off | Stream without the controller or sound |
| `--mouse` | off | Start with mouse and keyboard from the phone allowed. Run the host as administrator for games that run elevated |
| `--tray` | off | Start hidden in the notification area (used by "Start OmniDeck when I sign in") |

## PC app

The window opens full screen; **F11** or the title-bar button switches to a normal window, and the
choice is remembered. Pages:

- **Stream**: address and PIN, live stream details, connection quality, missed frames and an
  **End stream** button.
- **Library**: Steam and Epic games are found automatically; add other games or whole folders by
  hand. Filter by Favorites, Recently played or Installed, search, and launch. Each game can have its
  own stream profile (resolution, frame-rate cap, bitrate, codec, playback mode) and its own display
  and sound settings. Anything a game leaves unset uses the global settings, then the phone's.
  Playtime, last played and session history are tracked; the timer can pause when the game isn't in
  front or nobody is playing.
- **Performance**: game FPS and frame time, stream FPS, CPU and GPU usage and temperature. An
  optional on-top overlay shows the same figures over a game.
- **Settings**: global stream profile, display and sound while streaming, playtime rules,
  controller shortcuts, startup and tray, and **Export diagnostics**.

**Display and sound while streaming.** OmniDeck can switch the streamed monitor to another
resolution or refresh rate (including phone shapes such as 2400×1080), mute the PC or move its
sound to another output, and stream a virtual display. Everything is put back when the stream
ends. If the PC crashes mid-stream, it's put back the next time OmniDeck starts. Changes are only
made after the phone enters the right PIN. Notes:
- Virtual displays need a driver you install yourself, such as Virtual Display Driver or Parsec
  VDD. Without one, OmniDeck streams a real monitor.
- On some PCs muting also silences the stream. Use "Play on another device" with an output nobody
  listens to instead.
- Moving the sound uses an undocumented Windows interface that Windows' own sound settings use. If
  a future Windows update breaks it, OmniDeck logs the failure and leaves the sound alone.
- A game profile changed during a stream applies the next time the phone connects. Phone playback
  hints need the phone app from this release.

**Controller.** A controller on the PC, or the phone's virtual controller, moves around OmniDeck.
Hold-button shortcuts (changeable in Settings) are View + Menu to return to the library, View + RB
for the overlay, and View + Menu + LB + RB for 1.5 seconds to end the stream. Games still see those
buttons.

**Anti-cheat.** OmniDeck never opens, reads or injects into a game. Playtime only checks which
programs are running and which window is in front. Temperatures and GPU usage come from standard
Windows counters; OmniDeck installs no kernel driver for them. Game FPS uses Intel's PresentMon,
which reads Windows' own event tracing. PresentMon isn't included: to get game FPS, download
`PresentMon.exe` from github.com/GameTechDev/PresentMon and put it in
`%LOCALAPPDATA%\OmniDeck\tools`. Without it, the game FPS tile shows a dash.

**Startup and tray.** "Start OmniDeck when I sign in" writes `HKCU\...\CurrentVersion\Run\OmniDeck`,
which the uninstaller removes. Closing the window can keep OmniDeck running in the notification area.

**Diagnostics.** Export diagnostics saves recent logs, settings, PC and GPU details, stream details
and the network profile and firewall rule in a zip. It contains local IP addresses but never the PIN
or the PC's private key.

Settings, the library and cover art are stored in `%LOCALAPPDATA%\OmniDeck`. Developers can set
`OMNIDECK_DATA_DIR` to use another folder.

## Phone controls

Settings > **Edit control layout** moves, resizes and hides controls. The controller workspace maps
inputs from the physical controller, while Game screen lets you resize the stream preview and place
touch controls over the full screen. Connected Android gamepads send their standard Xbox controls,
including Guide, through the same virtual controller.

In the layout editor, choose Full, Compact or Left-handed, hide individual controls, and customize
their text, shape, color, opacity or uploaded artwork. Under Actions, **Add controls to** defaults to
**None · Main HUD**. Create a drawer folder when you want one, then choose it explicitly to move
controls into it. Deleting a folder returns its controls to the main HUD.

The right camera can use the on-screen right joystick or **Touch drag**. Touch drag hides that
joystick and translates physical right-stick movement into relative camera motion; press physical
R3 to pause or resume that camera input. During a stream, **Sens** also adjusts the displayed video
size from 50% to 100% without changing the PC capture resolution.

Drag on any free area to move the camera. Tap **Sens** during a stream to set left/right and up/down
sensitivity separately, up to 400%. Changes apply immediately and you can swipe to try them while
the sliders are open. The same settings are in the app's Settings screen.

With mouse and keyboard allowed, a **Pad** button switches the free area to a touchpad: drag moves
the mouse, tap clicks, two-finger tap right-clicks. To type, click the field with the touchpad, then
tap **Kbd**: the phone keyboard opens and each key goes to the PC as you type. Nothing typed is shown
or saved on the phone.

A PC key toolbar sits just above the phone keyboard:

- **Ctrl, Alt, Shift, Win** are sticky: tap to use with the next key, tap again to cancel, long-press
  to keep on until tapped. **Fn** swaps the key row for F1 to F12.
- The key row has Esc, Tab, Home, End, Ins, Del, PgUp, PgDn, PrtScr, ScrLk, Pause, Menu and Enter.
- **...** shows arrows and shortcuts (Ctrl+C, Ctrl+V, Ctrl+S, Ctrl+Z, Ctrl+A, Alt+Tab, Start).
- The pin keeps the toolbar on screen with the phone keyboard closed; the touch controls move up so
  it never covers them.

The PC presses and releases the modifiers with each key in one go, so a key can never stay held
down on the PC. Settings on the phone can keep modifiers on after a key, or turn off vibration.
Older PC versions get Tab and Enter only, with a note to update the PC app.

## Security

Pairing needs the PIN, one phone can connect at a time, and five wrong PINs lock that address
out for 30 seconds. All traffic after the key exchange, including the PIN, controls, typed text,
video and sound, is encrypted with AES-256-GCM using keys from a fresh P-256 exchange per
connection.

The PC keeps a permanent identity key in `%LOCALAPPDATA%\OmniDeck`, encrypted to your Windows
account. The phone remembers it after the first successful pairing and refuses to connect if it
changes, which blocks anyone impersonating the PC later. Do the first pairing on a network you
trust, because nothing can verify the PC before then. If you reinstall Windows or lose that file,
use Settings > **Forget saved PCs** on the phone. Never forward port 9050 to the internet.

### UAC prompts and the lock screen

Windows shows UAC prompts and the lock screen on a separate secure desktop that normal apps can't
see or type on, so by default the phone's picture pauses until the prompt closes. The optional
**Secure Desktop Helper** (Settings on the PC, or a checkbox in the installer) works the way other
remote desktop tools do:

- A Windows service runs as LocalSystem from `%ProgramFiles%\OmniDeck Secure Desktop Helper` and keeps
  one helper process running as SYSTEM in your Windows session.
- Only while a secure desktop is showing, that process captures it (the same FFmpeg capture, sent to
  OmniDeck on 127.0.0.1) and types the phone's mouse and keyboard input on it. The normal desktop is
  always handled by OmniDeck itself.
- It talks only to the OmniDeck copy an administrator approved: the program file and `OmniDeck.dll`
  must match SHA-256 hashes stored in `HKLM\SOFTWARE\OmniDeck\SecureDesktopHelper`. After an update,
  Settings asks you to approve the new version once. OmniDeck checks it is talking to the real helper
  too.
- Installing, approving and removing go through Windows' normal UAC prompt. Windows' UAC settings,
  including "switch to the secure desktop when prompting", are never changed.
- Its log is `%ProgramData%\OmniDeck\secure-desktop-helper.log`, and it's included in exported
  diagnostics.

Limits: a program already running as you could tamper with the running OmniDeck and use the helper
through it, and anything running as administrator can do far more anyway. Other remote desktop tools
with a secure desktop service share this. Remove the helper in Settings if you don't need it.

## Updates

Both apps check GitHub Releases when they open. The PC app shows an **Update to x.y.z** button
beside the window controls, and the phone app offers the update in a dialog. Both also have a
manual **Check for updates** button. Update both together, because their versions need to match.

The PC app only installs a download signed with the release key. Android only installs an APK
signed with the same key as the installed app.

## Publishing a release

The release workflow needs three repository secrets, under Settings > Secrets and variables >
Actions: `ANDROID_KEYSTORE_BASE64`, `ANDROID_KEYSTORE_PASSWORD` and `UPDATE_SIGNING_KEY`.

To publish, push a version tag. The workflow tests both apps, builds them and creates the release:

```powershell
git tag v1.0.1
git push origin v1.0.1
```

Keep a backup of the signing keys outside this repository. Without the Android key, future APKs
can't update installed apps, and without the update key, the PC app won't accept new versions.

## Development

Toolchains live in `.tools/`, which is not checked in.

```powershell
.tools\dotnet\dotnet test HostServer.Tests -c Release
cd MobileClient; ..\.tools\gradle-8.9\bin\gradle testDebugUnitTest assembleDebug   # needs JAVA_HOME=.tools\jdk
```

Host: `HostServer/` (C#, .NET 8). Client: `MobileClient/` (Kotlin). The wire format is defined in
`HostServer/Network/Protocol.cs` and `MobileClient/.../net/Protocol.kt`, and encryption in
`HostServer/Network/SecureTransport.cs` and `MobileClient/.../net/Crypto.kt`. Both test suites assert
the same golden bytes, so a layout or key-derivation mismatch fails a test.

Capture is FFmpeg's `ddagrab` (DXGI Desktop Duplication) feeding NVENC or AMF, with RTP over
loopback so each frame's end is known immediately.
