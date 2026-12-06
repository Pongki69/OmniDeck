package com.remotegamestreamer.client.net

import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetAddress
import java.net.NetworkInterface
import java.net.SocketTimeoutException

/** A PC that answered: where it is, and what it says about itself. */
data class FoundPc(val address: String, val id: Int, val name: String, val hasPassword: Boolean)

/**
 * Finds OmniDeck PCs on the local network by asking "who has this ID?" (or "who's there?") on the
 * PC's port: broadcast to every Wi-Fi/Ethernet network the phone is on, and sent straight to any
 * addresses we already know (a broadcast doesn't cross a VPN like Tailscale). Blocking: call off the main thread.
 */
object PcFinder {
    private const val PORT = 9050

    /** [id] 0 lists every PC; otherwise stops at the first PC with that ID. */
    fun find(id: Int, knownAddresses: Collection<String> = emptyList(), timeoutMs: Int = 1500): List<FoundPc> {
        val found = LinkedHashMap<String, FoundPc>()
        val request = Protocol.buildLookup(id)
        val targets = (broadcastAddresses() + knownAddresses.mapNotNull { runCatching { InetAddress.getByName(it) }.getOrNull() }).distinct()
        if (targets.isEmpty()) return emptyList()
        try {
            DatagramSocket().use { socket ->
                socket.broadcast = true
                val buffer = ByteArray(64)
                val reply = DatagramPacket(buffer, buffer.size)
                val end = System.currentTimeMillis() + timeoutMs
                var nextSend = 0L
                while (true) {
                    val now = System.currentTimeMillis()
                    if (now >= end) break
                    if (now >= nextSend) { // a few tries, in case one is dropped
                        for (t in targets) runCatching { socket.send(DatagramPacket(request, request.size, t, PORT)) }
                        nextSend = now + 400
                    }
                    socket.soTimeout = maxOf(1L, minOf(end, nextSend) - now).toInt()
                    try {
                        socket.receive(reply)
                    } catch (_: SocketTimeoutException) {
                        continue
                    }
                    val info = Protocol.parseLookupReply(buffer, reply.length) ?: continue
                    if (id != 0 && info.id != id) continue
                    val address = reply.address.hostAddress ?: continue
                    found[address] = FoundPc(address, info.id, info.name, info.hasPassword)
                    if (id != 0) break
                }
            }
        } catch (_: java.io.IOException) {
            // No network: nothing found.
        }
        return found.values.toList()
    }

    /** Asks one address who it is. Null for a PC that doesn't answer (off, or an OmniDeck too old to say). */
    fun probe(address: String, timeoutMs: Int = 700): FoundPc? {
        val target = runCatching { InetAddress.getByName(address) }.getOrNull() ?: return null
        val request = Protocol.buildLookup(0)
        return try {
            DatagramSocket().use { socket ->
                val buffer = ByteArray(64)
                val reply = DatagramPacket(buffer, buffer.size)
                repeat(2) {
                    socket.send(DatagramPacket(request, request.size, target, PORT))
                    socket.soTimeout = timeoutMs / 2
                    try {
                        socket.receive(reply)
                        val info = Protocol.parseLookupReply(buffer, reply.length)
                        if (info != null) return FoundPc(address, info.id, info.name, info.hasPassword)
                    } catch (_: SocketTimeoutException) {
                    }
                }
                null
            }
        } catch (_: java.io.IOException) {
            null
        }
    }

    private fun broadcastAddresses(): List<InetAddress> {
        val result = mutableListOf<InetAddress>()
        runCatching {
            for (nic in NetworkInterface.getNetworkInterfaces()) {
                if (!nic.isUp || nic.isLoopback) continue
                for (a in nic.interfaceAddresses) if (a.address is Inet4Address) a.broadcast?.let(result::add)
            }
        }
        result += InetAddress.getByName("255.255.255.255")
        return result.distinct()
    }
}
