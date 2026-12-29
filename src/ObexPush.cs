using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;

namespace BookDownloader
{
    /// <summary>
    /// Trimiterea standard de fișiere prin Bluetooth (OBEX Object Push), cea pe care o înțeleg telefoanele Android,
    /// calculatoarele și alte dispozitive fără nicio aplicație. Lucrează peste orice legătură deschisă (Stream).
    /// </summary>
    public sealed class ObexPush
    {
        readonly Stream s;
        int maxPacket = 1024;

        public Action<long, long> Progress = (sent, total) => { };

        public ObexPush(Stream s) { this.s = s; }

        /// <summary>Telefonul nu acceptă tipul acesta de fișier (de ex. .mobi, .azw3 sau .djvu pe Android).</summary>
        public sealed class UnsupportedType : Exception { }

        public void Connect()
        {
            // cerem pachete de până la 32 KB; celălalt spune cât poate primi
            var r = Exchange(new byte[] { 0x80, 0, 7, 0x10, 0, 0x7F, 0xFF });
            if (r.Code != 0xA0) throw new TransferException("Dispozitivul nu acceptă fișiere prin Bluetooth.");
            if (r.Body.Length >= 4) maxPacket = Math.Max(255, Math.Min(0x7FFF, (r.Body[2] << 8) | r.Body[3]));
        }

        public void Put(string path, string name, string mime, CancellationToken ct)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan))
                Put(fs, fs.Length, name, mime, ct);
        }

        public void Put(Stream data, long size, string name, string mime, CancellationToken ct)
        {
            // primul pachet: numele, mărimea și tipul; răspunsul vine abia după ce omul apasă „Accept” pe telefon
            var head = new MemoryStream();
            Header(head, 0xC3, new[] { (byte)(size >> 24), (byte)(size >> 16), (byte)(size >> 8), (byte)size }, false);
            Header(head, 0x01, Encoding.BigEndianUnicode.GetBytes(FitName(name, (maxPacket - 60) / 2) + "\0"), true);
            Header(head, 0x42, Encoding.ASCII.GetBytes(mime + "\0"), true);
            var r = Exchange(Packet(0x02, head.ToArray()));
            Check(r.Code, false);
            Progress(0, size);

            long sent = 0;
            var buf = new byte[maxPacket - 6];      // antetul pachetului (3) + antetul corpului (3)
            while (true)
            {
                if (ct.IsCancellationRequested) { try { Exchange(Packet(0xFF, new byte[0])); } catch { } ct.ThrowIfCancellationRequested(); }
                int n = Fill(data, buf);
                sent += n;
                bool last = sent >= size || n == 0;
                var body = new MemoryStream();
                Header(body, last ? (byte)0x49 : (byte)0x48, n == buf.Length ? buf : buf.Take(n).ToArray(), true);
                r = Exchange(Packet(last ? (byte)0x82 : (byte)0x02, body.ToArray()));
                Check(r.Code, last);
                Progress(sent, size);
                if (last) return;
            }
        }

        public void Disconnect() { try { Exchange(new byte[] { 0x81, 0, 3 }); } catch { } }

        static void Check(int code, bool last)
        {
            if (code == 0xA0 || (!last && code == 0x90)) return;
            switch (code & 0x7F)
            {
                case 0x4F: throw new UnsupportedType();                                                                    // Unsupported media type
                case 0x41: case 0x43: case 0x46: throw new TransferException("Primirea a fost refuzată pe celălalt dispozitiv.");
                case 0x4D: case 0x60: throw new TransferException("Celălalt dispozitiv nu are destul spațiu liber.");
                case 0x48: throw new TransferException("Nimeni nu a acceptat fișierul pe celălalt dispozitiv.");
                case 0x53: throw new TransferException("Celălalt dispozitiv e ocupat sau nu primește fișiere acum.");
                default: throw new TransferException("Celălalt dispozitiv nu a primit fișierul (cod OBEX 0x" + code.ToString("X2") + ").");
            }
        }

        static int Fill(Stream st, byte[] b)
        {
            int o = 0;
            while (o < b.Length)
            {
                int r = st.Read(b, o, b.Length - o);
                if (r <= 0) break;
                o += r;
            }
            return o;
        }

        static string FitName(string name, int max)
        {
            max = Math.Min(max, 120);
            if (name.Length <= max) return name;
            string ext = Path.GetExtension(name);
            return name.Substring(0, Math.Max(8, max - ext.Length)).TrimEnd(' ', '.', ',') + ext;
        }

        static void Header(Stream o, byte id, byte[] val, bool withLength)
        {
            o.WriteByte(id);
            if (withLength) { int n = val.Length + 3; o.WriteByte((byte)(n >> 8)); o.WriteByte((byte)n); }
            o.Write(val, 0, val.Length);
        }

        static byte[] Packet(byte op, byte[] headers)
        {
            int n = headers.Length + 3;
            var p = new byte[n];
            p[0] = op; p[1] = (byte)(n >> 8); p[2] = (byte)n;
            Buffer.BlockCopy(headers, 0, p, 3, headers.Length);
            return p;
        }

        struct Reply { public int Code; public byte[] Body; }

        Reply Exchange(byte[] packet)
        {
            s.Write(packet, 0, packet.Length);
            s.Flush();
            var h = new byte[3];
            if (Fill(s, h) < 3) throw new TransferException("Celălalt dispozitiv a închis legătura Bluetooth.");
            int len = ((h[1] << 8) | h[2]) - 3;
            var body = new byte[Math.Max(0, len)];
            if (len > 0 && Fill(s, body) < len) throw new TransferException("Celălalt dispozitiv a închis legătura Bluetooth.");
            return new Reply { Code = h[0], Body = body };
        }

        public static string Mime(string name)
        {
            switch ((Path.GetExtension(name) ?? "").ToLowerInvariant())
            {
                case ".pdf": return "application/pdf";
                case ".epub": return "application/epub+zip";
                case ".mobi": case ".azw": case ".azw3": case ".prc": return "application/x-mobipocket-ebook";
                case ".djvu": case ".djv": return "image/vnd.djvu";
                case ".fb2": return "application/x-fictionbook+xml";
                case ".txt": return "text/plain";
                case ".rtf": return "application/rtf";
                case ".html": case ".htm": return "text/html";
                case ".doc": return "application/msword";
                case ".docx": return "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
                case ".zip": return "application/zip";
                case ".cbz": return "application/vnd.comicbook+zip";
                default: return "application/octet-stream";
            }
        }

        /// <summary>Pune fișierul într-o arhivă .zip temporară (pentru dispozitivele care refuză tipul lui).</summary>
        public static string ZipTemp(string path, string name)
        {
            string dir = Path.Combine(Path.GetTempPath(), "BookDownloader-trimite-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(dir);
            string zip = Path.Combine(dir, Path.GetFileNameWithoutExtension(name) + ".zip");
            using (var o = File.Create(zip))
            using (var z = new ZipArchive(o, ZipArchiveMode.Create))
            using (var e = z.CreateEntry(name, CompressionLevel.Fastest).Open())
            using (var i = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                i.CopyTo(e);
            return zip;
        }

        /// <summary>Trimite toate fișierele pe rând; un tip refuzat pleacă a doua oară într-un .zip. Întoarce numele celor împachetate.</summary>
        public static List<string> SendAll(Stream stream, List<TransferFile> files, Action<string> status, Action<int, long, long> progress, CancellationToken ct)
        {
            var zipped = new List<string>();
            var o = new ObexPush(stream);
            o.Connect();
            long total = files.Sum(f => f.Size), before = 0;
            for (int i = 0; i < files.Count; i++)
            {
                var f = files[i];
                int idx = i;
                long baseSent = before;
                o.Progress = (sent, size) => { status("Trimit " + f.Name); progress(idx, baseSent + Math.Min(sent, f.Size), total); };
                status("Acceptă pe celălalt dispozitiv: " + f.Name);
                try { o.Put(f.Path, f.Name, Mime(f.Name), ct); }
                catch (UnsupportedType)
                {
                    if (f.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) throw new TransferException("Celălalt dispozitiv nu primește acest tip de fișier.");
                    string zip = ZipTemp(f.Path, f.Name);
                    try
                    {
                        status("Dispozitivul nu primește fișiere " + Path.GetExtension(f.Name) + " prin Bluetooth: îl trimit într-o arhivă .zip. Acceptă din nou.");
                        o.Put(zip, Path.GetFileName(zip), "application/zip", ct);
                        zipped.Add(f.Name);
                    }
                    catch (UnsupportedType) { throw new TransferException("Celălalt dispozitiv nu primește acest tip de fișier."); }
                    finally { try { Directory.Delete(Path.GetDirectoryName(zip), true); } catch { } }
                }
                before += f.Size;
            }
            o.Disconnect();
            return zipped;
        }
    }
}
