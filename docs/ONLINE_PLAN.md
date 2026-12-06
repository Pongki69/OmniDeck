# OmniDeck online: implementation plan

This plan takes OmniDeck from "works on the same Wi-Fi or over Tailscale" to "sign in with Google, stats saved online, connect to your PC from anywhere by its ID". It is written so an engineer or an AI coding assistant can implement it one part at a time. Do the parts in order: each one works and ships on its own.

---

## 0. What exists today

You need this context before changing anything.

### Two apps

| App | Location | Stack |
|---|---|---|
| PC host | `HostServer/` | WPF, .NET 8, C#. The exe is `OmniDeck.exe`. Tests are in `HostServer.Tests/` (xUnit). |
| Phone client | `MobileClient/` | Android, Kotlin, Jetpack Compose. Tests are in `app/src/test` (JUnit). |

### Network protocol

The protocol runs over UDP on port 9050 of the PC. The PC side is in `HostServer/Network/`; the phone side mirrors it in `MobileClient/app/src/main/java/com/remotegamestreamer/client/net/`.

- **Framing.** Every datagram starts with `'O' 'D' type version(1)`. All integers are little-endian.
- **Golden-bytes tests.** Both sides have tests that pin exact bytes, so the two implementations can't drift apart. Keep doing this for every new message.
- **Handshake.**
  1. The phone sends `KeyRequest` (0x07) and the PC answers with `KeyReply` (0x08), which carries the PC's P-256 public key. The phone remembers that key ("trust on first use") under the PC's ID, or under its address if it has no ID.
  2. The phone sends `SecureHello` (0x09) = header + phone public key + AES-GCM(`Hello`) + tag. ECDH gives the shared secret, and session keys are derived from it.
  3. The `Hello` carries the 6-digit PIN, the phone's video and audio UDP ports, the requested resolution, fps, bitrate and codec, and a features byte.
  4. When the phone has the PC's **access password**, it sends `SecureHello` with an extra 32 bytes inside the encryption: `PBKDF2-SHA256(password, "OmniDeck access " + 9-digit ID, 120000 iterations, 32 bytes)`. The PIN field is then `0xFFFFFFFF`. See `PcAccess.cs` and `AccessKey.kt`.
  5. The PC answers with a sealed `Welcome` (0x02): status, codec, fps, flags, session token, width, height and audio sample rate.
- **After the handshake.**
  - The PC sends video (0x10) and audio (0x11) datagrams.
  - The phone sends input sealed in `Sealed` (0x20) wrappers, plus pings.
- **PC ID.** Each PC has a permanent random 9-digit ID (`HostSettings.DeviceId`). The access password is stored only as its derived key (`HostSettings.AccessPasswordKey`).
- **LAN lookup.** `Lookup` (0x0A, 40 bytes: header + ID u32, where 0 means "any PC") is answered with `LookupReply` (0x0B, 40 bytes: ID, flags, name). The PC answers only from private or Tailscale addresses (`PcAccess.IsLocal`). The phone broadcasts it (`PcFinder.kt`) to find a PC by ID on the same Wi-Fi.

### Known problem for internet connections

> `SessionManager.HandleHello` sends video to `new IPEndPoint(from.Address, hello.VideoPort)`, and audio the same way. It combines the phone's **public** IP with the phone's **local** port numbers.
>
> - **Same Wi-Fi or Tailscale:** there is no router translating addresses in between, so this works.
> - **Over the internet:** the phone's router gives each socket a different public port, so the video goes nowhere.
>
> Part 3 must fix this (see 3.3).

### Data the PC already tracks (for the cloud sync in part 2)

- `Library/GameLibrary.cs`: `GameEntry` holds the games, playtime and per-game profiles.
- `Library/PlaytimeTracker.cs`: play sessions per game.
- `Telemetry/TelemetryService.cs`: FPS, CPU and GPU usage, temperatures and power.
- `Settings/HostSettings.cs`: settings, saved as JSON in `%LOCALAPPDATA%\OmniDeck\settings.json`.

---

## The five parts

| # | Part | Free service | Who talks to it |
|---|---|---|---|
| 1 | Google sign-in | Firebase Authentication (Spark plan) | Phone and PC |
| 2 | Cloud stats and settings | Firebase Firestore (Spark plan) | Mostly the PC writes; the phone reads |
| 3 | Find a PC by ID from anywhere | Your own small UDP server on an Oracle Cloud "Always Free" virtual server | Phone and PC |
| 4 | Getting through home routers | Google's public STUN server, and part 3's server | Phone and PC |
| 5 | Relay when a direct connection is impossible | The same Oracle server, with Tailscale as a backup | Phone and PC, rarely |

Free-tier limits change. Check the current Firebase and Oracle pricing pages before relying on any number in this document.

---

## Part 1: Google sign-in (Firebase Authentication)

### Purpose

One account ties together the user's phones, PCs and cloud data. "Sign in with Google" means no passwords to manage.

### How it works

1. The app gets a **Google ID token**, a signed JWT that says "this is user X".
2. It exchanges that token with Firebase for a **Firebase ID token** (valid 1 hour) and a **refresh token** (long-lived).
3. Every call to Firestore (part 2) or to the OmniDeck server (part 3) sends the Firebase ID token. The receiver verifies the signature and gets the user's stable `uid`.

### Setup, done once by the developer

1. Create a Firebase project at console.firebase.google.com and enable **Authentication → Sign-in method → Google**.
2. Add an **Android app**:
   - Package name: `com.remotegamestreamer.client`.
   - Add the SHA-1 and SHA-256 fingerprints of the debug keystore and the release keystore. Get them with `gradlew signingReport`.
   - Download `google-services.json` into `MobileClient/app/`. It is not secret, but keep it out of public repos if you prefer.
3. In Google Cloud Console, in the same project, create an **OAuth client of type "Desktop app"** for the PC. Note its client ID and secret. Desktop-app secrets are not truly secret; PKCE is what protects the flow.

### Phone (Kotlin)

- **Dependencies:**
  - The Firebase BoM.
  - `firebase-auth`.
  - `androidx.credentials:credentials` and `credentials-play-services-auth`.
  - `com.google.android.libraries.identity.googleid:googleid` (Credential Manager is the current Google sign-in API on Android).
- **Flow:**
  1. Use `GetGoogleIdOption` with the **web client ID** from `google-services.json` and call `CredentialManager.getCredential(...)`.
  2. Read the Google ID token from the result.
  3. Call `FirebaseAuth.getInstance().signInWithCredential(GoogleAuthProvider.getCredential(idToken, null))`.
- `FirebaseAuth` keeps the user signed in and refreshes tokens itself. Call `currentUser?.getIdToken(false)` whenever a token is needed.
- **UI:**
  - An "Account" section in Settings: a "Sign in with Google" button, the user's photo, name and email, and "Sign out".
  - An optional small account chip on the connect screen.
- Signing in must stay **optional**. LAN play with the PIN or password must keep working with no account.

### PC (C#, WPF)

There is no official Firebase SDK for .NET desktop apps. Use the REST APIs.

1. **Google login in the browser** (OAuth 2.0 for installed apps, with PKCE):
   - Start an `HttpListener` on `http://127.0.0.1:<random free port>/`.
   - Open the system browser at `https://accounts.google.com/o/oauth2/v2/auth` with `client_id`, `redirect_uri` = that loopback URL, `response_type=code`, `scope=openid email profile`, `code_challenge` (S256) and `state`.
   - Receive the `code` on the loopback listener and show a "You can close this tab" page.
   - POST to `https://oauth2.googleapis.com/token` (code, verifier, client ID and secret, redirect URI) to get `id_token`.
2. **Exchange it for Firebase tokens:** POST `https://identitytoolkit.googleapis.com/v1/accounts:signInWithIdp?key=<Firebase Web API key>` with `postBody=id_token=<google id_token>&providerId=google.com`, `requestUri=http://localhost` and `returnSecureToken=true`. The response contains `idToken`, `refreshToken`, `localId` (= uid), `email` and `displayName`.
3. **Refresh** when the token is under 5 minutes from expiry: POST `https://securetoken.googleapis.com/v1/token?key=<API key>` with `grant_type=refresh_token&refresh_token=...`.
4. **Store the refresh token encrypted** for the Windows user with `System.Security.Cryptography.ProtectedData.Protect(..., DataProtectionScope.CurrentUser)` in `%LOCALAPPDATA%\OmniDeck\account.bin`. Never put it in `settings.json`.
5. **UI:** an "Account" card in Settings → System with "Sign in with Google" (opens the browser), the signed-in email, and "Sign out". Sign-out deletes `account.bin`.
6. **Optional library:** `FirebaseAuthentication.net` (NuGet) wraps steps 2–3 if you'd rather not write them yourself.

### Done when

- Both apps can sign in and out.
- The uid is the same on both for the same Google account.
- A restart keeps the user signed in.
- Nothing breaks when signed out.

---

## Part 2: Cloud stats and settings (Firestore)

### Purpose

- The PC's play stats are saved to the account, so they survive a reinstall.
- The phone can show them.
- The user's list of PCs syncs to every phone they sign in on: the connect-screen cards appear on a new phone.

### Data model

Everything a user owns sits under their uid. Keep documents small; Firestore bills per document read and written.

```
users/{uid}
  profile: { displayName, email, createdAt }

users/{uid}/pcs/{pcId}                 // pcId = the 9-digit DeviceId as a string
  { name, lastSeen, appVersion, hasPassword, os, gpu }

users/{uid}/games/{gameKey}            // gameKey = a stable hash of the exe path or store ID
  { name, totalMinutes, lastPlayed, sessions, pcId }

users/{uid}/days/{yyyy-mm-dd}          // one summary per day, not per session
  { minutesByGame: { gameKey: minutes }, avgFps, peakGpuTemp }

users/{uid}/settings/host               // optional: settings to carry to a new PC
  { themeColor, confirmWithB, defaultProfile: {...} }
```

### Security rules

Each user can read and write only their own data:

```
rules_version = '2';
service cloud.firestore {
  match /databases/{db}/documents {
    match /users/{uid}/{document=**} {
      allow read, write: if request.auth != null && request.auth.uid == uid;
    }
  }
}
```

### Phone

- Add the `firebase-firestore` dependency.
- After sign-in, listen to `users/{uid}/pcs` and merge it into `AppSettings.savedPcs()`, the connect-screen cards:
  - A PC from the cloud with no local entry becomes a card with an empty address. It is found by ID through part 3.
- **Do not upload password keys.** The access-password key (`SavedPc.passwordKey`) stays on the device, because it is equivalent to the password.
- Add a "Stats" screen that reads `games` and `days`, for example "This week: 12 h 40 m, top game ...".

### PC

Use the Firestore REST API with the user's Firebase ID token as `Authorization: Bearer <idToken>`. Do not use `Google.Cloud.Firestore`: it expects server credentials.

- **Base URL:** `https://firestore.googleapis.com/v1/projects/<projectId>/databases/(default)/documents/users/<uid>/...`
- **Write:** `PATCH` with a body in Firestore's typed JSON format (`{"fields": {"name": {"stringValue": "..."}}}`).
- **Increment counters:** use `:commit` with field transforms (`increment`).
- **What the PC uploads:**
  - **Upsert `pcs/{DeviceId}`** on sign-in and once a day while running (`lastSeen`).
  - **Update `games/{gameKey}` and today's `days/...`** at the end of each play session, using `PlaytimeTracker`'s session-ended event.
- **Batching:** one write per session end and one per day is enough. Never write per frame or per second.
- **Offline queue:** if the network is down, append pending writes to `%LOCALAPPDATA%\OmniDeck\cloud-queue.json` and send them later. Stats must never block or slow the stream.

### Free-tier check

The Spark plan allows roughly 50,000 reads and 20,000 writes per day, and 1 GB of storage. One PC writes a few documents per session, so even hundreds of users fit comfortably.

### Done when

- Playing a game on the PC shows the time in Firestore and on the phone's stats screen.
- A second phone signed in to the same account shows the PC's card.

---

## Part 3: Find a PC by ID from anywhere (rendezvous server)

### Purpose

Today the phone finds a PC by ID only through a LAN broadcast, which can't leave the local network. A server on the internet that every PC checks in with lets the phone ask "where is PC 482 913 075 right now?" from anywhere.

### Why not Firebase

The server has to speak **UDP**. Hole punching (part 4) needs to see each device's public UDP address and port as the router translated them, and Firebase can't do that. So this runs on a small always-on Linux server: Oracle Cloud Always Free (an Ampere A1 or AMD micro instance, about 10 TB of outgoing traffic per month).

### Server setup

1. Create the instance (Ubuntu).
2. Open the UDP port in **both** the cloud firewall (VCN security list) **and** the server's own firewall (`iptables` or `ufw`). Use, for example, UDP 9060 for the server and 9061 for the relay.
3. Run the server as a `systemd` service.
4. Write it in C# (.NET 8 runs on ARM64) to share protocol code with `HostServer/Network`, or in Go. It is a few hundred lines.
5. Give it a DNS name, for example `rv.omnideck.example`. The apps must use the name, not a hard-coded IP.

### Protocol: new message types, same framing

Keep the `'O' 'D' type version` header. All messages are small. Each request must be at least as large as its reply, as `KeyRequest` and `Lookup` already are, so the server can't be used to amplify attacks.

| Type | From → to | Contents | Meaning |
|---|---|---|---|
| `Register` 0x30 | PC → server | id u32, uid hash (32 B), Firebase ID token or a signed registration token, nonce | "PC 482913075, owned by this user, is online." Sent **from the PC's game socket (UDP 9050)**, so the server sees the public address and port that phones must use. |
| `RegisterAck` 0x31 | server → PC | the PC's public IP and port as the server saw them, keep-alive interval | Confirms registration. |
| `Where` 0x32 | phone → server | wanted id u32, the phone's Firebase ID token (or none, for password-only access), nonce | "Where is PC 482913075?" Sent from the phone's control socket. |
| `Meet` 0x33 | server → phone, and server → PC | the other side's public IP and port, a meeting token (16 B random), time-to-live | Introduces the two sides (part 4 uses this). |
| `NotFound` 0x34 | server → phone | reason | The PC is offline, or it isn't yours. |

### Rules

- **Keep-alive.** The PC re-sends `Register` every **25 seconds**. Home routers forget an idle UDP mapping after roughly 30–120 seconds; if the mapping is lost, phones can't reach the PC.
- **Expiry.** The server forgets a PC 90 seconds after its last `Register`.
- **Who may look up a PC:**
  - **Signed in:** the server verifies the phone's Firebase ID token and answers only if the PC is registered under the **same uid**. Verify the JWT signature against Google's public keys at `https://www.googleapis.com/service_accounts/v1/jwk/securetoken@system.gserviceaccount.com`, and check `aud` = project ID and `iss` = `https://securetoken.google.com/<projectId>`. Libraries can do this.
  - **Not signed in (password only):** optionally allow anyone to look up any ID, but rate-limit it (per IP: 10 lookups per minute). The PC's access password still guards the connection, because the handshake is unchanged.
- **The server never sees the video, PINs or passwords.** The existing ECDH and AES-GCM handshake runs end to end between phone and PC. The server only introduces them, and it does not need to be trusted with the stream.
- **Settings:** PCs need an "Allow connections from the internet" toggle, **off by default**. When it's off, the PC never registers.

### 3.3 Required change: put all traffic on one socket

The phone uses three sockets today (control, video and audio). Behind a router, each gets a different public port that the PC can't know. Fix it with a new Hello feature bit:

- **Phone:** sets `FeatureSingleSocket` (a new bit in the Hello features byte, for example 0x10) and receives everything on the control socket. Video (0x10), audio (0x11) and control replies are already distinguished by their type byte.
- **PC:** when the bit is set, sends video and audio to the endpoint the hello came from (`from`) instead of `from.Address` with `hello.VideoPort` or `hello.AudioPort`.
- Keep the old behaviour for phones without the bit.
- Add golden-bytes tests on both sides.

This change is worth making first: it also makes connecting more reliable over Tailscale and on networks with strict firewalls.

### Done when

- A phone on mobile data, signed in to the same account, taps the PC's card.
- The PC is reached through the server, and the stream plays once part 4 is in place.

---

## Part 4: Getting through home routers (STUN and UDP hole punching)

### Purpose

Make the phone and PC talk **directly** across two different networks, so the video never passes through any server. That is free and fastest.

### Background

A home router (NAT) lets a packet *in* only if a device inside first sent one *out* to that same address. If the phone and the PC each send a packet to the other's public address at about the same time, both routers open, and the two talk directly. This is called UDP hole punching.

### Flow

1. The PC is already registered (part 3), so the server knows the PC's public address and port.
2. The phone sends `Where` from its single socket. The server now knows the phone's public address and port too.
3. The server sends `Meet` to **both** sides, each containing the other's public address and a shared meeting token.
4. **Both sides send `Punch` packets** (a new type, 0x35, carrying the meeting token, 40 bytes) to each other's public address every 100 ms for up to 3 seconds.
5. When either side receives a valid `Punch`, it answers with one `Punch` and the path is open.
6. The phone then runs the normal handshake (`KeyRequest`, then `SecureHello`, then `Welcome`) to that public address. Everything after that is unchanged.
7. Keep the mapping alive: the stream itself keeps it open while playing. While idle, send one small packet every 15 seconds.

### Where STUN comes in

The server in part 3 already acts as a STUN server, because it reports the address it saw. Google's public STUN server (`stun.l.google.com:19302`, standard RFC 5389 protocol) is an optional second check. Asking two different servers and comparing answers detects a **symmetric NAT**, a router that uses a new public port for every destination. Hole punching usually fails on those, so the app can go straight to the relay (part 5) instead of waiting 3 seconds.

### When it fails

- **Symmetric NAT** on both sides. Some mobile carriers and some business networks use it.
- **UDP blocked entirely.** Some public and corporate Wi-Fi do this.
- **Mobile carrier NAT.** Carriers share one public address between many phones ("CGNAT"). This often still works, because carriers usually keep the same port per phone, but not always.

In any of these cases, fall back to part 5.

### Done when

- Phone on mobile data and PC at home connect directly.
- The server's network graph shows only a few KB per connection.
- The fallback triggers correctly when punching is impossible.

---

## Part 5: Relay when a direct connection is impossible

### Purpose

Keep a way to connect when hole punching fails. The cost is that the video passes through the server, so this is the **only** part that uses real bandwidth.

### Option A: your own relay on the same Oracle server (recommended)

A tiny UDP forwarder:

1. When punching fails, the phone asks the rendezvous server for a relay (`RelayRequest` 0x36 with the meeting token).
2. The server answers both sides with `RelayOffer` 0x37: the relay address (for example UDP 9061) and a **relay ticket**, an HMAC-signed token (relay ID, expiry, allowed byte budget) made with a key only the server knows.
3. Both sides send `RelayBind` 0x38 (ticket) from their single socket to the relay. The relay records both endpoints and then forwards every datagram from one to the other, untouched.
4. The phone runs the normal encrypted handshake *through* the relay. The relay sees only ciphertext. It cannot read or change the stream, because AES-GCM makes any change fail.

**Protecting the free bandwidth:**
- Tickets expire. A relay with no traffic for 30 seconds is torn down.
- Limit each ticket to, for example, 8 Mbps and 4 hours.
- Only signed-in users may get relay tickets.
- Log total bytes per day and refuse new relays near 80 % of the monthly budget (about 10 TB on Oracle Always Free).
- **Relay quality:** when relayed, the PC should drop to **720p at about 6–8 Mbps** automatically. Put a "Relayed" flag in the Welcome so the phone can show "Connected through relay" with a small icon.

**Budget:**
- 8 Mbps is about 3.6 GB per hour, so 10 TB covers about 2,700 relayed hours a month.
- Only relayed connections count. Direct connections from part 4 cost nothing.

### Option B: a standard TURN server (coturn)

Run `coturn` on the server and implement a TURN client (RFC 8656) on both sides. It is battle-tested, but implementing the client in C# and Kotlin is far more work than option A's forwarder. Prefer A unless you later move to WebRTC.

### Option C: Tailscale as the fallback (zero server work)

If someone already uses Tailscale, it relays through its own free servers (called DERP). Keep supporting a typed Tailscale address. The connect cards already remember it.

### Done when

- The stream still works with UDP hole punching deliberately broken (block the punch packets in a test).
- The server's byte counters and budget limits work.

---

## Cross-cutting requirements

1. **Mobile data mode (phone).** When the phone's active network is cellular (`ConnectivityManager` / `NetworkCapabilities.TRANSPORT_CELLULAR`), ask for 720p at about 8 Mbps unless the user opts out, and show the estimated GB per hour. Video at 30 Mbps uses about 13.5 GB per hour of the phone's data plan, whether the connection is direct or relayed.
2. **Everything optional.** No account → LAN works exactly as today. "Allow connections from the internet" is off by default on the PC.
3. **Old versions.** Every new message has a new type number. New Hello and Welcome capabilities go in feature and flag bits. Old apps ignore unknown types; never change existing message sizes.
4. **Tests.**
   - Golden-bytes tests on both sides for every new message, as `ProtocolTest.kt` and `HostTests.cs` do now.
   - Unit tests for the server's rules: expiry, uid checks, rate limits, ticket signing and expiry.
5. **Secrets.**
   - The PC stores its refresh token with DPAPI.
   - The phone relies on Firebase's storage. If you add anything else secret, use the Android Keystore.
   - The server's HMAC key lives only on the server, in an environment variable or a root-only file.
   - Never log tokens.
6. **Privacy.** Stats are per user and protected by the Firestore rules in part 2. Offer "Delete my cloud data" in Settings: delete everything under `users/{uid}`, then the Firebase account.

## Suggested order of work

1. Part 3.3, single-socket mode. It is small, testable on the LAN today, and required for everything after it.
2. Part 1, sign-in on the phone, then on the PC.
3. Part 2, cloud PCs list and stats.
4. Part 3, the rendezvous server and PC registration.
5. Part 4, hole punching.
6. Part 5, the relay with budget limits, then mobile data mode.
