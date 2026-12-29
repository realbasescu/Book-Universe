package io.github.realbasescu.bookdownloader

import android.Manifest
import android.annotation.SuppressLint
import android.bluetooth.BluetoothAdapter
import android.bluetooth.BluetoothManager
import android.bluetooth.BluetoothServerSocket
import android.bluetooth.BluetoothSocket
import android.content.Context
import android.content.pm.PackageManager
import android.net.wifi.WifiManager
import android.os.Build
import android.os.SystemClock
import androidx.core.content.ContextCompat
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.update
import org.json.JSONObject
import java.io.Closeable
import java.io.DataInputStream
import java.io.File
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.math.BigInteger
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.net.ServerSocket
import java.net.Socket
import java.nio.ByteBuffer
import java.security.MessageDigest
import java.security.SecureRandom
import java.util.UUID
import java.util.concurrent.atomic.AtomicBoolean
import javax.crypto.Cipher
import javax.crypto.Mac
import javax.crypto.spec.IvParameterSpec
import javax.crypto.spec.SecretKeySpec
import kotlin.concurrent.thread

/** O problemă explicată pe înțelesul omului; [why] e motivul trimis calculatorului. */
class TransferException(message: String, val why: String = "") : Exception(message)

/** Calculatoarele cunoscute: după prima împerechere (cu cod) nu mai cerem confirmare. Nu intră în copiile de siguranță. */
private class KnownComputers(private val file: File) {
    private val root: JSONObject = runCatching { JSONObject(file.readText()) }.getOrDefault(JSONObject())
    val myId: String

    init {
        val id = root.optString("id")
        myId = if (id.length == 32) id else TransferCrypto.hex(TransferCrypto.random(16)).also { root.put("id", it); save() }
        if (root.optJSONObject("peers") == null) root.put("peers", JSONObject())
    }

    @Synchronized fun key(id: String): String = root.getJSONObject("peers").optJSONObject(id)?.optString("key").orEmpty()

    @Synchronized fun remember(id: String, name: String, key: String) {
        if (id.isBlank() || key(id) == key) return
        root.getJSONObject("peers").put(id, JSONObject().put("name", name).put("key", key))
        save()
    }

    private fun save() { runCatching { file.writeText(root.toString()) } }
}

private object TransferCrypto {
    /** Grupul 14 din RFC 3526 (2048 de biți), generatorul 2. */
    val PRIME = BigInteger(
        "FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD129024E088A67CC74020BBEA63B139B22514A08798E3404DD" +
            "EF9519B3CD3A431B302B0A6DF25F14374FE1356D6D51C245E485B576625E7EC6F44C42E9A637ED6B0BFF5CB6F406B7ED" +
            "EE386BFB5A899FA5AE9F24117C4B1FE649286651ECE45B3DC2007CB8A163BF0598DA48361C55D39A69163FA8FD24CF5F" +
            "83655D23DCA3AD961C62F356208552BB9ED529077096966D670C354E4ABC9804F1746C08CA18217C32905E462E36CE3B" +
            "E39E772C180E86039B2783A2EC07A28FB5C55DF06F4C52C9DE2BCBF6955817183995497CEA956AE515D2261898FA0510" +
            "15728E5A8AACAA68FFFFFFFFFFFFFFFF", 16,
    )
    private val rng = SecureRandom()

    fun random(n: Int) = ByteArray(n).also { rng.nextBytes(it) }
    fun hex(b: ByteArray) = b.joinToString("") { "%02x".format(it) }
    fun fromHex(s: String): ByteArray {
        if (s.length % 2 != 0 || s.any { Character.digit(it, 16) < 0 }) throw TransferException("Mesaj de neînțeles de la calculator.")
        return ByteArray(s.length / 2) { ((Character.digit(s[2 * it], 16) shl 4) or Character.digit(s[2 * it + 1], 16)).toByte() }
    }
    fun sha(vararg parts: ByteArray): ByteArray = MessageDigest.getInstance("SHA-256").run { parts.forEach { update(it) }; digest() }
    fun mac(key: ByteArray, vararg parts: ByteArray): ByteArray =
        Mac.getInstance("HmacSHA256").run { init(SecretKeySpec(key, "HmacSHA256")); parts.forEach { update(it) }; doFinal() }
    fun u32(n: Int): ByteArray = ByteBuffer.allocate(4).putInt(n).array()
    /** Numărul ca 256 de octeți, cel mai semnificativ primul. */
    fun bytes256(v: BigInteger): ByteArray {
        val raw = v.toByteArray().let { if (it.size > 256) it.copyOfRange(it.size - 256, it.size) else it }
        return ByteArray(256 - raw.size) + raw
    }
}

/**
 * Legătura criptată cu Book Downloader de pe calculator (perechea clasei SecureLink din src/Transfer.cs, rolul celui care primește).
 * Mesaj = fel (1 octet) + lungime (4) + conținut. Cheile vin dintr-un schimb Diffie-Hellman; codul de 4 cifre arată dacă s-a
 * băgat cineva la mijloc (calculatorul își anunță întâi amprenta numărului, deci nimeni nu poate potrivi codul).
 */
private class SecureLink(input: InputStream, private val out: OutputStream) {
    companion object {
        const val HELLO = 1; const val ANSWER = 2; const val NUMBER = 3; const val READY = 4; const val START = 5
        const val PIECE = 6; const val END = 7; const val FINISH = 8; const val DONE = 9; const val BYE = 10
        const val MAX_FRAME = 1024 * 1024
        const val VERSION = 1
        const val NOT_OURS = "Celălalt dispozitiv nu răspunde ca Book Downloader."

        fun frame(kind: Int, body: ByteArray): ByteArray = ByteBuffer.allocate(5 + body.size).put(kind.toByte()).putInt(body.size).put(body).array()
    }

    private val inp = DataInputStream(input)
    private var macOut = ByteArray(0)
    private var macIn = ByteArray(0)
    private lateinit var keyOut: SecretKeySpec
    private lateinit var keyIn: SecretKeySpec
    private val aes = Cipher.getInstance("AES/CTR/NoPadding")
    private var seqOut = 0L
    private var seqIn = 0L

    var peerId = ""; private set
    var peerName = ""; private set
    var code = ""; private set
    var keepKey = ""; private set
    var known = false; private set
    var files = 0; private set
    var total = 0L; private set

    fun available(): Int = inp.available()

    private fun writeRaw(kind: Int, body: ByteArray) { out.write(frame(kind, body)); out.flush() }

    private fun readRaw(): Pair<Int, ByteArray> {
        val kind = inp.readUnsignedByte()
        val len = inp.readInt()
        if (len < 0 || len > MAX_FRAME) throw TransferException("Mesaj de neînțeles de la calculator.")
        return kind to ByteArray(len).also { inp.readFully(it) }
    }

    private fun readPlain(kind: Int): Pair<JSONObject, ByteArray> {
        val (k, raw) = readRaw()
        val o = J.obj(String(raw, Charsets.UTF_8)) ?: throw TransferException(NOT_OURS)
        if (k == BYE) throw TransferException("Calculatorul a oprit trimiterea.")
        if (k != kind) throw TransferException(NOT_OURS)
        return o to raw
    }

    fun handshake(me: KnownComputers, myName: String) {
        val secret = BigInteger(1, TransferCrypto.random(32))
        val mine = TransferCrypto.bytes256(BigInteger.valueOf(2).modPow(secret, TransferCrypto.PRIME))
        val (h, hello) = readPlain(HELLO)
        if (h.optString("app") != "bookdl") throw TransferException(NOT_OURS)
        if (h.optInt("v") != VERSION) {
            writeRaw(BYE, JSONObject().put("why", "versiune").put("name", myName).toString().toByteArray())
            throw TransferException("Book Downloader de pe calculator are altă versiune. Actualizează aplicația și încearcă din nou.")
        }
        peerId = h.optString("id").take(64)
        peerName = h.optString("name").trim().take(60).ifEmpty { "Calculator" }
        files = h.optInt("files")
        total = h.optLong("total")
        val old = me.key(peerId)
        val answer = JSONObject().put("app", "bookdl").put("v", VERSION).put("id", me.myId).put("name", myName)
            .put("number", TransferCrypto.hex(mine)).put("known", old.length == 64).toString().toByteArray()
        writeRaw(ANSWER, answer)
        val (n, number) = readPlain(NUMBER)
        val theirs = TransferCrypto.fromHex(n.optString("number"))
        if (!MessageDigest.isEqual(TransferCrypto.fromHex(h.optString("print")), TransferCrypto.sha(theirs, TransferCrypto.fromHex(n.optString("salt")))))
            throw TransferException("Legătura nu e sigură (numerele nu se potrivesc). Încearcă din nou.")
        val g = BigInteger(1, theirs)
        if (g <= BigInteger.ONE || g >= TransferCrypto.PRIME - BigInteger.ONE) throw TransferException("Legătura nu e sigură. Încearcă din nou.")
        known = n.optBoolean("known") && old.length == 64

        val shared = TransferCrypto.bytes256(g.modPow(secret, TransferCrypto.PRIME))
        val said = TransferCrypto.sha(TransferCrypto.u32(hello.size), hello, TransferCrypto.u32(answer.size), answer, TransferCrypto.u32(number.size), number)
        val seed = TransferCrypto.sha("bookdl-1".toByteArray(), shared)
        val rootKey = TransferCrypto.mac(seed, said, if (known) TransferCrypto.fromHex(old) else ByteArray(0))
        fun derive(label: String) = TransferCrypto.mac(rootKey, label.toByteArray())
        keyIn = SecretKeySpec(derive("sender enc"), "AES"); macIn = derive("sender mac")
        keyOut = SecretKeySpec(derive("receiver enc"), "AES"); macOut = derive("receiver mac")
        // cheia rămâne cea de la împerechere (vezi Transfer.cs)
        keepKey = if (known) old else TransferCrypto.hex(derive("remember"))
        code = BigInteger(1, derive("code").copyOf(8)).mod(BigInteger.valueOf(10000)).toInt().toString().padStart(4, '0')
    }

    private fun ctr(key: SecretKeySpec, seq: Long, data: ByteArray, len: Int): ByteArray {
        if (len == 0) return ByteArray(0)
        aes.init(Cipher.ENCRYPT_MODE, key, IvParameterSpec(ByteBuffer.allocate(16).putLong(seq).putLong(0).array()))
        return aes.doFinal(data, 0, len)
    }

    private fun macOf(key: ByteArray, kind: Int, seq: Long, data: ByteArray, len: Int): ByteArray = Mac.getInstance("HmacSHA256").run {
        init(SecretKeySpec(key, "HmacSHA256"))
        update(ByteBuffer.allocate(9).put(kind.toByte()).putLong(seq).array())
        update(data, 0, len)
        doFinal()
    }

    fun say(kind: Int, body: ByteArray = ByteArray(0)) {
        val enc = ctr(keyOut, seqOut, body, body.size)
        writeRaw(kind, enc + macOf(macOut, kind, seqOut, enc, enc.size))
        seqOut++
    }

    fun hear(): Pair<Int, ByteArray> {
        val (kind, raw) = readRaw()
        val len = raw.size - 32
        if (len < 0) throw TransferException("Mesaj de neînțeles de la calculator.")
        if (!MessageDigest.isEqual(macOf(macIn, kind, seqIn, raw, len), raw.copyOfRange(len, raw.size)))
            throw TransferException("Datele au fost schimbate pe drum. Încearcă din nou.")
        val plain = ctr(keyIn, seqIn, raw, len)
        seqIn++
        if (kind == BYE) throw TransferException("„$peerName” a oprit trimiterea.")
        return kind to plain
    }

    /** Anunță oprirea (înainte de înțelegerea cheilor nu e nimic de spus criptat). */
    fun bye(why: String) {
        if (macOut.isEmpty()) return
        runCatching { say(BYE, JSONObject().put("why", why).toString().toByteArray()) }
    }
}

/**
 * „Primește”: cât e deschis ecranul, calculatoarele din aceeași rețea (sau din apropiere, prin Bluetooth) pot trimite cărți direct aici.
 * Fără internet și fără server la mijloc; totul e criptat, iar un calculator nou trebuie confirmat cu un cod.
 */
object PhoneReceiver {
    const val PORT = 47841
    /** Același cu BluetoothWin.AppService din versiunea Windows. */
    private val SERVICE: UUID = UUID.fromString("7c1d5a3e-2b94-4f0e-9a61-3d8e5b0c7841")
    private const val CONFIRM_MS = 120_000L

    data class Received(val title: String, val already: Boolean)

    data class State(
        val on: Boolean = false,
        val name: String = "",
        val addresses: List<String> = emptyList(),
        val bluetooth: Boolean = false,
        val peer: String = "",
        /** Nevid = omul trebuie să spună dacă e același cod ca pe calculator. */
        val code: String = "",
        val channel: String = "",
        val file: String = "",
        val index: Int = 0,
        val count: Int = 0,
        val got: Long = 0,
        val total: Long = 0,
        val message: String = "",
        val error: Boolean = false,
        val received: List<Received> = emptyList(),
    ) { val busy get() = peer.isNotEmpty() }

    private val _state = MutableStateFlow(State())
    val state: StateFlow<State> = _state

    private var session: Session? = null

    @Synchronized fun start(ctx: Context) {
        if (session != null) return
        session = Session(ctx.applicationContext).also { it.open() }
    }

    @Synchronized fun stop() {
        session?.close()
        session = null
        _state.value = State()
    }

    /** După ce s-a dat permisiunea sau s-a pornit Bluetooth. */
    @Synchronized fun startBluetooth() { session?.openBluetooth() }

    /** Răspunsul la „E același cod?”. */
    @Synchronized fun answer(same: Boolean) { session?.answer = same }

    /** Oprește doar transferul curent. */
    @Synchronized fun cancelTransfer() { session?.cancelTransfer() }

    @Synchronized fun refreshAddresses() {
        val s = session ?: return
        val now = s.addresses()
        if (now != _state.value.addresses) _state.update { it.copy(addresses = now) }
    }

    fun bluetoothAdapter(ctx: Context): BluetoothAdapter? = ctx.getSystemService(BluetoothManager::class.java)?.adapter

    fun bluetoothPermissions(): Array<String> =
        if (Build.VERSION.SDK_INT >= 31) arrayOf(Manifest.permission.BLUETOOTH_CONNECT, Manifest.permission.BLUETOOTH_ADVERTISE) else emptyArray()

    fun canUseBluetooth(ctx: Context): Boolean =
        bluetoothPermissions().all { ContextCompat.checkSelfPermission(ctx, it) == PackageManager.PERMISSION_GRANTED }

    fun deviceName(ctx: Context): String =
        (runCatching { android.provider.Settings.Global.getString(ctx.contentResolver, "device_name") }.getOrNull()?.takeIf { it.isNotBlank() } ?: Build.MODEL).take(60)

    private class Session(private val app: Context) {
        private val computers = KnownComputers(File(app.noBackupFilesDir, "transfer-peers.json"))
        private val name = deviceName(app)
        private val busy = AtomicBoolean(false)
        @Volatile private var closed = false
        @Volatile private var current: Closeable? = null
        @Volatile private var canceled = false
        @Volatile var answer: Boolean? = null
        private var tcp: ServerSocket? = null
        private var udp: DatagramSocket? = null
        private var bt: BluetoothServerSocket? = null
        private var multicast: WifiManager.MulticastLock? = null
        private var wifi: WifiManager.WifiLock? = null

        fun open() {
            _state.value = State(on = true, name = name, addresses = addresses())
            // unele telefoane aruncă mesajele de căutare dacă nu cerem explicit să le primim
            runCatching {
                val wm = app.getSystemService(WifiManager::class.java)
                multicast = wm.createMulticastLock("bookdl-primeste").apply { setReferenceCounted(false); acquire() }
                @Suppress("DEPRECATION")
                wifi = wm.createWifiLock(WifiManager.WIFI_MODE_FULL_HIGH_PERF, "bookdl-primeste").apply { setReferenceCounted(false); acquire() }
            }
            val server = listenTcp()
            tcp = server
            if (server == null) _state.update { it.copy(message = "Nu pot primi prin Wi-Fi (rețeaua telefonului nu răspunde).", error = true) }
            else {
                _state.update { it.copy(addresses = addresses()) }
                thread(name = "primeste-tcp", isDaemon = true) {
                    while (!closed) {
                        val s = try { server.accept() } catch (_: IOException) { break }
                        thread(name = "primeste-wifi", isDaemon = true) { serveWifi(s) }
                    }
                }
                thread(name = "primeste-udp", isDaemon = true) { answerSearches(server.localPort) }
            }
            openBluetooth()
        }

        private fun listenTcp(): ServerSocket? {
            for (port in intArrayOf(PORT, 0)) {
                val s = ServerSocket()
                try { s.reuseAddress = true; s.bind(InetSocketAddress(port), 4); return s } catch (_: IOException) { runCatching { s.close() } }
            }
            return null
        }

        /** Adresele la care ne găsește calculatorul (fără datele mobile și VPN). */
        fun addresses(): List<String> = runCatching {
            NetworkInterface.getNetworkInterfaces().toList()
                .filter { it.isUp && !it.isLoopback && !it.isPointToPoint && !it.name.startsWith("rmnet") && !it.name.startsWith("tun") && !it.name.startsWith("dummy") && !it.name.startsWith("ccmni") }
                .sortedBy { if (it.name.startsWith("wlan")) 0 else 1 }
                .flatMap { it.inetAddresses.toList() }
                .filter { it is Inet4Address && it.isSiteLocalAddress }
                .mapNotNull { it.hostAddress }
                .map { ip -> tcp?.localPort?.takeIf { p -> p > 0 && p != PORT }?.let { p -> "$ip:$p" } ?: ip }
                .distinct()
        }.getOrDefault(emptyList())

        /** Calculatorul întreabă în toată rețeaua „cine așteaptă?”; răspundem doar cât e deschis ecranul. */
        private fun answerSearches(port: Int) {
            val s = try { DatagramSocket(null).apply { reuseAddress = true; broadcast = true; bind(InetSocketAddress(PORT)) } } catch (_: IOException) { return }
            udp = s
            if (closed) { s.close(); return }
            val me = JSONObject().put("id", computers.myId).put("name", name).toString().toByteArray()
            val buf = ByteArray(256)
            while (!closed) {
                val p = DatagramPacket(buf, buf.size)
                try {
                    s.receive(p)
                    if (p.length < 16 || String(buf, 0, 8, Charsets.US_ASCII) != "BOOKDL?1" || busy.get()) continue
                    val reply = "BOOKDL!1".toByteArray() + buf.copyOfRange(8, 16) + ByteBuffer.allocate(2).putShort(port.toShort()).array() + me
                    s.send(DatagramPacket(reply, reply.size, p.socketAddress))
                } catch (_: IOException) { if (s.isClosed) break else SystemClock.sleep(200) }
            }
        }

        @SuppressLint("MissingPermission")
        fun openBluetooth() {
            if (closed || bt != null || !canUseBluetooth(app)) return
            val adapter = bluetoothAdapter(app) ?: return
            val server = try {
                if (!adapter.isEnabled) return
                adapter.listenUsingInsecureRfcommWithServiceRecord("Book Downloader", SERVICE)
            } catch (_: IOException) { return } catch (_: SecurityException) { return }
            bt = server
            _state.update { it.copy(bluetooth = true) }
            thread(name = "primeste-bt", isDaemon = true) {
                while (!closed) {
                    val s = try { server.accept() } catch (_: IOException) { break }
                    thread(name = "primeste-bluetooth", isDaemon = true) { serveBluetooth(s) }
                }
                // Bluetooth a fost oprit din telefon: se poate porni din nou
                synchronized(PhoneReceiver) { if (bt === server) bt = null }
                if (!closed) _state.update { it.copy(bluetooth = false) }
            }
        }

        private fun serveWifi(s: Socket) {
            runCatching { s.tcpNoDelay = true; s.soTimeout = 30_000 }
            serve(s, s.getInputStream(), s.getOutputStream(), "Wi-Fi") { ms -> runCatching { s.soTimeout = ms } }
        }

        private fun serveBluetooth(s: BluetoothSocket) {
            serve(s, s.inputStream, s.outputStream, "Bluetooth") { }
        }

        private fun serve(socket: Closeable, input: InputStream, output: OutputStream, channel: String, timeout: (Int) -> Unit) {
            if (!busy.compareAndSet(false, true)) {
                runCatching {
                    output.write(SecureLink.frame(SecureLink.BYE, JSONObject().put("why", "ocupat").put("name", name).toString().toByteArray()))
                    output.flush()
                    SystemClock.sleep(300)
                }
                runCatching { socket.close() }
                return
            }
            current = socket
            canceled = false
            answer = null
            val link = SecureLink(input, output)
            var part: File? = null
            var talking = false
            try {
                link.handshake(computers, name)
                talking = true
                _state.update { it.copy(peer = link.peerName, channel = channel, count = link.files, total = link.total, got = 0, index = 0, file = "", message = "", error = false) }
                if (!link.known) confirm(link)
                val dir = File(app.cacheDir, "primite").apply { mkdirs() }
                if (link.total > 0 && dir.usableSpace < link.total + (32L shl 20)) throw TransferException("Nu e destul spațiu liber pe telefon.", "spatiu")
                link.say(SecureLink.READY)
                // omul de la calculator poate confirma mai târziu decât noi
                timeout(CONFIRM_MS.toInt())
                var got = 0L
                while (true) {
                    val (kind, body) = link.hear()
                    if (kind == SecureLink.FINISH) break
                    if (kind != SecureLink.START) throw TransferException(SecureLink.NOT_OURS)
                    // primul mesaj de după confirmare: și calculatorul a spus că e același cod
                    computers.remember(link.peerId, link.peerName, link.keepKey)
                    timeout(30_000)
                    val o = J.obj(String(body, Charsets.UTF_8)) ?: throw TransferException(SecureLink.NOT_OURS)
                    val fileName = FileNames.sanitize(o.optString("name"))
                    val size = o.optLong("size")
                    if (!AndroidMetadataReader.isSupportedName(fileName) && FileNames.ext(fileName) !in setOf("zip", "html", "htm", "md"))
                        throw TransferException("„$fileName” nu e o carte sau un articol, deci nu l-am primit.", "fișierul nu e o carte")
                    _state.update { it.copy(file = o.obj("meta").str("title").ifBlank { fileName }, index = o.optInt("i"), count = maxOf(o.optInt("n"), 1)) }
                    val f = File(dir, "primit-" + UUID.randomUUID().toString().take(8)).also { part = it }
                    val sha = MessageDigest.getInstance("SHA-256")
                    var n = 0L
                    var painted = 0L
                    f.outputStream().buffered(1 shl 17).use { out ->
                        while (true) {
                            if (canceled) throw TransferException("Primire oprită.", "oprit")
                            val (k, piece) = link.hear()
                            if (k == SecureLink.END) break
                            if (k != SecureLink.PIECE || n + piece.size > size) throw TransferException(SecureLink.NOT_OURS)
                            if (n == 0L) FileSafety.check(piece, piece.size, false)?.let { throw TransferException("„$fileName”: $it", "fișierul nu e o carte") }
                            out.write(piece); sha.update(piece)
                            n += piece.size; got += piece.size
                            val now = SystemClock.elapsedRealtime()
                            if (now - painted > 100) { painted = now; val g = got; _state.update { it.copy(got = g) } }
                        }
                    }
                    if (n != size) throw TransferException("„$fileName” a ajuns incomplet.")
                    val sum = TransferCrypto.hex(sha.digest())
                    val done = LibraryStore.addReceived(f, fileName, n, sum, o.obj("meta"), link.peerName)
                    part = null
                    _state.update { it.copy(got = got, received = listOf(done) + it.received) }
                    link.say(SecureLink.DONE)
                }
                val c = _state.value.count
                _state.update { it.copy(message = if (c == 1) "Primit de pe „${link.peerName}”." else "$c lucrări primite de pe „${link.peerName}”.", error = false) }
            } catch (e: Exception) {
                val stopped = canceled
                if (stopped || e is TransferException && e.why.isNotEmpty()) {
                    link.bye(if (stopped) "oprit" else (e as TransferException).why)
                    drain(input, channel, timeout)
                }
                val text = when {
                    stopped -> "Primire oprită."
                    e is TransferException -> e.message
                    // cineva doar a bătut la ușă (de ex. o scanare a rețelei)
                    !talking -> ""
                    else -> "Legătura cu „${link.peerName}” s-a întrerupt."
                }.orEmpty()
                _state.update { if (text.isEmpty()) it else it.copy(message = text, error = true) }
            } finally {
                part?.delete()
                runCatching { socket.close() }
                current = null
                _state.update { it.copy(peer = "", code = "", file = "", got = 0, total = 0) }
                busy.set(false)
            }
        }

        /** O închidere cu date necitite ar șterge pe drum chiar anunțul de oprire. */
        private fun drain(input: InputStream, channel: String, timeout: (Int) -> Unit) {
            if (channel != "Wi-Fi") { SystemClock.sleep(300); return }
            timeout(300)
            val b = ByteArray(65536)
            val until = SystemClock.elapsedRealtime() + 1500
            runCatching { while (SystemClock.elapsedRealtime() < until && input.read(b) > 0) { /* aruncăm */ } }
        }

        private fun confirm(link: SecureLink) {
            _state.update { it.copy(code = link.code) }
            val until = SystemClock.elapsedRealtime() + CONFIRM_MS
            while (answer == null) {
                if (closed || canceled) throw TransferException("Primire oprită.", "oprit")
                if (SystemClock.elapsedRealtime() > until) throw TransferException("Codul nu a fost confirmat la timp.", "refuzat")
                // calculatorul nu are ce spune acum decât că renunță
                if (link.available() > 0) { link.hear(); throw TransferException(SecureLink.NOT_OURS) }
                SystemClock.sleep(80)
            }
            _state.update { it.copy(code = "") }
            if (answer == false) throw TransferException("Ai refuzat primirea.", "refuzat")
        }

        fun cancelTransfer() {
            canceled = true
            // bucla de citire se trezește singură la următoarea bucată; dacă nu vine nimic, închidem noi
            val c = current ?: return
            thread(isDaemon = true) { SystemClock.sleep(2500); if (current === c) runCatching { c.close() } }
        }

        fun close() {
            closed = true
            runCatching { tcp?.close() }
            runCatching { udp?.close() }
            runCatching { bt?.close() }
            runCatching { current?.close() }
            runCatching { multicast?.release() }
            runCatching { wifi?.release() }
        }
    }
}
