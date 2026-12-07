package com.remotegamestreamer.client.cloud

import android.app.Activity
import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import androidx.credentials.ClearCredentialStateRequest
import androidx.credentials.CredentialManager
import androidx.credentials.GetCredentialRequest
import androidx.credentials.exceptions.GetCredentialCancellationException
import androidx.credentials.exceptions.GetCredentialException
import com.google.android.libraries.identity.googleid.GetSignInWithGoogleOption
import com.google.android.libraries.identity.googleid.GoogleIdTokenCredential
import com.remotegamestreamer.client.BuildConfig
import com.remotegamestreamer.client.net.SecretBox
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONObject
import java.io.File
import java.io.IOException
import java.net.HttpURLConnection
import java.net.URL
import java.net.URLEncoder
import java.time.LocalDate
import java.time.OffsetDateTime

/** Who is signed in. Never holds a token. */
data class AccountUser(val uid: String, val email: String, val displayName: String?, val photoUrl: String? = null)

class CloudException(message: String) : Exception(message)

/**
 * "Sign in with Google" on the phone: Credential Manager gives a Google ID token, which is exchanged
 * for a Firebase session over REST (no Firebase SDK or google-services.json). The same Google account
 * gets the same uid as on the PC, so the phone reads the stats the PC uploads. The Firebase refresh
 * token is sealed with the Android Keystore ([SecretBox]); tokens are never logged.
 */
class CloudAccount(context: Context) {
    private val prefs = context.applicationContext.getSharedPreferences("cloud_account", Context.MODE_PRIVATE)
    /** The account's Google picture, kept so it shows offline and isn't fetched every time. */
    private val avatarFile = File(context.applicationContext.filesDir, "avatar.png")
    private var idToken: String? = null
    private var idTokenExpiry = 0L

    val configured: Boolean get() = isConfigured()

    val user: AccountUser?
        get() {
            val uid = prefs.getString("uid", null) ?: return null
            return AccountUser(uid, prefs.getString("email", "").orEmpty(), prefs.getString("name", null), prefs.getString("photo", null))
        }

    /** Shows Google's account picker, then signs in to Firebase. */
    suspend fun signIn(activity: Activity): AccountUser {
        if (!configured) throw CloudException("Google sign-in isn't set up in this build.")
        val option = GetSignInWithGoogleOption.Builder(BuildConfig.CLOUD_WEB_CLIENT_ID).build()
        val result = try {
            CredentialManager.create(activity).getCredential(activity, GetCredentialRequest.Builder().addCredentialOption(option).build())
        } catch (e: GetCredentialCancellationException) {
            throw CloudException("Sign-in was cancelled.")
        } catch (e: GetCredentialException) {
            throw CloudException("Couldn't sign in with Google. Check the connection and try again.")
        }
        val google = runCatching { GoogleIdTokenCredential.createFrom(result.credential.data) }
            .getOrElse { throw CloudException("Google didn't return an account.") }
        val googleToken = google.idToken

        val reply = post(
            "https://identitytoolkit.googleapis.com/v1/accounts:signInWithIdp?key=${BuildConfig.CLOUD_API_KEY}",
            JSONObject().apply {
                put("postBody", "id_token=$googleToken&providerId=google.com")
                put("requestUri", "http://localhost")
                put("returnSecureToken", true)
            }.toString(), "application/json",
        )
        val refresh = SecretBox.seal(reply.getString("refreshToken").toByteArray())
            ?: throw CloudException("This phone can't store the sign-in securely.")
        idToken = reply.getString("idToken")
        idTokenExpiry = System.currentTimeMillis() + (reply.optString("expiresIn", "3600").toLongOrNull() ?: 3600) * 1000 - 300_000
        val photo = google.profilePictureUri?.toString() ?: reply.optString("photoUrl").ifEmpty { null }
        val user = AccountUser(reply.getString("localId"), reply.optString("email"), reply.optString("displayName").ifEmpty { null }, photo)
        prefs.edit().putString("uid", user.uid).putString("email", user.email).putString("name", user.displayName)
            .putString("photo", photo).putString("refresh", refresh).apply()
        avatarFile.delete() // a different account may have signed in
        return user
    }

    suspend fun signOut(context: Context) {
        prefs.edit().clear().apply()
        avatarFile.delete()
        idToken = null
        runCatching { CredentialManager.create(context).clearCredentialState(ClearCredentialStateRequest()) }
    }

    /** The saved picture, without going online; null until [avatar] has fetched one. */
    fun cachedAvatar(): Bitmap? = if (user != null && avatarFile.exists()) BitmapFactory.decodeFile(avatarFile.path) else null

    /**
     * The signed-in account's Google picture. Kept on the phone and fetched again after a week; when it can't be
     * fetched (offline, or the account has none) the saved one, or null.
     */
    suspend fun avatar(): Bitmap? {
        if (user == null) return null
        val fresh = avatarFile.exists() && System.currentTimeMillis() - avatarFile.lastModified() < AvatarMaxAge
        if (fresh) return cachedAvatar()
        return try {
            // Accounts signed in before pictures were kept have no address saved: ask Firebase for it.
            val url = prefs.getString("photo", null) ?: lookupPhoto()?.also { prefs.edit().putString("photo", it).apply() }
            if (url != null) download(sized(url))
            cachedAvatar()
        } catch (e: CloudException) {
            cachedAvatar()
        }
    }

    private suspend fun lookupPhoto(): String? {
        val reply = request("https://identitytoolkit.googleapis.com/v1/accounts:lookup?key=${BuildConfig.CLOUD_API_KEY}", "POST",
            JSONObject().put("idToken", token()).toString(), "application/json", null)
        return reply.optJSONArray("users")?.optJSONObject(0)?.optString("photoUrl")?.ifEmpty { null }
    }

    private suspend fun download(url: String) = withContext(Dispatchers.IO) {
        if (!url.startsWith("https://")) return@withContext
        val c = URL(url).openConnection() as HttpURLConnection
        try {
            c.connectTimeout = 15_000
            c.readTimeout = 20_000
            if (c.responseCode !in 200..299) return@withContext
            val bytes = c.inputStream.use { it.readBytes() }
            if (BitmapFactory.decodeByteArray(bytes, 0, bytes.size) == null) return@withContext // not a picture
            val tmp = File(avatarFile.path + ".tmp")
            tmp.writeBytes(bytes)
            if (!tmp.renameTo(avatarFile)) { avatarFile.delete(); tmp.renameTo(avatarFile) }
        } catch (e: IOException) {
            // Offline: the saved picture (if any) stays.
        } finally {
            c.disconnect()
        }
    }

    /** Google picture addresses end in a size like "=s96-c": ask for one sharp enough for the screen. */
    private fun sized(url: String) =
        if (url.contains("googleusercontent.com")) url.replace(Regex("""=s\d+(-c)?$"""), "") + "=s192-c" else url

    /** A Firebase ID token, refreshed when under 5 minutes from expiry. */
    private suspend fun token(): String {
        idToken?.takeIf { System.currentTimeMillis() < idTokenExpiry }?.let { return it }
        val refresh = SecretBox.open(prefs.getString("refresh", null))?.let { String(it) }
            ?: throw CloudException("Sign in again.")
        val reply = post(
            "https://securetoken.googleapis.com/v1/token?key=${BuildConfig.CLOUD_API_KEY}",
            "grant_type=refresh_token&refresh_token=" + URLEncoder.encode(refresh, "UTF-8"), "application/x-www-form-urlencoded",
        )
        idToken = reply.getString("id_token")
        idTokenExpiry = System.currentTimeMillis() + (reply.optString("expires_in", "3600").toLongOrNull() ?: 3600) * 1000 - 300_000
        reply.optString("refresh_token").takeIf { it.isNotEmpty() && it != refresh }?.let { rotated ->
            SecretBox.seal(rotated.toByteArray())?.let { prefs.edit().putString("refresh", it).apply() }
        }
        return idToken!!
    }

    /** What the account holds: every game's totals the PCs uploaded, and the seconds played in the last 7 days. */
    suspend fun fetchStats(): AccountStats {
        val uid = user?.uid ?: throw CloudException("Sign in first.")
        val base = "https://firestore.googleapis.com/v1/projects/${BuildConfig.CLOUD_PROJECT_ID}/databases/(default)/documents/users/$uid"
        val games = listDocuments("$base/games").map { f ->
            StatsGame(
                id = f.docId.substringAfter('_'), name = f.str("name"), pcId = f.str("pcId").ifEmpty { null },
                pcName = f.str("pcName").ifEmpty { null }, playtimeSeconds = f.long("playtimeSeconds"), runSeconds = f.long("runSeconds"),
                sessionCount = f.long("sessions").toInt(), lastPlayed = f.str("lastPlayed").ifEmpty { null },
                icon = f.str("icon").ifEmpty { null },
            )
        }.filter { it.name.isNotEmpty() }
        // One document per PC and month: each day's seconds per game. Days played on two PCs add up.
        val days = HashMap<Pair<LocalDate, String>, DayPlay>()
        for (m in listDocuments("$base/months")) {
            val month = runCatching { java.time.YearMonth.parse(m.str("month")) }.getOrNull() ?: continue
            val names = m.map("names")
            val dayMap = m.map("days")
            for (dayKey in dayMap.keys()) {
                val date = runCatching { month.atDay(dayKey.toInt()) }.getOrNull() ?: continue
                val perGame = Doc.mapOf(dayMap.optJSONObject(dayKey))
                for (gameId in perGame.keys()) {
                    val name = names.optJSONObject(gameId)?.optString("stringValue").orEmpty()
                    if (name.isEmpty()) continue
                    val secs = Doc.longOf(perGame.optJSONObject(gameId))
                    val key = date to name.lowercase()
                    days[key] = DayPlay(date, key.second, name, (days[key]?.seconds ?: 0) + secs)
                }
            }
        }
        return AccountStats(games, days.values.toList())
    }

    private suspend fun listDocuments(url: String): List<Doc> {
        val out = mutableListOf<Doc>()
        var page: String? = null
        do {
            val reply = get(url + "?pageSize=300" + (page?.let { "&pageToken=" + URLEncoder.encode(it, "UTF-8") } ?: ""))
            val docs = reply.optJSONArray("documents")
            if (docs != null) for (i in 0 until docs.length()) {
                val d = docs.getJSONObject(i)
                out += Doc(d.optString("name").substringAfterLast('/'), d.optJSONObject("fields") ?: JSONObject())
            }
            page = reply.optString("nextPageToken").ifEmpty { null }
        } while (page != null && out.size < 3000)
        return out
    }

    /** A Firestore document's typed fields. */
    private class Doc(val docId: String, val fields: JSONObject) {
        fun str(key: String): String = fields.optJSONObject(key)?.let { it.optString("stringValue").ifEmpty { it.optString("timestampValue") } }.orEmpty()
        fun long(key: String): Long = longOf(fields.optJSONObject(key))
        /** A map field's own fields. */
        fun map(key: String): JSONObject = mapOf(fields.optJSONObject(key))

        companion object {
            fun mapOf(value: JSONObject?): JSONObject = value?.optJSONObject("mapValue")?.optJSONObject("fields") ?: JSONObject()
            fun longOf(value: JSONObject?): Long = value?.let { it.optString("integerValue").toLongOrNull() ?: it.optDouble("doubleValue", 0.0).toLong() } ?: 0L
        }
    }

    private suspend fun get(url: String): JSONObject = request(url, "GET", null, null, token())

    private suspend fun post(url: String, body: String, type: String): JSONObject = request(url, "POST", body, type, null)

    private suspend fun request(url: String, method: String, body: String?, type: String?, bearer: String?): JSONObject = withContext(Dispatchers.IO) {
        val c = URL(url).openConnection() as HttpURLConnection
        try {
            c.requestMethod = method
            c.connectTimeout = 15_000
            c.readTimeout = 20_000
            bearer?.let { c.setRequestProperty("Authorization", "Bearer $it") }
            if (body != null) {
                c.doOutput = true
                c.setRequestProperty("Content-Type", type)
                c.outputStream.use { it.write(body.toByteArray()) }
            }
            val code = c.responseCode
            val text = (if (code in 200..299) c.inputStream else c.errorStream)?.bufferedReader()?.use { it.readText() }.orEmpty()
            val json = runCatching { JSONObject(text) }.getOrElse { JSONObject() }
            if (code !in 200..299) {
                val reason = json.optJSONObject("error")?.optString("message") ?: json.optString("error")
                throw CloudException(if (code == 401 || code == 403) "Sign in again." else "Google answered $code $reason".trim())
            }
            json
        } catch (e: IOException) {
            throw CloudException("No connection. Try again when you're online.")
        } finally {
            c.disconnect()
        }
    }

    companion object {
        private const val AvatarMaxAge = 7L * 24 * 60 * 60 * 1000
        fun isConfigured() = BuildConfig.CLOUD_PROJECT_ID.isNotEmpty() && BuildConfig.CLOUD_API_KEY.isNotEmpty() && BuildConfig.CLOUD_WEB_CLIENT_ID.isNotEmpty()
    }
}

/** The account's stats: totals per game, and each day's time per game for the last 13 months. */
data class AccountStats(val games: List<StatsGame>, val days: List<DayPlay>, val fetchedAt: OffsetDateTime = OffsetDateTime.now())
