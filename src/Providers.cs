using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace BookDownloader
{
    /// <summary>Ce a învățat aplicația despre un server de fișiere (provider).</summary>
    public class ProviderStat
    {
        public string Host;
        public double Speed;            // viteza medie (medie exponențială), octeți/secundă; 0 = necunoscută
        public double BestSpeed;
        public int Ok, Fail;
        public long Bytes;
        public DateTime LastOk = DateTime.MinValue, LastFail = DateTime.MinValue;
        public string LastError = "";

        public double SuccessRate { get { return (Ok + 1.0) / (Ok + Fail + 2.0); } }
    }

    /// <summary>
    /// Memoria vitezelor de descărcare. Fiecare transfer actualizează viteza medie a serverului care a
    /// trimis efectiv fișierul (după redirecționări); linkurile se încearcă apoi în ordinea scorului:
    /// viteză × rata de reușită, cu penalizare pentru eșecurile recente. Se salvează în
    /// %APPDATA%\BookDownloader\providers.tsv.
    /// </summary>
    public static class ProviderStats
    {
        const double Alpha = 0.35;                  // cât contează ultima măsurătoare în medie
        const double UnknownPrior = 400 * 1024;     // presupunerea pentru un server nou: ~400 KB/s
        static readonly object sync = new object();
        static readonly Dictionary<string, ProviderStat> map = new Dictionary<string, ProviderStat>(StringComparer.OrdinalIgnoreCase);
        // linkul de pe oglindă (ex. libgen.la) → serverul care livrează de fapt (ex. cdn2.booksdl.lc)
        static readonly Dictionary<string, string> aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static DateTime lastSave = DateTime.MinValue;
        static bool loaded, dirty;

        static string FilePath { get { return Path.Combine(AppSettings.Dir, "providers.tsv"); } }

        public static event Action Updated;

        static ProviderStat Get(string host)
        {
            ProviderStat s;
            if (!map.TryGetValue(host, out s)) { s = new ProviderStat { Host = host }; map[host] = s; }
            return s;
        }

        public static void Load()
        {
            lock (sync)
            {
                if (loaded) return;
                loaded = true;
                try
                {
                    if (!File.Exists(FilePath)) return;
                    foreach (var line in File.ReadAllLines(FilePath, Encoding.UTF8))
                    {
                        if (line.StartsWith("#")) continue;
                        var p = line.Split('\t');
                        if (p.Length >= 2 && p[0] == "alias") { aliases[p[1]] = p.Length > 2 ? p[2] : ""; continue; }
                        if (p.Length < 9) continue;
                        var s = Get(p[0]);
                        s.Speed = D(p[1]); s.BestSpeed = D(p[2]);
                        int.TryParse(p[3], out s.Ok); int.TryParse(p[4], out s.Fail);
                        long.TryParse(p[5], out s.Bytes);
                        s.LastOk = T(p[6]); s.LastFail = T(p[7]);
                        s.LastError = p[8];
                    }
                }
                catch { }
            }
        }

        static double D(string s) { double v; return double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out v) ? v : 0; }
        static DateTime T(string s) { long t; return long.TryParse(s, out t) && t > 0 ? new DateTime(t, DateTimeKind.Utc).ToLocalTime() : DateTime.MinValue; }
        static string T(DateTime d) { return d == DateTime.MinValue ? "0" : d.ToUniversalTime().Ticks.ToString(); }

        public static void Save(bool force)
        {
            string text;
            lock (sync)
            {
                if (!dirty || (!force && (DateTime.Now - lastSave).TotalSeconds < 10)) return;
                var sb = new StringBuilder();
                sb.AppendLine("# host\tviteza\tviteza_max\treusite\tesecuri\toctet\tultima_reusita\tultimul_esec\tultima_eroare");
                foreach (var s in map.Values)
                    sb.Append(s.Host).Append('\t').Append(s.Speed.ToString("0", CultureInfo.InvariantCulture)).Append('\t')
                      .Append(s.BestSpeed.ToString("0", CultureInfo.InvariantCulture)).Append('\t').Append(s.Ok).Append('\t')
                      .Append(s.Fail).Append('\t').Append(s.Bytes).Append('\t').Append(T(s.LastOk)).Append('\t')
                      .Append(T(s.LastFail)).Append('\t').Append((s.LastError ?? "").Replace('\t', ' ').Replace('\n', ' ')).AppendLine();
                foreach (var a in aliases) sb.Append("alias\t").Append(a.Key).Append('\t').Append(a.Value).AppendLine();
                text = sb.ToString();
                dirty = false;
                lastSave = DateTime.Now;
            }
            try
            {
                Directory.CreateDirectory(AppSettings.Dir);
                File.WriteAllText(FilePath, text, Encoding.UTF8);
            }
            catch { }
        }

        static void Changed()
        {
            dirty = true;
            Save(false);
            var h = Updated;
            if (h != null) try { h(); } catch { }
        }

        /// <summary>Linkul de pe hostul „from” a fost servit de „to” (după redirecționări).</summary>
        public static void RecordAlias(string from, string to)
        {
            if (string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to) || string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) return;
            lock (sync)
            {
                string old;
                if (aliases.TryGetValue(from, out old) && old == to) return;
                aliases[from] = to;
                dirty = true;
            }
            Save(false);
        }

        /// <summary>Măsurătoare de viteză. Se ia în calcul doar dacă transferul a fost destul de lung ca să fie relevant.</summary>
        public static void RecordSpeed(string host, long bytes, double seconds)
        {
            if (string.IsNullOrEmpty(host) || seconds < 1.5 || bytes < 128 * 1024) return;
            double v = bytes / seconds;
            lock (sync)
            {
                var s = Get(host);
                s.Speed = s.Speed <= 0 ? v : s.Speed * (1 - Alpha) + v * Alpha;
                if (v > s.BestSpeed) s.BestSpeed = v;
                s.Bytes += bytes;
            }
            Changed();
        }

        public static void RecordSuccess(string host)
        {
            if (string.IsNullOrEmpty(host)) return;
            lock (sync) { var s = Get(host); s.Ok++; s.LastOk = DateTime.Now; }
            Changed();
        }

        public static void RecordFailure(string host, string reason)
        {
            if (string.IsNullOrEmpty(host)) return;
            lock (sync) { var s = Get(host); s.Fail++; s.LastFail = DateTime.Now; s.LastError = reason ?? ""; }
            Changed();
        }

        static string Resolve(string host)
        {
            string a;
            return aliases.TryGetValue(host, out a) && !string.IsNullOrEmpty(a) ? a : host;
        }

        public static string ResolveHost(string host)
        {
            lock (sync) return Resolve(host);
        }

        /// <summary>Viteza estimată pentru un host (octeți/s); serverele necunoscute primesc o valoare medie, ca să fie și ele încercate.</summary>
        public static double ExpectedSpeed(string host)
        {
            lock (sync)
            {
                ProviderStat s;
                if (map.TryGetValue(Resolve(host), out s) && s.Speed > 0) return s.Speed;
                var known = map.Values.Where(x => x.Speed > 0).Select(x => x.Speed).OrderBy(x => x).ToList();
                return known.Count == 0 ? UnknownPrior : Math.Max(UnknownPrior / 2, known[known.Count / 2]);
            }
        }

        public static double Score(string host)
        {
            double speed = ExpectedSpeed(host);
            lock (sync)
            {
                ProviderStat s;
                if (!map.TryGetValue(Resolve(host), out s)) return speed * 0.5;   // necunoscut: rată de reușită 50%
                double score = speed * s.SuccessRate;
                double minutes = (DateTime.Now - s.LastFail).TotalMinutes;
                if (s.LastFail > s.LastOk && minutes < 30) score *= 0.15 + 0.85 * (minutes / 30.0);  // a picat de curând
                return score;
            }
        }

        /// <summary>Ordonează linkurile: cel mai bun provider primul. Ordinea inițială decide la egalitate.</summary>
        public static List<string> Order(IEnumerable<string> urls)
        {
            return urls.Select((u, i) => new { u, i, s = Score(Http.HostOf(u)) })
                       .OrderByDescending(x => x.s).ThenBy(x => x.i).Select(x => x.u).ToList();
        }

        public static List<ProviderStat> Snapshot()
        {
            lock (sync)
            {
                return map.Values.Select(s => new ProviderStat
                {
                    Host = s.Host, Speed = s.Speed, BestSpeed = s.BestSpeed, Ok = s.Ok, Fail = s.Fail, Bytes = s.Bytes,
                    LastOk = s.LastOk, LastFail = s.LastFail, LastError = s.LastError
                }).OrderByDescending(s => Score(s.Host)).ToList();
            }
        }

        public static List<KeyValuePair<string, string>> Aliases()
        {
            lock (sync) return aliases.ToList();
        }

        public static void Reset()
        {
            lock (sync) { map.Clear(); aliases.Clear(); dirty = true; }
            Save(true);
            var h = Updated;
            if (h != null) try { h(); } catch { }
        }

        public static string FormatSpeed(double bps)
        {
            if (bps <= 0) return "—";
            if (bps < 1024 * 1024) return (bps / 1024).ToString("0") + " KB/s";
            return (bps / 1048576).ToString("0.0") + " MB/s";
        }
    }
}
