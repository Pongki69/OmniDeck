package com.remotegamestreamer.client.net

import com.remotegamestreamer.client.AppSettings
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.SocketTimeoutException
import java.security.GeneralSecurityException
import java.security.interfaces.ECPublicKey

open class SessionException(message: String) : Exception(message)

/** The PC refused the PIN or password. */
class WrongSecretException(message: String) : SessionException(message)

/** The PC still has a phone connected (for example the stream being replaced on a reconnect). */
class BusyException(message: String) : SessionException(message)

/** Owns the three UDP sockets and performs the encrypted PIN handshake. */
/** [keyName] is what the PC's security key is remembered under: its ID when known, otherwise its address. */
class SessionClient(private val hostAddress: String, port: Int = 9050, private val keyName: String = hostAddress) {
    val host: InetAddress = InetAddress.getByName(hostAddress)
    // Large receive buffer: in single-socket mode the whole video stream arrives here.
    val control = DatagramSocket().apply { receiveBufferSize = 4 * 1024 * 1024; connect(host, port) }
    val video = DatagramSocket().apply { receiveBufferSize = 4 * 1024 * 1024 }
    val audio = DatagramSocket()

    lateinit var keys: SessionKeys
        private set

    /** The PC agreed to send everything on [control] (single-socket mode), set by [connect]. */
    var singleSocket = false
        private set
    private var shared: SharedSocket? = null

    /** Where video, audio and control replies are read from, whichever way the PC sends them. Valid after [connect]. */
    val videoIn: PacketChannel get() = shared?.video ?: SocketChannel(video)
    val audioIn: PacketChannel get() = shared?.audio ?: SocketChannel(audio)
    val controlIn: PacketChannel get() = shared?.control ?: SocketChannel(control)

    private val buffer = ByteArray(256)
    private val reply = DatagramPacket(buffer, buffer.size)

    /** Blocks until the host answers. Throws [SessionException] with a user-readable reason. */
    /** [passwordKey]: sign in with the PC's access password ([AccessKey]) instead of [pin]. */
    fun connect(pin: Int, request: Protocol.StreamRequest, settings: AppSettings, passwordKey: ByteArray? = null): Protocol.Welcome {
        control.soTimeout = 500

        val hostPublic = exchange(Protocol.buildKeyRequest()) { Protocol.parseKeyReply(buffer, it) } ?: throw noAnswer()
        val fingerprint = hostPublic.joinToString("") { "%02X".format(it) }
        val saved = settings.hostKey(keyName)
        if (saved != null && saved != fingerprint) {
            throw SessionException("This PC's security key has changed. If you reinstalled OmniDeck, use Settings > Forget saved PCs. If not, someone may be intercepting the connection.")
        }

        val secureHello: ByteArray
        val sessionKeys: SessionKeys
        try {
            val pair = Crypto.newKeyPair()
            val params = (pair.public as ECPublicKey).params
            val clientPublic = Crypto.encodePublic(pair.public)
            val secret = Crypto.sharedSecret(pair.private, Crypto.decodePublic(hostPublic, params))
            sessionKeys = SessionKeys(secret, clientPublic, hostPublic)
            val hello = Protocol.buildHello(if (passwordKey != null) Protocol.PASSWORD_PIN else pin,
                video.localPort, if (request.sound) audio.localPort else 0, request)
            secureHello = Protocol.buildSecureHello(clientPublic, sessionKeys.helloKey, hello, passwordKey, Protocol.buildHelloExtra(request))
        } catch (_: GeneralSecurityException) {
            throw SessionException("The PC sent an invalid security key.")
        }

        val plain = ByteArray(64)
        val welcome = exchange(secureHello) { length ->
            val n = sessionKeys.control.open(buffer, length, plain)
            if (n < 0) null else Protocol.parseWelcome(plain, n)
        } ?: throw noAnswer()

        when (welcome.status) {
            Protocol.STATUS_OK -> {
                settings.rememberHostKey(keyName, fingerprint) // only a PC holding the private key gets this far
                keys = sessionKeys
                singleSocket = request.singleSocket && welcome.singleSocket
                if (singleSocket) shared = SharedSocket(control)
                return welcome
            }
            Protocol.STATUS_BAD_PIN -> throw WrongSecretException(if (passwordKey != null) "Wrong password" else "Wrong PIN")
            Protocol.STATUS_BUSY -> throw BusyException("Another phone is already connected")
            Protocol.STATUS_LOCKED -> throw SessionException("Too many wrong tries. Wait 30 seconds.")
            else -> throw SessionException("Host refused the connection")
        }
    }

    private fun noAnswer() = SessionException("No answer from the PC. Check the address, that the host is running and up to date, and the Windows firewall.")

    private fun <T> exchange(request: ByteArray, parse: (Int) -> T?): T? {
        repeat(8) {
            try {
                control.send(DatagramPacket(request, request.size))
                control.receive(reply)
            } catch (_: SocketTimeoutException) {
                return@repeat
            } catch (_: java.io.IOException) {
                // ICMP unreachable while the host is not listening yet.
                Thread.sleep(250)
                return@repeat
            }
            parse(reply.length)?.let { return it }
        }
        return null
    }

    fun close() {
        control.close()
        video.close()
        audio.close()
    }
}
