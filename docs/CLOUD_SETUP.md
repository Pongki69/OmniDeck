# Google sign-in, cloud stats and Drive backup: setup

OmniDeck can save play stats to the user's Google account:

- **Firestore** holds small live totals (per game, per day, per PC). The phone reads them.
- **Google Drive** holds the full stats file with every session, in a hidden app folder only OmniDeck can see.
- **Export / Import** of the same JSON file works in both apps with no account at all.

The code is in place, but sign-in stays off until the apps are given the IDs of a Firebase project. This guide creates that project. It takes about 20 minutes and is free (Firebase Spark plan).

## 1. Create the Firebase project

1. Go to <https://console.firebase.google.com> and choose **Create a project**. Google Analytics isn't needed.
2. Go to **Build → Authentication → Get started → Sign-in method**, and enable **Google**. Pick a support email.
   - Google then creates a "Web client (auto created by Google Service)" OAuth client. Its client ID is the phone's `webClientId` (step 4).
3. Go to **Build → Firestore Database → Create database**. Production mode is fine; pick a region near you.
4. Open the **Rules** tab, paste the following and click **Publish**. Each user can only reach their own data:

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

5. In **Project settings → General**, note the **Project ID** and the **Web API key**.

## 2. Google Cloud: Drive, consent screen and the PC's client

Open <https://console.cloud.google.com> and select the same project.

1. **APIs & Services → Library**: enable **Google Drive API**.
2. **Google Auth Platform** (the newer name for "OAuth consent screen"):
   - **Branding:** app name (OmniDeck) and a support email.
   - **Audience:** External. *In production* or *Testing* both work. In Testing, add every Google account that will sign in under **Test users** (up to 100).
   - **Data Access → Add or remove scopes:** tick `openid`, `.../auth/userinfo.email` and `.../auth/userinfo.profile`. Type `drive.appdata` in the filter, tick `.../auth/drive.appdata`, then **Update** and **Save**. Google rates `drive.appdata` as non-sensitive, so the app needs no verification.
3. **Google Auth Platform → Clients → Create client**:
   - **Application type:** Desktop app.
   - **Name:** OmniDeck PC.
   - Copy the **client ID** and **client secret**, or download the JSON. The secret may only be shown once. A desktop app's "secret" isn't truly secret: it ships inside every copy. The sign-in is protected by PKCE.

## 3. The phone's Android client

Google only lets a signed app sign in, so the phone needs an Android OAuth client:

1. In Firebase, go to **Project settings → Your apps → Add app → Android**, with package `com.remotegamestreamer.client`.
2. Add the **SHA-1** of every key that signs the app. A `google-services.json` download isn't needed; you can skip it.
   - **Debug builds:** `keytool -list -v -keystore %USERPROFILE%\.android\debug.keystore -alias androiddebugkey -storepass android`
   - **Release builds:** the SHA-1 of the `omnideck` key in the file that `OMNIDECK_KEYSTORE` points to.

## 4. Give the apps the IDs

Neither file goes into git; both names are in `.gitignore`.

### PC

Create `%LOCALAPPDATA%\OmniDeck\cloud-config.json`. The same file next to `OmniDeck.exe` also works, so the installer can carry it.

```json
{
  "projectId": "your-project-id",
  "apiKey": "AIza...",
  "desktopClientId": "1234-abc.apps.googleusercontent.com",
  "desktopClientSecret": "GOCSPX-..."
}
```

Restart OmniDeck. **Settings → System → Google account** now shows **Sign in with Google**.

### Phone

Create `MobileClient/cloud.properties`, then rebuild the app:

```
projectId=your-project-id
apiKey=AIza...
webClientId=1234-xyz.apps.googleusercontent.com
```

`webClientId` is the **Web client (auto created by Google Service)** ID from step 1, not the Desktop or Android client. The app's **Settings → Account & stats** now offers **Sign in with Google**.

## 5. Check that it works

1. **PC:** go to Settings → System → Google account → **Sign in with Google**. The browser opens; pick a test user. Then:
   - "Synced …" appears within a minute.
   - Firestore shows `users/{uid}/pcs`, `games` and `months`.
2. **Drive backup:** click **Sync now**. Drive's app folder can't be browsed, so check by clicking **Restore from Google Drive**: it should answer "Nothing new: this history is already here".
3. **Phone:** go to Settings → Account & stats → **Sign in with Google** with the same account. The PC's games appear with their times.
4. **Export / Import:**
   - Export on the PC, then import the file on the phone: the games appear.
   - Export on the phone, then import on the PC: nothing is counted twice.

## 6. Release builds (GitHub Actions)

`cloud.properties` is never committed, so the release workflow builds it from repository secrets. Add them once in GitHub under **Settings → Secrets and variables → Actions → New repository secret**:

| Secret | Value (same as in `cloud.properties`) |
|---|---|
| `CLOUD_PROJECT_ID` | `projectId` |
| `CLOUD_API_KEY` | `apiKey` |
| `CLOUD_WEB_CLIENT_ID` | `webClientId` |

If any is missing, the release stops at its first step and says which one. Add it, then use **Re-run all jobs** on that run.

The release APK is signed with the release key, not the debug key, so Google sign-in needs that key's SHA-1 as well:

1. Open the release run's **Test and build Android app** step. The last line shows `SHA-1 digest: …`.
2. In the Firebase console, open **Project settings → Your apps → Android app → Add fingerprint** and paste it (as pairs of hex digits separated by colons, or as one string).

The installed debug build and the release APK are signed differently, so Android won't install one over the other. Uninstall the debug build first. Its stats cache goes, and comes back from the cloud after you sign in.

The PC's `cloud-config.json` is not part of the installer. Each PC keeps its own copy in `%LOCALAPPDATA%\OmniDeck`.

## What is stored, and where

| Where | What | Written by |
|---|---|---|
| `users/{uid}/pcs/{pcId}` | PC name, last seen, app version, number of games | PC |
| `users/{uid}/games/{pcId}_{gameId}` | Game name, play and run seconds, session count, last played, a 72 px icon (Base64 PNG, a few KB) | PC, a minute after play changes (unchanged games aren't rewritten) |
| `users/{uid}/months/{pcId}_{yyyy-MM}` | Seconds per game for each day of the month, for the last 13 months. The phone's Today / Week / Month / Year tabs read these | PC |
| Drive app folder `omnideck-stats-pc-{pcId}.json` | The full stats file, every session | PC, at most hourly and on Sync now |
| PC `%LOCALAPPDATA%\OmniDeck\account.bin` | Email, uid, refresh tokens (DPAPI-encrypted) | PC |
| Phone app storage | Email, uid, refresh token (Keystore-sealed); the last stats seen | Phone |

What is never uploaded:
- Full cover art. Only a small icon cut from it (or from the game's program) goes up.
- Access passwords and the keys made from them.
- Game paths.
- Anything about the stream.

Tokens are never written to logs.

## Rollback

| Want | Do |
|---|---|
| Turn cloud features off | Delete `cloud-config.json` (PC) and `cloud.properties` (phone, then rebuild). Export and Import keep working. |
| Sign out | PC: **Settings → System → Google account → Sign out** (deletes `account.bin`). Phone: **Account & stats → Sign out**. |
| Remove the cloud data | Delete `users/{uid}` in the Firestore console. Revoke OmniDeck at <https://myaccount.google.com/permissions>, which also removes its Drive app folder. |
| Undo a PC import | Imports only add. To go back, restore `%LOCALAPPDATA%\OmniDeck\library.json` from a copy made before the import. Exporting first gives you one. |
