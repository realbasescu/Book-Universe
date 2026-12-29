using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using MetadataDetector;

namespace BookDownloader
{
    // Trimiterea către aplicația Book Downloader de pe telefon, prin Wi-Fi sau Bluetooth (ideea din Biblioteca Sitaru:
    // telefonul așteaptă, calculatorul îl caută și se leagă la el, deci paravanul Windows nu are ce bloca).
    // Aceleași reguli sunt în Android: Transfer.kt. O schimbare aici se face și acolo.

    /// <summary>Un fișier de trimis, cu datele lui din bibliotecă.</summary>
    public sealed class TransferFile
    {
        public string Path = "";
        public string Name = "";
        public long Size;
        public Dictionary<string, object> Meta = new Dictionary<string, object>();

        public static TransferFile From(string path, Dictionary<string, object> meta)
        {
            return new TransferFile { Path = path, Name = System.IO.Path.GetFileName(path), Size = new FileInfo(path).Length, Meta = meta ?? new Dictionary<string, object>() };
        }
    }

    /// <summary>Transferul s-a oprit dintr-un motiv pe care utilizatorul îl poate înțelege (mesaj în română).</summary>
    public sealed class TransferException : Exception
    {
        public bool ForgetPeer;
        public TransferException(string msg) : base(msg) { }
    }

    /// <summary>Telefoanele cu care ne-am împerecheat (nu mai cer codul) și identitatea acestui calculator.</summary>
    public sealed class TransferPeers
    {
        public sealed class Peer { public string Id = "", Name = "", Key = "", Host = "", Bluetooth = ""; }

        public string MyId = "";
        public readonly List<Peer> Items = new List<Peer>();
        readonly string file;

        public TransferPeers(string file)
        {
            this.file = file;
            try
            {
                if (File.Exists(file))
                {
                    var d = JsonUtil.ParseObj(File.ReadAllText(file, Encoding.UTF8));
                    MyId = JsonUtil.Str(d, "me");
                    foreach (var p in JsonUtil.Objs(d, "peers"))
                        Items.Add(new Peer { Id = JsonUtil.Str(p, "id"), Name = JsonUtil.Str(p, "name"), Key = JsonUtil.Str(p, "key"), Host = JsonUtil.Str(p, "host"), Bluetooth = JsonUtil.Str(p, "bt") });
                    Items.RemoveAll(p => p.Id.Length == 0);
                }
            }
            catch { }
            if (MyId.Length < 16) MyId = Guid.NewGuid().ToString("N");
        }

        public Peer Find(string id) { return Items.FirstOrDefault(p => p.Id == id); }

        public void Remember(string id, string name, string key, string host, string bt)
        {
            var p = Find(id);
            if (p == null) { p = new Peer { Id = id }; Items.Add(p); }
            p.Name = name; p.Key = key;
            if (!string.IsNullOrEmpty(host)) p.Host = host;
            if (!string.IsNullOrEmpty(bt)) p.Bluetooth = bt;
            Save();
        }

        public void Forget(string id) { if (Items.RemoveAll(p => p.Id == id) > 0) Save(); }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                var d = new Dictionary<string, object>
                {
                    { "me", MyId },
                    { "peers", Items.Select(p => (object)new Dictionary<string, object> { { "id", p.Id }, { "name", p.Name }, { "key", p.Key }, { "host", p.Host }, { "bt", p.Bluetooth } }).ToList() }
                };
                string tmp = file + ".tmp";
                File.WriteAllText(tmp, JsonUtil.Serialize(d), new UTF8Encoding(false));
                if (File.Exists(file)) File.Replace(tmp, file, null); else File.Move(tmp, file);
            }
            catch { }
        }
    }

    /// <summary>Primitivele criptografice ale legăturii (aceleași pe telefon).</summary>
    public static class TransferCrypto
    {
        // RFC 3526, grupul 14 (2048 biți), generatorul 2
        public static readonly BigInteger Prime = FromBytes(FromHex(
            "FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD129024E088A67CC74020BBEA63B139B22514A08798E3404DD" +
            "EF9519B3CD3A431B302B0A6DF25F14374FE1356D6D51C245E485B576625E7EC6F44C42E9A637ED6B0BFF5CB6F406B7ED" +
            "EE386BFB5A899FA5AE9F24117C4B1FE649286651ECE45B3DC2007CB8A163BF0598DA48361C55D39A69163FA8FD24CF5F" +
            "83655D23DCA3AD961C62F356208552BB9ED529077096966D670C354E4ABC9804F1746C08CA18217C32905E462E36CE3B" +
            "E39E772C180E86039B2783A2EC07A28FB5C55DF06F4C52C9DE2BCBF6955817183995497CEA956AE515D2261898FA0510" +
            "15728E5A8AACAA68FFFFFFFFFFFFFFFF"));

        public static byte[] Random(int n)
        {
            var b = new byte[n];
            using (var r = RandomNumberGenerator.Create()) r.GetBytes(b);
            return b;
        }

        public static BigInteger FromBytes(byte[] bigEndian)
        {
            var le = new byte[bigEndian.Length + 1];
            for (int i = 0; i < bigEndian.Length; i++) le[i] = bigEndian[bigEndian.Length - 1 - i];
            return new BigInteger(le);
        }

        public static byte[] ToBytes(BigInteger v, int len)
        {
            var le = v.ToByteArray();
            var b = new byte[len];
            for (int i = 0; i < len && i < le.Length; i++) b[len - 1 - i] = le[i];
            return b;
        }

        public static string Hex(byte[] b) { return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant(); }

        public static byte[] FromHex(string s)
        {
            if (s == null || s.Length % 2 != 0) throw new TransferException("Mesaj de neînțeles de la celălalt dispozitiv.");
            var b = new byte[s.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = byte.Parse(s.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return b;
        }

        public static byte[] Sha(params byte[][] parts) { using (var h = SHA256.Create()) return h.ComputeHash(Join(parts)); }
        public static byte[] Mac(byte[] key, params byte[][] parts) { using (var h = new HMACSHA256(key)) return h.ComputeHash(Join(parts)); }

        public static byte[] Join(params byte[][] parts)
        {
            var b = new byte[parts.Sum(p => p.Length)];
            int o = 0;
            foreach (var p in parts) { Buffer.BlockCopy(p, 0, b, o, p.Length); o += p.Length; }
            return b;
        }

        public static byte[] U32(int v) { return new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v }; }
        public static byte[] U64(long v) { return Join(U32((int)(v >> 32)), U32((int)v)); }
        public static byte[] Ascii(string s) { return Encoding.ASCII.GetBytes(s); }

        public static bool Same(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            int d = 0;
            for (int i = 0; i < a.Length; i++) d |= a[i] ^ b[i];
            return d == 0;
        }
    }

    /// <summary>
    /// Legătura criptată: Diffie-Hellman cu angajament (un al treilea nu poate alege numere care să dea același cod),
    /// cod de 4 cifre la prima împerechere, apoi AES-256-CTR + HMAC-SHA256 pe fiecare mesaj, cu număr de ordine.
    /// </summary>
    public sealed class SecureLink : IDisposable
    {
        public const byte HELLO = 1, ANSWER = 2, NUMBER = 3, READY = 4, START = 5, PIECE = 6, END = 7, FINISH = 8, DONE = 9, BYE = 10;
        public const int MaxFrame = 1024 * 1024;
        public const int PieceSize = 64 * 1024;

        readonly Stream s;
        readonly bool sender;
        byte[] macOut, macIn;
        ICryptoTransform aesOut, aesIn;
        long seqOut, seqIn;

        public string PeerId = "", PeerName = "", Code = "", KeepKey = "";
        public bool Known;

        public SecureLink(Stream s, bool sender) { this.s = s; this.sender = sender; }

        void WriteRaw(byte kind, byte[] body)
        {
            // un singur Write: prin Bluetooth fiecare scriere mică înseamnă un pachet
            var b = TransferCrypto.Join(new[] { kind }, TransferCrypto.U32(body.Length), body);
            s.Write(b, 0, b.Length);
            s.Flush();
        }

        byte[] ReadExact(int n)
        {
            var b = new byte[n];
            int o = 0;
            while (o < n)
            {
                int r = s.Read(b, o, n - o);
                if (r <= 0) throw new IOException("Legătura s-a întrerupt.");
                o += r;
            }
            return b;
        }

        KeyValuePair<byte, byte[]> ReadRaw()
        {
            var h = ReadExact(5);
            int len = (h[1] << 24) | (h[2] << 16) | (h[3] << 8) | h[4];
            if (len < 0 || len > MaxFrame) throw new TransferException("Mesaj de neînțeles de la celălalt dispozitiv.");
            return new KeyValuePair<byte, byte[]>(h[0], ReadExact(len));
        }

        Dictionary<string, object> ReadPlain(byte kind, out byte[] raw)
        {
            var f = ReadRaw();
            raw = f.Value;
            var d = JsonUtil.ParseObj(Encoding.UTF8.GetString(raw)) ?? new Dictionary<string, object>();
            if (f.Key == BYE) throw new TransferException(ByeText(JsonUtil.Str(d, "why"), JsonUtil.Str(d, "name")));
            if (f.Key != kind) throw new TransferException("Celălalt dispozitiv nu răspunde ca Book Downloader.");
            return d;
        }

        static string ByeText(string why, string name)
        {
            string who = string.IsNullOrEmpty(name) ? "Telefonul" : "„" + name + "”";
            switch (why)
            {
                case "refuzat": return who + " a refuzat primirea.";
                case "oprit": return who + " a oprit primirea.";
                case "spatiu": return who + " nu are destul spațiu liber.";
                case "ocupat": return who + " primește deja de la altcineva.";
                case "versiune": return "Aplicația de pe telefon are altă versiune. Actualizeaz-o și încearcă din nou.";
                default: return who + " a oprit transferul" + (string.IsNullOrEmpty(why) ? "." : " (" + why + ").");
            }
        }

        /// <summary>Înțelegerea cheilor. knownKey(id) dă cheia reținută pentru un dispozitiv cunoscut sau „”.</summary>
        public void Handshake(string myId, string myName, int files, long total, Func<string, string> knownKey)
        {
            var secret = TransferCrypto.FromBytes(TransferCrypto.Random(32));
            var mine = TransferCrypto.ToBytes(BigInteger.ModPow(2, secret, TransferCrypto.Prime), 256);
            var salt = TransferCrypto.Random(16);
            byte[] hello, answer, number, theirs;
            string old;
            if (sender)
            {
                hello = Json("app", "bookdl", "v", 1, "id", myId, "name", myName, "print", TransferCrypto.Hex(TransferCrypto.Sha(mine, salt)), "files", files, "total", total);
                WriteRaw(HELLO, hello);
                var a = ReadPlain(ANSWER, out answer);
                TakePeer(a);
                theirs = TransferCrypto.FromHex(JsonUtil.Str(a, "number"));
                old = knownKey(PeerId) ?? "";
                bool theyKnow = Bool(a, "known");
                Known = theyKnow && old.Length == 64;
                number = Json("number", TransferCrypto.Hex(mine), "salt", TransferCrypto.Hex(salt), "known", Known);
                WriteRaw(NUMBER, number);
            }
            else
            {
                var h = ReadPlain(HELLO, out hello);
                TakePeer(h);
                old = knownKey(PeerId) ?? "";
                answer = Json("app", "bookdl", "v", 1, "id", myId, "name", myName, "number", TransferCrypto.Hex(mine), "known", old.Length == 64);
                WriteRaw(ANSWER, answer);
                var n = ReadPlain(NUMBER, out number);
                theirs = TransferCrypto.FromHex(JsonUtil.Str(n, "number"));
                if (!TransferCrypto.Same(TransferCrypto.FromHex(JsonUtil.Str(h, "print")), TransferCrypto.Sha(theirs, TransferCrypto.FromHex(JsonUtil.Str(n, "salt")))))
                    throw new TransferException("Legătura nu e sigură (numerele nu se potrivesc). Încearcă din nou.");
                Known = Bool(n, "known") && old.Length == 64;
            }
            var g = TransferCrypto.FromBytes(theirs);
            if (g <= BigInteger.One || g >= TransferCrypto.Prime - BigInteger.One) throw new TransferException("Legătura nu e sigură. Încearcă din nou.");
            var shared = TransferCrypto.ToBytes(BigInteger.ModPow(g, secret, TransferCrypto.Prime), 256);
            var said = TransferCrypto.Sha(TransferCrypto.U32(hello.Length), hello, TransferCrypto.U32(answer.Length), answer, TransferCrypto.U32(number.Length), number);
            var seed = TransferCrypto.Sha(TransferCrypto.Ascii("bookdl-1"), shared);
            var root = TransferCrypto.Mac(seed, said, Known ? TransferCrypto.FromHex(old) : new byte[0]);
            Func<string, byte[]> derive = label => TransferCrypto.Mac(root, TransferCrypto.Ascii(label));
            var encS = derive("sender enc"); var macS = derive("sender mac"); var encR = derive("receiver enc"); var macR = derive("receiver mac");
            macOut = sender ? macS : macR; macIn = sender ? macR : macS;
            aesOut = NewAes(sender ? encS : encR); aesIn = NewAes(sender ? encR : encS);
            // cheia se stabilește o singură dată, la împerechere: dacă s-ar schimba la fiecare transfer, o întrerupere ar lăsa cele două părți cu chei diferite
            KeepKey = Known ? old : TransferCrypto.Hex(derive("remember"));
            var c = derive("code");
            ulong v = 0;
            for (int i = 0; i < 8; i++) v = (v << 8) | c[i];
            Code = (v % 10000).ToString("0000", CultureInfo.InvariantCulture);
        }

        void TakePeer(Dictionary<string, object> d)
        {
            if (JsonUtil.Str(d, "app") != "bookdl") throw new TransferException("Celălalt dispozitiv nu răspunde ca Book Downloader.");
            if (JsonUtil.Int(d, "v") != 1) throw new TransferException(ByeText("versiune", ""));
            PeerId = JsonUtil.Str(d, "id");
            PeerName = JsonUtil.Str(d, "name");
            if (PeerName.Length > 60) PeerName = PeerName.Substring(0, 60);
            if (PeerName.Length == 0) PeerName = "Telefon";
        }

        static bool Bool(Dictionary<string, object> d, string k) { object o; return d.TryGetValue(k, out o) && o is bool && (bool)o; }

        public static byte[] Json(params object[] kv)
        {
            var d = new Dictionary<string, object>();
            for (int i = 0; i + 1 < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1];
            return Encoding.UTF8.GetBytes(JsonUtil.Serialize(d));
        }

        static ICryptoTransform NewAes(byte[] key)
        {
            using (var aes = new AesCryptoServiceProvider { Mode = CipherMode.ECB, Padding = PaddingMode.None, KeySize = 256, Key = key })
                return aes.CreateEncryptor();
        }

        /// <summary>AES-CTR: blocul de contor = numărul mesajului (8 octeți) + numărul blocului (8 octeți).</summary>
        static void Ctr(ICryptoTransform aes, long seq, byte[] src, int srcOff, byte[] dst, int dstOff, int len)
        {
            if (len == 0) return;
            int blocks = (len + 15) / 16;
            var ctr = new byte[blocks * 16];
            for (int b = 0; b < blocks; b++)
            {
                int o = b * 16;
                for (int i = 0; i < 8; i++) ctr[o + i] = (byte)(seq >> (56 - 8 * i));
                ctr[o + 12] = (byte)(b >> 24); ctr[o + 13] = (byte)(b >> 16); ctr[o + 14] = (byte)(b >> 8); ctr[o + 15] = (byte)b;
            }
            var pad = new byte[ctr.Length];
            aes.TransformBlock(ctr, 0, ctr.Length, pad, 0);
            for (int i = 0; i < len; i++) dst[dstOff + i] = (byte)(src[srcOff + i] ^ pad[i]);
        }

        public void Say(byte kind, byte[] body) { Say(kind, body, body.Length); }

        public void Say(byte kind, byte[] body, int len)
        {
            var enc = new byte[len + 32];
            Ctr(aesOut, seqOut, body, 0, enc, 0, len);
            byte[] mac;
            using (var h = new HMACSHA256(macOut))
            {
                var head = TransferCrypto.Join(new[] { kind }, TransferCrypto.U64(seqOut));
                h.TransformBlock(head, 0, head.Length, head, 0);
                h.TransformFinalBlock(enc, 0, len);
                mac = h.Hash;
            }
            Buffer.BlockCopy(mac, 0, enc, len, 32);
            seqOut++;
            WriteRaw(kind, enc);
        }

        public KeyValuePair<byte, byte[]> Hear()
        {
            var f = ReadRaw();
            int len = f.Value.Length - 32;
            if (len < 0)
            {
                if (f.Key == BYE) throw new TransferException(ByeText("", PeerName));
                throw new TransferException("Mesaj de neînțeles de la celălalt dispozitiv.");
            }
            byte[] mac;
            using (var h = new HMACSHA256(macIn))
            {
                var head = TransferCrypto.Join(new[] { f.Key }, TransferCrypto.U64(seqIn));
                h.TransformBlock(head, 0, head.Length, head, 0);
                h.TransformFinalBlock(f.Value, 0, len);
                mac = h.Hash;
            }
            var got = new byte[32];
            Buffer.BlockCopy(f.Value, len, got, 0, 32);
            // cheile nu se potrivesc: aplicația a fost reinstalată pe unul din dispozitive
            if (!TransferCrypto.Same(mac, got)) throw new TransferException(seqIn == 0 && Known ? "Cheia reținută nu mai e bună. Încearcă din nou, cu codul de confirmare." : "Datele au fost schimbate pe drum. Încearcă din nou.") { ForgetPeer = Known && seqIn == 0 };
            var plain = new byte[len];
            Ctr(aesIn, seqIn, f.Value, 0, plain, 0, len);
            seqIn++;
            if (f.Key == BYE)
            {
                var d = JsonUtil.ParseObj(Encoding.UTF8.GetString(plain));
                throw new TransferException(ByeText(JsonUtil.Str(d, "why"), PeerName));
            }
            return new KeyValuePair<byte, byte[]>(f.Key, plain);
        }

        public Dictionary<string, object> Expect(byte kind)
        {
            var f = Hear();
            if (f.Key != kind) throw new TransferException("Celălalt dispozitiv nu răspunde ca Book Downloader.");
            return f.Value.Length == 0 ? new Dictionary<string, object>() : JsonUtil.ParseObj(Encoding.UTF8.GetString(f.Value)) ?? new Dictionary<string, object>();
        }

        /// <summary>Anunță oprirea și golește ce mai vine: o închidere cu date necitite ar șterge pe drum chiar anunțul.</summary>
        public void Bye(string why)
        {
            try
            {
                Say(BYE, Json("why", why));
                if (!s.CanTimeout) { Thread.Sleep(300); return; }
                s.ReadTimeout = 300;
                var b = new byte[65536];
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 1500 && s.Read(b, 0, b.Length) > 0) { }
            }
            catch { }
        }

        /// <summary>În timpul trimiterii celălalt nu are nimic de spus decât că se oprește.</summary>
        public void CheckBye()
        {
            var n = s as NetworkStream;
            if (n != null && n.DataAvailable) Hear();
        }

        public void Dispose()
        {
            if (aesOut != null) aesOut.Dispose();
            if (aesIn != null) aesIn.Dispose();
            try { s.Dispose(); } catch { }
        }
    }

    /// <summary>Un telefon găsit, gata de primire.</summary>
    public sealed class FoundPhone
    {
        public string Id = "", Name = "", Channel = "Wi-Fi", Host = "", Bluetooth = "";
        public int Port;
        public Stream Ready;                 // Bluetooth: legătura e deja deschisă
        public override string ToString() { return Name + " (" + Channel + ")"; }
    }

    /// <summary>Caută telefoanele care așteaptă (ecranul „Primește” din aplicație).</summary>
    public static class PhoneFinder
    {
        public const int Port = 47841;
        static readonly byte[] Ask = Encoding.ASCII.GetBytes("BOOKDL?1"), Here = Encoding.ASCII.GetBytes("BOOKDL!1");

        public static List<IPAddress> Broadcasts()
        {
            var list = new List<IPAddress> { IPAddress.Broadcast };
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (!ShareServer.IsUp(ni)) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask == null) continue;
                        byte[] ip = ua.Address.GetAddressBytes(), mask = ua.IPv4Mask.GetAddressBytes();
                        if (mask.All(b => b == 0)) continue;
                        var bc = new byte[4];
                        for (int i = 0; i < 4; i++) bc[i] = (byte)(ip[i] | (byte)~mask[i]);
                        var a = new IPAddress(bc);
                        if (!list.Contains(a)) list.Add(a);
                    }
                }
            }
            catch { }
            return list;
        }

        /// <summary>Strigă în rețea și anunță fiecare telefon care răspunde, o singură dată. Se oprește la anulare.</summary>
        public static void SearchWifi(IEnumerable<string> knownHosts, Action<FoundPhone> found, CancellationToken ct)
        {
            var hosts = (knownHosts ?? new string[0]).Where(h => !string.IsNullOrEmpty(h)).Distinct().ToList();
            var nonce = TransferCrypto.Random(8);
            var msg = TransferCrypto.Join(Ask, nonce, new byte[2]);
            var seen = new HashSet<string>();
            using (var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0)))
            {
                udp.EnableBroadcast = true;
                // Windows: un „port închis” de la un calculator din rețea ar strica primirea următoare
                if (!Platform.IsLinux) try { udp.Client.IOControl(unchecked((int)0x9800000C), new byte[] { 0 }, null); } catch { }
                udp.Client.ReceiveTimeout = 200;
                long next = 0;
                var sw = Stopwatch.StartNew();
                while (!ct.IsCancellationRequested)
                {
                    if (sw.ElapsedMilliseconds >= next)
                    {
                        next = sw.ElapsedMilliseconds + 400;
                        foreach (var a in Broadcasts()) try { udp.Send(msg, msg.Length, new IPEndPoint(a, Port)); } catch { }
                        foreach (var h in hosts)
                        {
                            IPAddress ip;
                            if (IPAddress.TryParse(h, out ip)) try { udp.Send(msg, msg.Length, new IPEndPoint(ip, Port)); } catch { }
                        }
                    }
                    try
                    {
                        var from = new IPEndPoint(IPAddress.Any, 0);
                        var r = udp.Receive(ref from);
                        if (r.Length < 18 || !r.Take(8).SequenceEqual(Here) || !r.Skip(8).Take(8).SequenceEqual(nonce)) continue;
                        var d = JsonUtil.ParseObj(Encoding.UTF8.GetString(r, 18, r.Length - 18)) ?? new Dictionary<string, object>();
                        var p = new FoundPhone { Id = JsonUtil.Str(d, "id"), Name = JsonUtil.Str(d, "name"), Host = from.Address.ToString(), Port = (r[16] << 8) | r[17] };
                        if (p.Name.Length == 0) p.Name = p.Host;
                        if (p.Port > 0 && seen.Add(p.Id + "|" + p.Host)) found(p);
                    }
                    catch (SocketException) { }
                    catch (ObjectDisposedException) { return; }
                }
            }
        }

        public static Stream Connect(string host, int port, int timeoutMs)
        {
            var tcp = new TcpClient();
            try
            {
                var ar = tcp.BeginConnect(host, port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) throw new TransferException("Telefonul nu răspunde la adresa " + host + ".");
                tcp.EndConnect(ar);
                tcp.NoDelay = true;
                tcp.SendTimeout = 60000;
                tcp.ReceiveTimeout = 180000;   // telefonul așteaptă un om care confirmă codul
                return tcp.GetStream();
            }
            catch (SocketException) { tcp.Close(); throw new TransferException("Telefonul nu răspunde la adresa " + host + "."); }
            catch { tcp.Close(); throw; }
        }
    }

    /// <summary>Trimite fișierele printr-o legătură deschisă.</summary>
    public sealed class PhoneSender
    {
        public Func<string, string, bool> ConfirmCode;     // (numele telefonului, codul) → utilizatorul spune că e același cod
        public Action<string> Status = s => { };
        public Action<int, long, long> Progress = (i, sent, total) => { };   // fișierul curent, octeți trimiși din total

        /// <summary>Întoarce numele telefonului. ct închide legătura.</summary>
        public string Send(Stream stream, FoundPhone phone, List<TransferFile> files, TransferPeers peers, string myName, CancellationToken ct)
        {
            using (var link = new SecureLink(stream, true))
            using (ct.Register(() => { try { stream.Dispose(); } catch { } }))
            {
                try
                {
                    Status("Mă leg la " + phone.Name + "…");
                    long total = files.Sum(f => f.Size);
                    link.Handshake(peers.MyId, myName, files.Count, total, id => { var p = peers.Find(id); return p == null ? "" : p.Key; });
                    if (!link.Known)
                    {
                        // ambele ecrane arată codul; se continuă doar dacă omul spune că e același
                        if (ConfirmCode != null && !ConfirmCode(link.PeerName, link.Code)) { link.Bye("oprit"); throw new OperationCanceledException(); }
                        Status("Confirmă și pe telefon („" + link.PeerName + "”)…");
                    }
                    link.Expect(SecureLink.READY);
                    peers.Remember(link.PeerId, link.PeerName, link.KeepKey, phone.Host, phone.Bluetooth);

                    long sent = 0;
                    var buf = new byte[SecureLink.PieceSize];
                    for (int i = 0; i < files.Count; i++)
                    {
                        var f = files[i];
                        using (var fs = new FileStream(f.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan))
                        {
                            long size = fs.Length, left = size;
                            link.Say(SecureLink.START, SecureLink.Json("i", i, "n", files.Count, "name", f.Name, "size", size, "meta", f.Meta));
                            Progress(i, sent, total);
                            while (left > 0)
                            {
                                int n = fs.Read(buf, 0, (int)Math.Min(buf.Length, left));
                                if (n <= 0) throw new TransferException("Fișierul s-a schimbat în timpul trimiterii: " + f.Name);
                                link.CheckBye();
                                link.Say(SecureLink.PIECE, buf, n);
                                left -= n; sent += n;
                                Progress(i, sent, Math.Max(total, sent));
                            }
                        }
                        link.Say(SecureLink.END, new byte[0]);
                        link.Expect(SecureLink.DONE);      // telefonul a salvat fișierul în bibliotecă
                    }
                    link.Say(SecureLink.FINISH, new byte[0]);
                    return link.PeerName;
                }
                catch (TransferException ex)
                {
                    if (ex.ForgetPeer) peers.Forget(link.PeerId);
                    throw;
                }
                catch (Exception ex)
                {
                    if (ct.IsCancellationRequested) throw new OperationCanceledException();
                    if (ex is OperationCanceledException) throw;
                    // telefonul a oprit: motivul lui e poate deja primit
                    string why = null;
                    try { link.Hear(); } catch (TransferException te) { why = te.Message; } catch { }
                    if (why != null) throw new TransferException(why);
                    if (ex is IOException || ex is SocketException || ex is ObjectDisposedException)
                        throw new TransferException("Legătura cu telefonul s-a întrerupt. Verifică dacă ecranul „Primește” e încă deschis.");
                    throw;
                }
            }
        }
    }
}
