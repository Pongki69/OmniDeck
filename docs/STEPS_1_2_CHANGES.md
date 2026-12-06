# Steps 1 and 2: single connection and protected passwords

This covers what changed, which old and new versions work together, how to test the two apps together, and how to undo it. It belongs to the plan in [ONLINE_ASSESSMENT.md](ONLINE_ASSESSMENT.md), steps 1 and 2.

## Step 1: video and audio on one connection

### What changed

1. **The phone asks for single-socket mode.** Its hello sets the new features bit `FeatureSingleSocket` (0x10).
2. **A new PC accepts it.** The PC then:
   - sends video and audio **from its port 9050 socket** to the address and port the phone's hello came from;
   - marks video as `TypeSealedVideo` (0x21) and audio as `TypeSealedAudio` (0x22) instead of 0x20;
   - sets `WelcomeSingleSocket` (0x40) in its welcome to confirm.
3. **The phone reads everything from its control socket.** The video thread reads that socket and passes audio and control replies (keyboard acks, pongs) to their readers.
4. **The new type bytes are authenticated.** Each type byte is part of the encrypted packet's authenticated header, so relabelling a packet makes it fail to decrypt. A test checks this.
5. **Video still works through routers.** Video now leaves from the same socket the phone talks to, so a router that only accepts replies from the address and port the phone contacted still lets it in. This is what internet connections will need.

### Files

| App | Files |
|---|---|
| PC | `Network/Protocol.cs`, `Network/SessionManager.cs`, `Network/MediaSender.cs`, `Network/SecureTransport.cs` (`StreamCipher.Seal` type), `Network/UdpInputServer.cs` (4 MB send buffer, `Socket`), `Capture/StreamPipeline.cs`, `HostEngine.cs` |
| Phone | `net/Protocol.kt`, `net/Crypto.kt` (lane types), `net/PacketChannel.kt` (new), `net/SessionClient.kt`, `StreamActivity.kt`, `audio/AudioPlayer.kt`, `input/KeyboardSender.kt`, `AppSettings.kt`, `SettingsScreen.kt` |

### Old and new versions together

| | Old PC | New PC |
|---|---|---|
| **Old phone** | As before | The phone doesn't ask, so the PC uses separate sockets (as before) |
| **New phone** | The PC doesn't confirm, so the phone reads its separate sockets (as before) | Single socket |

No message changed size. Old apps ignore the new bits.

### New setting

- **Phone:** Settings → App & connection → **"One connection for video and sound"**. On by default.

## Step 2: protected passwords

### What changed

| | Before | Now |
|---|---|---|
| **PC** `settings.json` → `AccessPasswordKey` | Plain Base64 of the password key | `dpapi1:` + DPAPI blob, encrypted for the signed-in Windows user (`Settings/SecretVault.cs`) |
| **Phone** saved PCs → `passwordKey` | Plain Base64 | `ks1:` + AES-GCM ciphertext, using a key that never leaves the Android Keystore (`net/SecretBox.kt`) |

### Migration

Migration happens on its own and never loses anything:

- **PC:** at start-up, a plain value is encrypted and saved **only if it reads back identically**. Otherwise it is left as it was and a warning is written to the log.
- **Phone:** saved PCs are upgraded the same way when the list is read. A key that can't be protected stays usable as it was.
- **New passwords** are saved only in protected form. If the Keystore can't be used, the phone doesn't save the password at all and asks for it next time, rather than storing it unprotected.
- **A protected value that can no longer be opened** (another Windows user, or a reset Keystore) reads as "no saved password". The PIN still works, and the password can be entered again.

### Already the case

The phone has `android:allowBackup="false"`, so saved keys were never copied into Android backups.

## Follow-ups: theme sync, PC settings and the connect prompt

### Theme colour syncs both ways

- After connecting, the phone sends a sealed **Prefs** message (type `0x0E`, 10 bytes: header, token u32, theme u8, flags u8). Flag `0x01` means the colour was changed on the phone.
- The PC answers with **PrefsReply** (`0x0F`, 6 bytes: header, theme u8, reserved u8): the colour both should use.
- The rule is "last changed wins", the same as Confirm with B. A colour picked on the phone since the last connect is adopted by the PC; otherwise the phone takes the PC's colour.
- Theme numbers are indexes into Mint, Sky, Violet, Rose, Coral, Gold, Lime, the same order in both apps.
- The PC applies colours when it starts, so a colour that came from the phone shows on the PC's next start. A toast says so. Restarting at once would end the stream.
- Prefs are answered only for the connected phone's address and token, inside the encrypted session. Older PCs ignore the message, and the phone gives up after 5 tries without effect.
- Files: PC `Network/Protocol.cs`, `Network/SessionManager.cs` (`PrefsHandler`), `HostEngine.cs` (`PhoneTheme`, `PcTheme`) and `MainWindow.xaml.cs` (`OnPhoneTheme`). Phone `net/Protocol.kt`, `input/KeyboardSender.kt` (`syncPrefs`), `AppSettings.kt` (`themeColorPending`, `syncThemeColor`) and `StreamActivity.kt`.

### PC settings show what the phone asked for

- When a session starts, the PC saves what the phone's own settings asked for (`LastPhoneRequest` in `settings.json`: resolution, FPS, bitrate, codec).
- In Settings → Streaming, each "Phone decides" choice now reads, for example, **"Phone decides · 60 FPS"**.
- Confirm with B and this record are now applied only once the session has started. Before, a hello with a wrong PIN could still change the PC's Confirm with B setting.

### The phone always wins for stream settings

- The PC's global Stream profile no longer overrides the phone. Resolution, frame rate, bitrate, codec, streaming mode and playback come from the phone app. A game's own profile in the Library still applies to that game.
- Settings › Streaming shows the phone's values (read-only), and refreshes while it's open when a phone connects.
- Prefs flags `0x02` (overlay on), `0x04` (these options are present) and `0x08` (smooth playback) carry the phone's performance overlay and playback. The PC switches its overlay to match.
- The pages were reorganised: Settings › Streaming holds the stream, display and sound options; "Display & sound" became **Appearance** (theme, intro and overlay).
- Rollback: the old `DefaultProfile` values are still in `settings.json`, untouched; a previous build uses them again.

### Connect prompt (RustDesk style)

- The connect card holds one field, "PC ID or address", and a Connect button.
- Connect, or tapping a PC card, opens a prompt with one box, **"PIN or password"**, and a **"Remember password"** tick box.
- PCs with a remembered password still connect with one tap.
- Six digits may be the PIN or the password, so the phone tries both: the password first when "Remember" is ticked, otherwise the PIN first. A wrong entry tried both ways counts as two of the PC's five tries before its 30-second lockout.
- PINs change every time OmniDeck starts, so "Remember" only keeps a password. A phone that connected with the PIN says how to set a password.

## Google account, cloud stats and stats files

Set-up, data model and full rollback: [CLOUD_SETUP.md](CLOUD_SETUP.md).

- **Stats file:** both apps export and import the same JSON ("omnideck-stats", version 1).
  - PC: the Stats page header, and Settings › System › Google account.
  - Phone: Settings › Account & stats.
  - Imports only add. A session already present is skipped, so importing twice changes nothing. Games are matched by id, then by name; a rescan later fills in a restored game's program.
- **PC sign-in:** Google in the browser (PKCE), then Firebase. Refresh tokens are kept in `account.bin`, encrypted with DPAPI.
  - Firestore gets per-game totals with a small icon, day-by-day play for the last 13 months (one document per month), and the PC.
  - Drive's hidden app folder gets the full file. Restore merges it back.
- **Phone sign-in:** Credential Manager, then Firebase over REST. The refresh token is sealed with the Keystore. The phone reads the account's totals and daily play.
- **Phone stats:** Today / This week / This month / This year / All time tabs, with total, daily average, change on the previous period, a bar chart split by game (each game keeps one colour on every tab, the most-played four in colour and the rest grey; each bar shows its time, and tapping a bar lists that day's games) and the games ranked with their icons and colour keys (initials on a colour tile when a game has none). Days come from the account and from imported files' sessions; the same day and game from both counts once.
- **New configuration files, both git-ignored:**
  - `cloud-config.json` (PC: `%LOCALAPPDATA%\OmniDeck` or next to the exe).
  - `MobileClient/cloud.properties` (phone, read at build time).
  - Without them, sign-in shows as "not set up" and nothing else changes.
- **Not touched:** LAN, Tailscale, PIN and password connections, and the stream itself. Sync runs on a background timer, never on the stream's threads.

## Settings over the stream

- **The HUD's pencil button** opens Settings over the running stream. It used to open the layout editor directly; Controller layout is now a row inside Settings.
- **When you go back:**
  - Layout, display, camera, touch mouse style, volume, smooth playback, overlay and theme apply at once.
  - Resolution, FPS, bitrate, codec, mode, sound and recording mode offer **Reconnect now**. It reconnects with the same PIN or saved password. While the PC is still closing the old stream, the phone retries for a few seconds.
- **Rollback:** none needed. "Next time" keeps the current stream; the new settings apply at the next connection.

## Testing the two apps together

Do this checklist before relying on the changes.

1. Close OmniDeck from the tray. Build and start the new version: `dotnet run --project HostServer -c Debug`.
2. Install `MobileClient/app/build/outputs/apk/debug/app-debug.apk` on the phone (uninstall the GitHub version first).
3. **Same Wi-Fi, single socket:**
   - Connect with the PIN.
   - The video plays with sound, the touch controls work, and the keyboard types. The keyboard reply now travels on the shared socket.
   - Turn on the performance overlay; the ping number should show.
4. **Rollback switch:** turn off "One connection for video and sound" and connect again. Everything should still work, now using separate sockets.
5. **Tailscale:** connect using the PC's Tailscale address. Everything should still work.
6. **Password migration:**
   - If a password was set before this update: after starting the new PC app, `settings.json` shows `"AccessPasswordKey": "dpapi1:..."`, and the phone's one-tap card still connects.
   - Setting a new password on the PC and connecting with "Remember on this phone" ticked also works.
7. **Theme sync:**
   - Pick a colour on the phone, then connect. The PC shows "Matched your phone"; after a PC restart, both colours match.
   - Change the colour on the PC, restart the PC app, then connect. The phone takes the PC's colour.
8. **Connect prompt:**
   - Type the PC ID and tap Connect. Entering the PIN works.
   - Entering the password with "Remember" ticked works, and the card then connects with one tap.
   - A wrong entry shows "Wrong PIN or password".
9. **Old app mix (optional):** the GitHub release phone app with the new PC, and the new phone with the old PC. Both should stream as before.

## Rollback

| Problem | What to do |
|---|---|
| Streaming breaks on the new phone | Phone: Settings → turn off **"One connection for video and sound"**. Uses separate sockets exactly as before, with no PC change needed. |
| Need the old PC behaviour entirely | Run the previous build or installer. Phones fall back to separate sockets on their own. |
| PC password unreadable after moving `settings.json` to another PC or Windows user | Expected: DPAPI is tied to the Windows user. Set the password again in Settings → Network → Instant connect. |
| Running an **older** PC build after migration | It can't read `dpapi1:` values, so it behaves as if no password were set. The PIN still works. Set the password again in the old build if needed; the new build re-protects it on its next start. |
| Theme sync misbehaves | Nothing to switch off: pick the colour on each side by hand. Older builds on either side simply don't sync. |
| Phone one-tap stops working (Keystore reset) | Tap the card, enter the password with "Remember" ticked. |

Source control: these changes are not committed. Review them with `git diff`.
