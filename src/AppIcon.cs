using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace BookDownloader
{
    /// <summary>
    /// Iconița aplicației: o carte deschisă pe o plăcuță rotunjită, cu o insignă de descărcare în colț.
    /// Același desen dă iconița închisă la culoare (maro-închis, pagini crem, insignă teracotă) din .exe, installer,
    /// scurtătura de pe desktop și bara de activități, și sigla din meniul lateral, recolorată după tema aleasă.
    /// Fișierul nu depinde de restul aplicației: tools\make-icon.ps1 îl compilează singur ca să scrie assets\app.ico.
    /// </summary>
    public static class AppIcon
    {
        public class Colors
        {
            public Color TileTop, TileBottom, Edge, Page, PageShade, Lines, Badge, BadgeEdge, Arrow;
        }

        /// <summary>Varianta neutră: plăcuță grafit, pagini albe, insignă albă cu săgeată grafit. Nu ține de nicio temă.</summary>
        public static Colors Neutral()
        {
            return new Colors
            {
                TileTop = Color.FromArgb(0x4A, 0x50, 0x5A), TileBottom = Color.FromArgb(0x1E, 0x22, 0x28),
                Edge = Color.FromArgb(150, 0xC8, 0xCD, 0xD4),
                Page = Color.FromArgb(0xFA, 0xF8, 0xF3), PageShade = Color.FromArgb(0xE4, 0xE0, 0xD6),
                Lines = Color.FromArgb(0x9A, 0xA1, 0xAB),
                Badge = Color.FromArgb(0xFA, 0xF8, 0xF3), BadgeEdge = Color.FromArgb(0x1E, 0x22, 0x28),
                Arrow = Color.FromArgb(0x1E, 0x22, 0x28)
            };
        }

        /// <summary>
        /// Varianta închisă la culoare, cea a temei Academic: plăcuță maro-închis cu margine teracotă deschisă,
        /// pagini crem, rânduri și insignă teracotă. Se vede bine pe bara de activități deschisă sau închisă.
        /// </summary>
        public static Colors Dark()
        {
            return new Colors
            {
                TileTop = Color.FromArgb(0x4B, 0x3D, 0x35), TileBottom = Color.FromArgb(0x18, 0x18, 0x17),
                Edge = Color.FromArgb(170, 0xE2, 0x99, 0x81),
                Page = Color.FromArgb(0xFA, 0xF8, 0xF3), PageShade = Color.FromArgb(0xF4, 0xE3, 0xDA),
                Lines = Color.FromArgb(0xAD, 0x63, 0x4B),
                Badge = Color.FromArgb(0xD9, 0x77, 0x57), BadgeEdge = Color.FromArgb(0x18, 0x18, 0x17),
                Arrow = Color.White
            };
        }

        static GraphicsPath RoundRect(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        /// <summary>Desenează iconița la mărimea cerută (pixeli). La 16–24 px detaliile se simplifică.</summary>
        public static Bitmap Draw(int size, Colors c)
        {
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                float s = size / 256f;
                bool tiny = size <= 24;

                // plăcuța
                var tile = new RectangleF(10 * s, 10 * s, 236 * s, 236 * s);
                using (var path = RoundRect(tile, 54 * s))
                {
                    using (var b = new LinearGradientBrush(new RectangleF(tile.X, tile.Y - 1, tile.Width, tile.Height + 2), c.TileTop, c.TileBottom, LinearGradientMode.Vertical))
                        g.FillPath(b, path);
                    // marginea deschisă: plăcuța se vede și pe o bară de activități închisă la culoare
                    using (var pen = new Pen(c.Edge, Math.Max(1f, 5 * s))) g.DrawPath(pen, path);
                }

                // cartea deschisă (două pagini ușor înclinate, cotor la mijloc)
                float top = tiny ? 58 : 62, bottom = tiny ? 190 : 182, inner = tiny ? 14 : 16;
                var left = new[] { new PointF(36 * s, top * s), new PointF(124 * s, (top + inner) * s), new PointF(124 * s, (bottom + inner) * s), new PointF(36 * s, bottom * s) };
                var right = new[] { new PointF(132 * s, (top + inner) * s), new PointF(220 * s, top * s), new PointF(220 * s, bottom * s), new PointF(132 * s, (bottom + inner) * s) };
                using (var pb = new SolidBrush(c.Page)) g.FillPolygon(pb, left);
                using (var pb = new SolidBrush(c.PageShade)) g.FillPolygon(pb, right);

                if (!tiny)
                {
                    using (var lp = new Pen(c.Lines, 7 * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        foreach (int y in new[] { 98, 120, 142 }) g.DrawLine(lp, 54 * s, y * s, 106 * s, (y + 10) * s);
                        g.DrawLine(lp, 150 * s, 108 * s, 200 * s, 98 * s);
                    }
                }

                // insigna de descărcare
                float bd = tiny ? 118 : 104, bx = 246 - bd - 4, by = 246 - bd - 4;
                var badge = new RectangleF(bx * s, by * s, bd * s, bd * s);
                using (var bb = new SolidBrush(c.Badge)) g.FillEllipse(bb, badge);
                using (var be = new Pen(c.BadgeEdge, Math.Max(1f, 7 * s))) g.DrawEllipse(be, badge);
                using (var ap = new Pen(c.Arrow, (tiny ? 20 : 15) * s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    float cx = badge.X + badge.Width / 2, cy = badge.Y + badge.Height / 2, h = badge.Height * 0.26f, w = badge.Width * 0.22f;
                    g.DrawLine(ap, cx, cy - h, cx, cy + h * 0.95f);
                    g.DrawLines(ap, new[] { new PointF(cx - w, cy + h * 0.95f - w), new PointF(cx, cy + h * 0.95f), new PointF(cx + w, cy + h * 0.95f - w) });
                }
            }
            return bmp;
        }

        static byte[] Png(Bitmap b)
        {
            using (var ms = new MemoryStream()) { b.Save(ms, ImageFormat.Png); return ms.ToArray(); }
        }

        /// <summary>Fișierul .ico (imagini PNG, câte una pentru fiecare mărime).</summary>
        public static byte[] IcoBytes(Colors c, int[] sizes)
        {
            var images = new byte[sizes.Length][];
            for (int i = 0; i < sizes.Length; i++) using (var b = Draw(sizes[i], c)) images[i] = Png(b);
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    int dim = sizes[i] >= 256 ? 0 : sizes[i];
                    w.Write((byte)dim); w.Write((byte)dim); w.Write((byte)0); w.Write((byte)0);
                    w.Write((ushort)1); w.Write((ushort)32);
                    w.Write((uint)images[i].Length); w.Write((uint)offset);
                    offset += images[i].Length;
                }
                foreach (var img in images) w.Write(img);
                w.Flush();
                return ms.ToArray();
            }
        }

        /// <summary>Iconița ca obiect Icon (pentru fereastră și bara de activități).</summary>
        public static Icon MakeIcon(Colors c)
        {
            return new Icon(new MemoryStream(IcoBytes(c, new[] { 16, 20, 24, 32, 40, 48, 64, 256 })));
        }

        /// <summary>Scrie assets\app.ico (varianta închisă la culoare) și imaginea mică a installerului.</summary>
        public static void WriteNeutral(string icoPath, string wizardPngPath)
        {
            File.WriteAllBytes(icoPath, IcoBytes(Dark(), new[] { 16, 20, 24, 32, 40, 48, 64, 128, 256 }));
            if (!string.IsNullOrEmpty(wizardPngPath)) using (var b = Draw(110, Dark())) b.Save(wizardPngPath, ImageFormat.Png);
        }
    }
}
