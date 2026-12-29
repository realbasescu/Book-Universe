using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;

namespace BookDownloader
{
    /// <summary>Cod QR (ISO 18004): text ca octeți, corecție de nivel M, versiunile 1–10 (până la 213 octeți). Fără biblioteci.</summary>
    public static class QrCode
    {
        // pe versiune: octeți de corecție pe bloc, numărul de blocuri (nivelul M)
        static readonly int[] EccLen = { 0, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26 };
        static readonly int[] Blocks = { 0, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5 };
        static readonly int[][] Align =
        {
            null, new int[0], new[] { 6, 18 }, new[] { 6, 22 }, new[] { 6, 26 }, new[] { 6, 30 }, new[] { 6, 34 },
            new[] { 6, 22, 38 }, new[] { 6, 24, 42 }, new[] { 6, 26, 46 }, new[] { 6, 28, 50 }
        };

        static int RawModules(int v)
        {
            int r = (16 * v + 128) * v + 64;
            if (v >= 2)
            {
                int n = v / 7 + 2;
                r -= (25 * n - 10) * n - 55;
                if (v >= 7) r -= 36;
            }
            return r;
        }

        static int DataBytes(int v) { return RawModules(v) / 8 - EccLen[v] * Blocks[v]; }

        /// <summary>Matricea codului: true = pătrat negru, [rând, coloană].</summary>
        public static bool[,] Encode(string text)
        {
            var data = Encoding.UTF8.GetBytes(text);
            int ver = 1;
            while (ver <= 10 && data.Length + (ver < 10 ? 2 : 3) > DataBytes(ver)) ver++;
            if (ver > 10) throw new ArgumentException("Textul e prea lung pentru codul QR.");

            var bits = new List<bool>();
            Action<int, int> put = (val, n) => { for (int i = n - 1; i >= 0; i--) bits.Add(((val >> i) & 1) != 0); };
            put(4, 4);
            put(data.Length, ver < 10 ? 8 : 16);
            foreach (var b in data) put(b, 8);
            int cap = DataBytes(ver) * 8;
            put(0, Math.Min(4, cap - bits.Count));
            put(0, (8 - bits.Count % 8) % 8);
            for (int pad = 0xEC; bits.Count < cap; pad ^= 0xEC ^ 0x11) put(pad, 8);
            var words = new byte[bits.Count / 8];
            for (int i = 0; i < bits.Count; i++) if (bits[i]) words[i / 8] |= (byte)(1 << (7 - i % 8));

            var all = Interleave(words, ver);
            int size = 17 + 4 * ver;
            bool[,] best = null;
            int bestScore = int.MaxValue;
            for (int mask = 0; mask < 8; mask++)
            {
                var m = new bool[size, size];
                var fixedCells = new bool[size, size];
                DrawFunction(m, fixedCells, ver, mask);
                DrawData(m, fixedCells, all, mask);
                int score = Penalty(m);
                if (score < bestScore) { bestScore = score; best = m; }
            }
            return best;
        }

        static byte[] Interleave(byte[] data, int ver)
        {
            int blocks = Blocks[ver], ecc = EccLen[ver], raw = RawModules(ver) / 8;
            int shortCount = blocks - raw % blocks, shortLen = raw / blocks;
            var gen = Generator(ecc);
            var parts = new List<byte[]>();
            int k = 0;
            for (int i = 0; i < blocks; i++)
            {
                int len = shortLen - ecc + (i < shortCount ? 0 : 1);
                var d = new byte[len];
                Buffer.BlockCopy(data, k, d, 0, len);
                k += len;
                var e = Remainder(d, gen);
                var block = new byte[shortLen + 1];
                Buffer.BlockCopy(d, 0, block, 0, len);
                Buffer.BlockCopy(e, 0, block, shortLen + 1 - ecc, ecc);
                parts.Add(block);
            }
            var res = new byte[raw];
            int o = 0;
            for (int i = 0; i <= shortLen; i++)
                for (int j = 0; j < blocks; j++)
                    if (i != shortLen - ecc || j >= shortCount) res[o++] = parts[j][i];   // blocurile scurte au un octet de date mai puțin
            return res;
        }

        static byte Mul(byte x, byte y)
        {
            int z = 0;
            for (int i = 7; i >= 0; i--)
            {
                z = (z << 1) ^ ((z >> 7) * 0x11D);
                z ^= ((y >> i) & 1) * x;
            }
            return (byte)z;
        }

        static byte[] Generator(int degree)
        {
            var g = new byte[degree];
            g[degree - 1] = 1;
            byte root = 1;
            for (int i = 0; i < degree; i++)
            {
                for (int j = 0; j < degree; j++)
                {
                    g[j] = Mul(g[j], root);
                    if (j + 1 < degree) g[j] ^= g[j + 1];
                }
                root = Mul(root, 2);
            }
            return g;
        }

        static byte[] Remainder(byte[] data, byte[] gen)
        {
            var r = new byte[gen.Length];
            foreach (byte b in data)
            {
                byte f = (byte)(b ^ r[0]);
                Buffer.BlockCopy(r, 1, r, 0, r.Length - 1);
                r[r.Length - 1] = 0;
                for (int i = 0; i < r.Length; i++) r[i] ^= Mul(gen[i], f);
            }
            return r;
        }

        static void DrawFunction(bool[,] m, bool[,] fix, int ver, int mask)
        {
            int n = m.GetLength(0);
            Action<int, int, bool> set = (r, c, v) => { if (r < 0 || c < 0 || r >= n || c >= n) return; m[r, c] = v; fix[r, c] = true; };
            for (int i = 0; i < n; i++) { set(6, i, i % 2 == 0); set(i, 6, i % 2 == 0); }
            foreach (var p in new[] { new[] { 3, 3 }, new[] { 3, n - 4 }, new[] { n - 4, 3 } })
                for (int dr = -4; dr <= 4; dr++)
                    for (int dc = -4; dc <= 4; dc++)
                    {
                        int d = Math.Max(Math.Abs(dr), Math.Abs(dc));
                        set(p[0] + dr, p[1] + dc, d != 2 && d != 4);
                    }
            var al = Align[ver];
            for (int i = 0; i < al.Length; i++)
                for (int j = 0; j < al.Length; j++)
                {
                    if ((i == 0 && j == 0) || (i == 0 && j == al.Length - 1) || (i == al.Length - 1 && j == 0)) continue;
                    for (int dr = -2; dr <= 2; dr++)
                        for (int dc = -2; dc <= 2; dc++)
                            set(al[i] + dr, al[j] + dc, Math.Max(Math.Abs(dr), Math.Abs(dc)) != 1);
                }
            // formatul: nivelul M (00) și masca, cu corecție BCH
            int fd = mask, rem = fd;
            for (int i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
            int f = ((fd << 10) | rem) ^ 0x5412;
            Func<int, bool> fb = i => ((f >> i) & 1) != 0;
            for (int i = 0; i <= 5; i++) set(i, 8, fb(i));
            set(7, 8, fb(6)); set(8, 8, fb(7)); set(8, 7, fb(8));
            for (int i = 9; i < 15; i++) set(8, 14 - i, fb(i));
            for (int i = 0; i < 8; i++) set(8, n - 1 - i, fb(i));
            for (int i = 8; i < 15; i++) set(n - 15 + i, 8, fb(i));
            set(n - 8, 8, true);
            if (ver >= 7)
            {
                int vr = ver;
                for (int i = 0; i < 12; i++) vr = (vr << 1) ^ ((vr >> 11) * 0x1F25);
                int vb = (ver << 12) | vr;
                for (int i = 0; i < 18; i++)
                {
                    bool bit = ((vb >> i) & 1) != 0;
                    int a = n - 11 + i % 3, b = i / 3;
                    set(b, a, bit); set(a, b, bit);
                }
            }
        }

        static void DrawData(bool[,] m, bool[,] fix, byte[] data, int mask)
        {
            int n = m.GetLength(0), i = 0;
            for (int right = n - 1; right >= 1; right -= 2)
            {
                if (right == 6) right = 5;
                for (int v = 0; v < n; v++)
                    for (int j = 0; j < 2; j++)
                    {
                        int c = right - j;
                        bool up = ((right + 1) & 2) == 0;
                        int r = up ? n - 1 - v : v;
                        if (fix[r, c]) continue;
                        bool bit = i < data.Length * 8 && ((data[i / 8] >> (7 - i % 8)) & 1) != 0;
                        i++;
                        m[r, c] = bit ^ Masked(mask, r, c);
                    }
            }
        }

        static bool Masked(int mask, int r, int c)
        {
            switch (mask)
            {
                case 0: return (r + c) % 2 == 0;
                case 1: return r % 2 == 0;
                case 2: return c % 3 == 0;
                case 3: return (r + c) % 3 == 0;
                case 4: return (r / 2 + c / 3) % 2 == 0;
                case 5: return r * c % 2 + r * c % 3 == 0;
                case 6: return (r * c % 2 + r * c % 3) % 2 == 0;
                default: return ((r + c) % 2 + r * c % 3) % 2 == 0;
            }
        }

        static int Penalty(bool[,] m)
        {
            int n = m.GetLength(0), score = 0, dark = 0;
            for (int pass = 0; pass < 2; pass++)
                for (int a = 0; a < n; a++)
                {
                    int run = 0;
                    bool prev = false;
                    int hist = 0;
                    for (int b = 0; b < n; b++)
                    {
                        bool v = pass == 0 ? m[a, b] : m[b, a];
                        if (b > 0 && v == prev) { run++; if (run == 5) score += 3; else if (run > 5) score++; }
                        else { run = 1; prev = v; }
                        hist = ((hist << 1) | (v ? 1 : 0)) & 0x7FF;
                        if (b >= 10 && (hist == 0x05D || hist == 0x5D0)) score += 40;
                    }
                }
            for (int r = 0; r < n; r++)
                for (int c = 0; c < n; c++)
                {
                    if (m[r, c]) dark++;
                    if (r + 1 < n && c + 1 < n && m[r, c] == m[r, c + 1] && m[r, c] == m[r + 1, c] && m[r, c] == m[r + 1, c + 1]) score += 3;
                }
            int pct = dark * 100 / (n * n);
            return score + Math.Abs(pct - 50) / 5 * 10;
        }

        /// <summary>Codul ca imagine alb-negru (cu marginea albă cerută de standard), la mărimea cea mai mare care încape în size.</summary>
        public static Bitmap Draw(string text, int size)
        {
            var m = Encode(text);
            int n = m.GetLength(0), cell = Math.Max(1, size / (n + 8)), side = cell * (n + 8);
            var bmp = new Bitmap(side, side);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.White);
                for (int r = 0; r < n; r++)
                    for (int c = 0; c < n; c++)
                        if (m[r, c]) g.FillRectangle(Brushes.Black, (c + 4) * cell, (r + 4) * cell, cell, cell);
            }
            return bmp;
        }
    }
}
