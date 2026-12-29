using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace BookDownloader
{
    /// <summary>
    /// Un mic server în rețeaua de acasă, doar cât e deschisă fereastra: oricine scanează codul QR (Android, iPhone, alt calculator)
    /// vede fișierele alese și le descarcă din browser. Adresa conține un cod aleator de 16 caractere; restul primește 404.
    /// </summary>
    public sealed class ShareServer : IDisposable
    {
        readonly List<TransferFile> files;
        readonly TcpListener listener;
        readonly string token;
        volatile bool stopped;

        public int Port { get; private set; }
        /// <summary>(adresa celui care descarcă, numărul fișierului, octeți trimiși, mărimea) – din fire de fundal.</summary>
        public Action<string, int, long, long> Progress = (who, i, sent, size) => { };
        public Action<string> Opened = who => { };

        public ShareServer(List<TransferFile> files)
        {
            this.files = files;
            token = TransferCrypto.Hex(TransferCrypto.Random(8));
            try { listener = new TcpListener(IPAddress.Any, 47842); listener.Start(16); }
            catch (SocketException) { listener = new TcpListener(IPAddress.Any, 0); listener.Start(16); }
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var t = new Thread(Accept) { IsBackground = true, Name = "share-server" };
            t.Start();
        }

        public string Url(string ip) { return "http://" + ip + ":" + Port + "/" + token; }

        /// <summary>Adresele acestui calculator în rețelele de acasă, cea mai potrivită prima (cu router, nu mașini virtuale).</summary>
        public static List<KeyValuePair<string, string>> LocalAddresses()
        {
            var list = new List<KeyValuePair<int, KeyValuePair<string, string>>>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (!IsUp(ni) || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    var props = ni.GetIPProperties();
                    string about = (ni.Name + " " + ni.Description).ToLowerInvariant();
                    bool gateway = props.GatewayAddresses.Any(g => g.Address != null && g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                    bool isVirtual = new[] { "virtual", "vmware", "hyper-v", "vethernet", "docker", "wsl", "vpn", "tap-", "wireguard", "tailscale", "zerotier" }.Any(about.Contains) || about.StartsWith("br-", StringComparison.Ordinal) || about.StartsWith("veth", StringComparison.Ordinal);
                    foreach (var ua in props.UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        string ip = ua.Address.ToString();
                        if (ip.StartsWith("127.", StringComparison.Ordinal) || ip.StartsWith("169.254.", StringComparison.Ordinal)) continue;
                        int rank = (gateway ? 0 : 10) + (isVirtual ? 20 : 0) + (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? 0 : 1);
                        list.Add(new KeyValuePair<int, KeyValuePair<string, string>>(rank, new KeyValuePair<string, string>(ip, ni.Name)));
                    }
                }
            }
            catch { }
            if (list.Count == 0)
            {
                // Mono nu vede mereu plăcile de rețea: adresa pe care sistemul ar folosi-o spre exterior (nu se trimite nimic)
                try
                {
                    using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                    {
                        s.Connect(new IPEndPoint(IPAddress.Parse("192.0.2.1"), 9));
                        string ip = ((IPEndPoint)s.LocalEndPoint).Address.ToString();
                        if (!ip.StartsWith("127.", StringComparison.Ordinal) && ip != "0.0.0.0") list.Add(new KeyValuePair<int, KeyValuePair<string, string>>(0, new KeyValuePair<string, string>(ip, "rețea")));
                    }
                }
                catch { }
            }
            return list.OrderBy(x => x.Key).Select(x => x.Value).ToList();
        }

        /// <summary>Mono dă uneori starea „Unknown” pentru plăci care merg.</summary>
        public static bool IsUp(NetworkInterface ni)
        {
            return ni.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                (ni.OperationalStatus == OperationalStatus.Up || Platform.IsLinux && ni.OperationalStatus == OperationalStatus.Unknown);
        }

        void Accept()
        {
            while (!stopped)
            {
                TcpClient c;
                try { c = listener.AcceptTcpClient(); }
                catch { return; }
                var client = c;
                var t = new Thread(() => { try { using (client) Serve(client); } catch { } }) { IsBackground = true };
                t.Start();
            }
        }

        void Serve(TcpClient c)
        {
            c.ReceiveTimeout = 15000;
            c.SendTimeout = 60000;
            string who = ((IPEndPoint)c.Client.RemoteEndPoint).Address.ToString();
            using (var s = c.GetStream())
                while (!stopped)
                {
                    string head = ReadHead(s);
                    if (head == null) return;
                    var lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None);
                    var first = lines[0].Split(' ');
                    if (first.Length < 2 || (first[0] != "GET" && first[0] != "HEAD")) { Text(s, 405, "text/plain", "Doar GET.", false); return; }
                    bool headOnly = first[0] == "HEAD";
                    string path = first[1].Split('?')[0].Trim('/');
                    var seg = path.Split('/');
                    if (seg[0] != token) { Text(s, 404, "text/plain", "Nu există.", headOnly); return; }
                    int idx;
                    if (seg.Length == 1) { Opened(who); Text(s, 200, "text/html", Page(), headOnly); continue; }
                    if (!int.TryParse(seg[1], NumberStyles.None, CultureInfo.InvariantCulture, out idx) || idx < 0 || idx >= files.Count) { Text(s, 404, "text/plain", "Nu există.", headOnly); return; }
                    string range = lines.Skip(1).FirstOrDefault(l => l.StartsWith("Range:", StringComparison.OrdinalIgnoreCase));
                    SendFile(s, idx, range, headOnly, who);
                }
        }

        static string ReadHead(Stream s)
        {
            var b = new List<byte>();
            while (b.Count < 16384)
            {
                int x;
                try { x = s.ReadByte(); } catch { return null; }
                if (x < 0) return null;
                b.Add((byte)x);
                int n = b.Count;
                if (n >= 4 && b[n - 1] == 10 && b[n - 2] == 13 && b[n - 3] == 10 && b[n - 4] == 13) return Encoding.ASCII.GetString(b.ToArray());
            }
            return null;
        }

        static void Text(Stream s, int code, string type, string body, bool headOnly)
        {
            var data = Encoding.UTF8.GetBytes(body);
            var h = Encoding.ASCII.GetBytes("HTTP/1.1 " + code + (code == 200 ? " OK" : " Error") + "\r\nContent-Type: " + type + "; charset=utf-8\r\nContent-Length: " + data.Length +
                "\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\nConnection: " + (code == 200 ? "keep-alive" : "close") + "\r\n\r\n");
            s.Write(h, 0, h.Length);
            if (!headOnly) s.Write(data, 0, data.Length);
        }

        void SendFile(Stream s, int idx, string range, bool headOnly, string who)
        {
            var f = files[idx];
            using (var fs = new FileStream(f.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan))
            {
                long size = fs.Length, from = 0, to = size - 1;
                bool partial = false;
                if (range != null)
                {
                    var m = System.Text.RegularExpressions.Regex.Match(range, @"bytes=(\d*)-(\d*)\s*$");
                    long a, b;
                    if (m.Success)
                    {
                        bool ha = long.TryParse(m.Groups[1].Value, out a), hb = long.TryParse(m.Groups[2].Value, out b);
                        if (ha && a < size) { from = a; if (hb && b >= a) to = Math.Min(b, size - 1); partial = true; }
                        else if (!ha && hb && b > 0) { from = Math.Max(0, size - b); partial = true; }
                    }
                }
                long len = size == 0 ? 0 : to - from + 1;
                string h = (partial ? "HTTP/1.1 206 Partial Content\r\nContent-Range: bytes " + from + "-" + to + "/" + size + "\r\n" : "HTTP/1.1 200 OK\r\n") +
                    "Content-Type: " + ObexPush.Mime(f.Name) + "\r\nContent-Length: " + len + "\r\nAccept-Ranges: bytes\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\n" +
                    "Content-Disposition: attachment; filename=\"" + AsciiName(f.Name) + "\"; filename*=UTF-8''" + Uri.EscapeDataString(f.Name) + "\r\nConnection: keep-alive\r\n\r\n";
                var hb2 = Encoding.ASCII.GetBytes(h);
                s.Write(hb2, 0, hb2.Length);
                if (headOnly) return;
                fs.Position = from;
                var buf = new byte[1 << 16];
                long left = len;
                while (left > 0 && !stopped)
                {
                    int n = fs.Read(buf, 0, (int)Math.Min(buf.Length, left));
                    if (n <= 0) break;
                    s.Write(buf, 0, n);
                    left -= n;
                    Progress(who, idx, from + len - left, size);
                }
            }
        }

        static string AsciiName(string name)
        {
            var sb = new StringBuilder();
            foreach (char c in MetadataDetector.MetaTextRepair.SanitizeChars(name ?? "").Normalize(NormalizationForm.FormD))
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c >= 32 && c < 127 && c != '"' && c != '\\' ? c : '_');
            return sb.ToString();
        }

        string Page()
        {
            Func<string, string> esc = WebUtility.HtmlEncode;
            var sb = new StringBuilder();
            sb.Append("<!doctype html><html lang=\"ro\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>Book Downloader</title><style>" +
                ":root{color-scheme:light dark}body{font:17px/1.45 system-ui,sans-serif;margin:0;padding:24px 18px;max-width:640px;margin:auto}h1{font-size:21px;margin:0 0 4px}" +
                "p{margin:0 0 18px;opacity:.75;font-size:15px}.c{border:1px solid #8886;border-radius:14px;padding:16px;margin:0 0 14px}.t{font-weight:600;overflow-wrap:anywhere}.a{opacity:.75;font-size:15px;margin:2px 0 12px}" +
                "a{display:block;text-align:center;background:#1d5fd1;color:#fff;text-decoration:none;font-weight:600;padding:13px;border-radius:10px}</style></head><body><h1>")
              .Append(files.Count == 1 ? "Ai primit un fișier" : "Ai primit " + files.Count + " fișiere").Append("</h1><p>Apasă „Descarcă” cât timp fereastra cu codul QR e deschisă pe calculator.</p>");
            for (int i = 0; i < files.Count; i++)
            {
                var f = files[i];
                string title = MetadataDetector.JsonUtil.Str(f.Meta, "title"), authors = string.Join(", ", MetadataDetector.JsonUtil.Strs(f.Meta, "authors"));
                sb.Append("<div class=\"c\"><div class=\"t\">").Append(esc(title.Length > 0 ? title : f.Name)).Append("</div><div class=\"a\">")
                  .Append(esc((authors.Length > 0 ? authors + " · " : "") + Path.GetExtension(f.Name).TrimStart('.').ToUpperInvariant() + " · " + SizeText(f.Size)))
                  .Append("</div><a href=\"/").Append(token).Append("/").Append(i).Append("/").Append(Uri.EscapeDataString(f.Name)).Append("\">Descarcă</a></div>");
            }
            return sb.Append("</body></html>").ToString();
        }

        public static string SizeText(long n)
        {
            var ro = CultureInfo.GetCultureInfo("ro-RO");
            return n >= 1024 * 1024 ? (n / 1048576.0).ToString("0.0", ro) + " MB" : Math.Max(1, n / 1024) + " KB";
        }

        public void Dispose()
        {
            stopped = true;
            try { listener.Stop(); } catch { }
        }
    }
}
