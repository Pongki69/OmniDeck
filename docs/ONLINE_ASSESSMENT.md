# OmniDeck online: repository assessment and implementation plan

Status: **proposal, waiting for approval.** No online code has been written yet. This document answers the brief "OmniDeck: Multi-PC Cloud Synchronization and Remote Desktop Architecture". It builds on [ONLINE_PLAN.md](ONLINE_PLAN.md) and replaces that plan where the two disagree.

---

## 1. What the repository has today

### PC host: `HostServer/` (WPF, .NET 8)

| Area | Files | State | Reused for |
|---|---|---|---|
| Engine | `HostEngine.cs` | Starts the server, negotiates each stream (`NegotiateWithPolicy`), and publishes `HostStatus`, `StreamHealth` and `PhoneConfirmChoice` events. | Connection hooks, health data for automatic quality |
| UDP server | `Network/UdpInputServer.cs`, `SecureTransport.cs`, `SessionManager.cs` | One socket on UDP 9050 for control. Encrypted handshake: ECDH P-256 key exchange, then AES-GCM. Lookups, password sign-in, PIN lockout. | Rendezvous registration and hole punching **from this same socket** |
| Media out | `Network/MediaSender.cs`, `Capture/StreamPipeline.cs` | Video and audio go out on **two extra sockets** with random local ports, `Connect`ed to the phone's video and audio ports. | Must change (section 2) |
| Protocol | `Network/Protocol.cs`, `PcAccess.cs` | `'O' 'D' type version` framing. Golden-bytes tests in `HostServer.Tests/HostTests.cs` and `OverlayAndThemeTests.cs`. | All new messages follow this |
| Identity | `HostIdentity` in `SecureTransport.cs`, `host-identity.bin` | A permanent P-256 key pair per PC. The phone remembers its public key on first connect. | **Proves PC ownership** to the rendezvous server (section 3) |
| PC ID and password | `Settings/HostSettings.cs` (`DeviceId`, `AccessPasswordKey`), `UI/SettingsPage.cs` | Permanent 9-digit ID. The password is stored as its PBKDF2 key, in `settings.json` **in plain text**. | Cloud PC ID. The key must move to DPAPI. |
| Games and playtime | `Library/GameLibrary.cs`, `PlaytimeTracker.cs`, `PlayStats.cs` | Each `GameEntry` has a stable `Id` (GUID), `PlaytimeSeconds`, `LastPlayed` and a `Sessions` list. Each `PlaySession` has `Start`, `End`, `ActiveSeconds`, `RunSeconds` and `Streamed`. `PlayStats` already builds day, week, month and year totals. | Source of cloud stats |
| Telemetry | `Telemetry/TelemetryService.cs`, `HardwareMonitor.cs`, `PowerSensors.cs`, `PresentMonReader.cs` | **Live only.** One snapshot per second (hardware, game FPS, stream health). No history is kept. | Needs a small per-session summary recorder |
| Hardware info | `Platform/Dxgi.cs` (`Adapters()`: GPU name and VRAM), `Diagnostics/DiagnosticsExporter.cs` | GPU info exists. CPU name, RAM and OS can come from the registry, `GlobalMemoryStatusEx` and `RuntimeInformation`. | PC document in the cloud |
| Settings | `Settings/HostSettings.cs`, `SettingsStore` | JSON in `%LOCALAPPDATA%\OmniDeck\settings.json`. Account-level settings (theme, sounds, Confirm with B) and PC-level settings (stream profile, display, sound devices) are mixed in one class. | Split into account and PC sections when syncing |
| Version | `AppUpdater.Current` | The assembly version. | `appVersion` field |

### Phone: `MobileClient/` (Kotlin, Compose)

| Area | Files | State |
|---|---|---|
| Connect | `MainActivity.kt`, `ConnectScreen.kt`, `SavedPc.kt`, `net/PcFinder.kt`, `net/AccessKey.kt` | Cards for saved PCs, PCs found on the LAN, PIN or password sign-in, favourites. |
| Session | `net/SessionClient.kt` | **Three sockets:** control, video and audio. Host keys are remembered under `id:<pcId>`. |
| Stream | `StreamActivity.kt` (`receiveVideo` reads `client.video`), `audio/AudioPlayer.kt` (reads `client.audio`), `input/UdpInputSender.kt`, `KeyboardSender.kt` | One reader thread per socket. |
| Storage | `AppSettings.kt` | SharedPreferences. Saved PC password keys are stored **in plain text**. |
| Tests | `app/src/test/...` (`ProtocolTest.kt`, `AccessKeyTest.kt`, ...) | Golden bytes that match the PC tests. |

---

## 2. What blocks internet connections today

These problems come from the code, not from the brief. Fixing them comes first.

1. **Media uses separate sockets on both sides.**
   - The PC sends video and audio from new sockets (`MediaSender._video` and `_audio`), so they leave the PC's router from different public ports than the one the phone talked to.
   - The phone receives on separate sockets whose ports its router translates.
   - Routers that only accept replies from the exact address and port the device contacted ("port-restricted NAT"), which covers most home routers, will drop the video.
   - **Fix:** a "single socket" mode, negotiated by a Hello feature bit:
     - **PC:** sends video and audio **through the 9050 socket**, to the endpoint the hello came from.
     - **Phone:** reads only its control socket and routes each datagram to video, audio or control by its type byte.
   - Old phones keep the three-socket path.
2. **The same-network shortcut.** When the phone and PC share a network but the phone uses the PC's public address, many routers can't loop traffic back into the network. So the registration must also list the PC's **local** and **Tailscale** addresses, and the phone tries those first. This is the "host candidate" step in ICE-style connectivity checks.
3. **Secrets stored in plain text.**
   - **PC:** `AccessPasswordKey` → protect it with DPAPI.
   - **Phone:** `SavedPc.passwordKey` → encrypt it with an Android Keystore AES-GCM key.
   - The brief requires this, and it should happen before accounts arrive.

---

## 3. Design decisions that differ from the brief, and why

1. **Statistics are per PC and written as totals, not incremented.**
   - The brief's account-level `games/` and `statistics/{date}` with counters would double-count when the offline queue retries, and two PCs would overwrite each other's values.
   - Instead, each PC writes **whole values** under its own branch, using a full replace rather than "add this much":
     - `pcs/{pcId}/days/{date}`: that day's totals, computed locally from `PlaySession`s.
     - `pcs/{pcId}/games/{gameId}`: absolute totals from `GameEntry`.
   - Writing the same document twice gives the same result, so **retries are safe by construction**.
   - Account-level views (all PCs combined) are added up on the phone when it reads them.
   - Cost: N PCs × 30 days = a few dozen reads per stats screen. Well within the free plan.
2. **Online status comes from the rendezvous server, not Firestore.**
   - Writing `online` to Firestore on every heartbeat would use up the daily write quota.
   - The phone asks the server "which of my PCs are online?" with a single `Status` message.
   - Firestore keeps only `lastSeen`, written when the app starts, when it closes cleanly, and at most once an hour.
3. **PC ownership is proven by the PC's own key, not by Firestore.**
   - Firestore rules can't tell that PC 482913075 at `users/A/pcs/` isn't also claimed at `users/B/pcs/`.
   - So the rendezvous server is the authority. When a PC first registers, the server records "PC ID → the PC's public key and the owner's uid". Every later registration must be **signed with that PC's private key** (`host-identity.bin`).
   - Nobody else can register, move or hijack that ID.
   - Ownership moves only when the PC itself, signed in to a new account, registers again.
   - **Bonus:** the PC document in Firestore carries the host key fingerprint. A new phone can check the PC's key on its very first connection, closing the "trust on first use" gap.
4. **Connecting over the internet requires sign-in.**
   - A phone that isn't signed in keeps the LAN and Tailscale paths (ID lookup on the LAN, PIN or password).
   - The rendezvous server answers only the owner's lookups, so a PC's existence and address never leak to strangers.
   - The "Allow connections from the internet" setting on the PC is off by default.
5. **Relay: standard TURN (coturn) from the start** (brief section 11 asks for TURN-compatible).
   - Run **coturn** (free, open source, widely used) on the Oracle server, with `use-auth-secret`.
   - The rendezvous server hands out **time-limited TURN credentials** (TURN REST style: username = `expiry:uid`, password = HMAC of it) only to signed-in owners.
   - Both apps get a **minimal TURN client** (RFC 8656 over UDP), about 400 lines each with golden-bytes tests:
     - Allocate, with the 401 nonce challenge and MESSAGE-INTEGRITY (HMAC-SHA1).
     - Refresh, CreatePermission and ChannelBind.
     - ChannelData framing for the stream itself.
   - coturn has its own bandwidth limits (`max-bps`, `user-quota`, `total-quota`) to protect the free monthly traffic.
   - **More relays later = configuration only:** the server returns a list of TURN URLs. That can be a second Oracle server, another region, or a hosted TURN service such as Cloudflare's, with no change to the apps' streaming code.
   - The relay only ever sees encrypted data. The end-to-end ECDH and AES-GCM session runs inside the TURN channel, unchanged.
6. **Settings sync is split in two:**
   - **Account-level:** theme colour, navigation sounds, Confirm with B, intro animation.
   - **PC-level:** stream profile, automation, display, audio devices.
   - Conflicts are settled section by section: the newest `updatedAt` wins.

---

## 4. Connecting across different networks (brief section 11)

Target: the PC on home Wi-Fi behind a typical router, and the phone on mobile data, connect by PC ID with **no port forwarding and no Tailscale**.

### 4.1 Candidates (ICE-style)

Each side collects every address it might be reachable at:

| Kind | Where it comes from | Priority |
|---|---|---|
| **Host** | Local LAN addresses, and the Tailscale address if installed | 1 (same network: fastest, avoids the router looping traffic back) |
| **Server-reflexive** | The public address and port the rendezvous server saw, cross-checked against Google STUN (`stun.l.google.com:19302`) | 2 (direct over the internet) |
| **Relay** | A TURN allocation on coturn | 3 (fallback) |

- The PC sends its host and server-reflexive candidates with every heartbeat.
- The phone collects its own when the user taps Connect.
- The server's `Meet` message gives each side the other's full list.

### 4.2 Connectivity checks: a working connection is proven, never assumed

**A successful STUN answer does not mean a direct connection will work.** So nothing counts as a path until real traffic has gone both ways.

1. **Both sides send `Punch` checks** (40 bytes, carrying the meeting token and an HMAC with the session secret from `Meet`) to every remote candidate, starting at the same time.
2. **A path is proven** only when a check gets a matching reply.
3. **The phone then runs the normal `KeyRequest` and `SecureHello` exchange on the best proven path** (lowest priority number wins):
   - **The handshake must finish.** Getting checks through is not enough, because some firewalls let small packets through but drop large ones.
   - **A short video burst must arrive.**
   - Only then is the path chosen.
4. **Relay in parallel.** After 1.5 s without a proven direct path, the phone also allocates TURN and tries the relayed path. Whichever finishes the handshake first wins, so a failed direct attempt costs at most a few seconds.
5. **Symmetric router detection.** If the phone's public port differs between the rendezvous server and Google STUN, its router is "symmetric" (a new public port for every destination) and direct checks will almost certainly fail. The phone goes straight to the relay.
6. **Switching back.** If a session started on the relay, direct checks keep trying for 30 s. If one succeeds, the stream moves over and the relay is released, to save bandwidth.

### 4.3 What the user sees

- **Status chip:** **Connecting…** (with the current step: "Finding PC", "Trying direct", "Trying relay") → **Direct**, **Relayed** or **Local** → **Failed**.
- Shown on the connect card while connecting, and as a small badge on the stream's performance overlay.

### 4.4 Retries and diagnostics

**Automatic retry:**
- **Lost path:** no packets for 3 s mid-stream → re-run the checks from 4.2 on the **same** encryption keys, so there is no new PIN or password prompt.
- **Back-off:** 3 tries, then show **Failed** with the reason.

**"Connection details" sheet:**
- The chosen path and both ends' router type: open, cone or symmetric.
- Which candidates worked.
- Round-trip time, packet loss and relay bytes used.
- A plain-language reason, for example:
  - "Your mobile network blocks direct connections, so the relay is used"
  - "The PC hasn't checked in for 3 min: is it on?"
  - "UDP is blocked on this Wi-Fi"
- A **"Copy diagnostics"** button. No tokens or keys are ever included.

### 4.5 Test matrix

| Scenario | Expected path |
|---|---|
| Same Wi-Fi | Local |
| Phone on mobile data, PC on home Wi-Fi (big carriers, carrier NAT) | Direct, or relay when the carrier's NAT is symmetric |
| Two different home ISPs | Direct |
| Phone on public, hotel or office Wi-Fi with UDP blocked or limited | Relay. If all UDP is blocked: a clear "UDP blocked" failure (TURN over TCP or TLS is a later option) |
| PC behind double NAT, or ISP carrier NAT at home | Direct or relay |
| Tailscale installed on both | Local (Tailscale address) |
| Router loses the connection mid-stream (router reboot, Wi-Fi ↔ mobile switch) | Automatic retry without a new PIN |

**How to test:**
- Unit tests simulate routers in code (cone, restricted and symmetric types) so the check logic is tested without real networks.
- Real-world runs: a phone hotspot, a second ISP or a friend's home, and a restrictive Wi-Fi.

## 5. Firestore layout

```text
users/{uid}
  profile/main          { displayName, email, photoUrl, createdAt }
  settings/account      { themeColor, navSounds, confirmWithB, introAnimation, updatedAt }
  pcs/{pcId}            { name, hostKeyFingerprint, os, cpu, gpu[], ramGb, appVersion, lastSeen, createdAt }
    settings/pc         { defaultProfile, automation, updatedAt }
    games/{gameId}      { name, totalSeconds, lastPlayed, sessionCount, source }
    days/{yyyy-mm-dd}   { seconds, byGame: { gameId: seconds }, sessions, avgFps, avgCpu, avgGpu,
                          peakGpuTemp, avgPowerW, energyWh, streamedSeconds, updatedAt }
```

### Rules

- Only the signed-in owner can read or write anything under `users/{uid}`.
- Field types and sizes are validated, for example `name` is a string of at most 64 characters, and `days` IDs must match the `yyyy-mm-dd` pattern.
- Deletion follows the brief's "safe deletion" requirement:
  - "Delete cloud data" deletes per PC first, then the account.
  - "Remove this PC" deletes `pcs/{pcId}` **and** asks the rendezvous server to release the ID binding.

### Telemetry history

- A new `SessionTelemetry` recorder on the PC adds up the existing once-a-second snapshots while a game runs: sums and peaks, no stored time series.
- At the end of a session it writes the session's averages and peaks into the day document.
- Nothing is sent per second or per frame.

---

## 6. Files to change or add

### PC: `HostServer/`

| File | Change |
|---|---|
| `Network/Protocol.cs` | `FeatureSingleSocket`. Rendezvous message types (`Register`, `RegisterAck`, `Status`, `Where`, `Meet`, `Punch`, `RelayOffer`, `RelayBind`). |
| `Network/MediaSender.cs` | Send through a shared send delegate (the 9050 socket) in single-socket mode. |
| `Network/UdpInputServer.cs` | Expose a thread-safe `SendTo` and route rendezvous and punch datagrams to a new client. |
| `Network/SessionManager.cs` | Single-socket session endpoints. Keep the old path. |
| `Network/RendezvousClient.cs` (new) | Register with a signed heartbeat every 25 s and send its candidates. Handle `Meet`, connectivity checks, path choice and retries. |
| `Network/Turn/TurnClient.cs`, `StunMessage.cs` (new) | Minimal STUN and TURN client: binding requests, Allocate, Refresh, CreatePermission, ChannelBind, ChannelData. |
| `Network/SecureTransport.cs` | `HostIdentity.Sign(...)` for registrations. |
| `Cloud/GoogleSignIn.cs` (new) | Loopback OAuth with PKCE, then exchange for Firebase tokens and refresh them. Store the refresh token with DPAPI. |
| `Cloud/FirestoreClient.cs` (new) | Minimal REST client: get, set and delete documents in Firestore's typed JSON. |
| `Cloud/CloudSync.cs` (new) | Upload the PC document, settings sections, games and day totals. Offline queue in `cloud-queue.json`; retries are safe because writes are whole values. |
| `Telemetry/SessionTelemetry.cs` (new) | Per-session averages and peaks from `TelemetryService.Updated`. |
| `Platform/SystemInfo.cs` (new) | CPU name, RAM, OS and GPUs (through `Dxgi.Adapters`). |
| `Settings/HostSettings.cs` | `AllowInternet`, settings section timestamps, DPAPI-protected `AccessPasswordKey` (migrated from the old field). |
| `UI/SettingsPage.cs` | Account card (sign in and out, email), "Allow connections from the internet", cloud sync status, "Delete cloud data". |
| `UI/AppServices.cs`, `MainWindow.xaml.cs` | Wire up cloud sync and the rendezvous client. |
| `HostServer.Tests/*` | Golden bytes for every new message. Tests for single-socket mode, day totals from sessions, safe retries, and signature checks. |

### Phone: `MobileClient/app/`

| File | Change |
|---|---|
| `build.gradle.kts`, project `build.gradle.kts` | Google services plugin, Firebase BoM, `firebase-auth`, `firebase-firestore`, Credential Manager and `googleid`. |
| `net/Protocol.kt` | `FEATURE_SINGLE_SOCKET` and the rendezvous messages, mirroring the PC. |
| `net/SessionClient.kt` | Single control socket. A receive thread routes video, audio and control datagrams. |
| `StreamActivity.kt`, `audio/AudioPlayer.kt` | Read from the router's queues instead of their own sockets. |
| `net/RendezvousClient.kt` (new) | `Status`, `Where`, `Meet`, connectivity checks, relay in parallel, retries, connection-path state. |
| `net/turn/TurnClient.kt`, `StunMessage.kt` (new) | The same minimal STUN and TURN client as the PC, with matching golden bytes. |
| `ConnectionDetailsSheet.kt` (new) | The Connecting / Direct / Relayed / Failed status chip and "Connection details" (section 4.4). |
| `net/SecretStore.kt` (new) | Android Keystore AES-GCM wrapper. Migrate `SavedPc.passwordKey` into it. |
| `cloud/Account.kt` (new) | Google sign-in with Credential Manager, then Firebase Auth. |
| `cloud/CloudRepository.kt` (new) | Listen to `pcs`, read `games` and `days`, combine totals across PCs. |
| `ConnectScreen.kt`, `SavedPc.kt`, `MainActivity.kt` | Merge cloud PCs with local cards. Online, last seen and hardware info. Connect through LAN, Tailscale or the internet. |
| `StatsScreen.kt` (new) | Account totals, per-PC breakdown, top games, FPS and temperatures by day. |
| `SettingsScreen.kt` | Account section, account settings sync, "Delete cloud data", mobile data mode. |
| tests | Golden bytes, router dispatch, combining totals across PCs. |

### New: `RendezvousServer/` (.NET 8 console app that runs on Linux ARM64)

- `Program.cs`: the UDP loop on 9060.
- `Registry.cs`: PC ID → (public key, uid, public endpoint, local candidates, last heartbeat), saved to a small JSON or SQLite file.
- `TokenVerifier.cs`: verifies Firebase ID tokens using Google's public signing keys.
- `TurnCredentials.cs`: time-limited coturn credentials for signed-in owners, and the list of TURN servers.
- coturn itself: installed from the Ubuntu package, with `use-auth-secret`, the bandwidth limits and the firewall ports (3478 UDP, plus the relay port range).
- `RendezvousServer.Tests/`.
- Deployment notes for Oracle Always Free: a systemd unit and the firewall ports.
- Shared message code lives in a small `OmniDeck.Rendezvous.Protocol` library referenced by HostServer, the server and the tests. The phone mirrors it in Kotlin with matching golden bytes.

---

## 7. Order of work

Each step can be tested on its own and ships separately. LAN and Tailscale keep working after every step.

1. **Single socket (both apps).** Test on the LAN and over Tailscale.
2. **Secrets hardening.** DPAPI for the PC's password key, Keystore for the phone's saved keys. Migrate existing values.
3. **Phone Google sign-in.** Needs the Firebase project.
4. **PC Google sign-in.**
5. **Firestore: PC document and settings sections.** Multi-PC cards on the phone, scenarios A and B.
6. **Stats:** `SessionTelemetry`, day and game uploads, offline queue, phone stats screen (scenario D).
7. **Rendezvous server:**
   - Signed registration, `Status` for the online dots (scenario C), `Where` and `Meet`.
   - Deploy to Oracle.
8. **Internet connections:**
   - Candidates and connectivity checks (section 4).
   - The Connecting / Direct / Relayed / Failed status.
   - Retries.
9. **TURN relay fallback:**
   - coturn with time-limited credentials and bandwidth limits.
   - Minimal TURN clients on both apps.
   - Relay in parallel; switch back to direct when possible.
10. **Diagnostics and automatic quality:**
    - Connection path badge: LAN, VPN, direct or relay.
    - Mobile data mode: 720p at about 8 Mbps.
    - Lower bitrate when relayed or when frames are lost (using `StreamHealth`).
11. **Security, reliability and load tests:**
    - The test matrix (section 4.5).
    - Many fake PCs registering.
    - Relay budget limits and token expiry.

---

## 8. What's needed from the owner before step 3

1. **A Firebase project** (Spark plan) with Google sign-in turned on. Provide:
   - `google-services.json` (Android app `com.remotegamestreamer.client`, with the debug and release SHA-1 and SHA-256 fingerprints).
   - The project ID and the Web API key.
   - A **Desktop OAuth client** ID and secret, from Google Cloud Console in the same project.
2. **An Oracle Cloud Always Free account** (needed by step 7). It runs both the rendezvous server and coturn. Sign-up asks for a card to verify you; the Always Free tier isn't charged.
3. **A hostname for the server.**
   - A free one from DuckDNS, or a subdomain of a domain you own.
   - The apps use the hostname so the server can move later.
4. **Decisions to confirm:**
   - Internet connections require sign-in (recommended above).
   - The account-level versus PC-level settings split in section 3, item 6.
