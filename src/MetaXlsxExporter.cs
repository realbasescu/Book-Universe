using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace MetadataDetector
{
    public static class XlsxExporter
    {
        static readonly string[] Headers = new[]
        {
            "#", "Autor(i)", "Titlu", "Subtitlu", "An", "An original", "Pagini",
            "Editură", "Oraș", "Traducător(i)", "Editor / Coordonator", "Ediție",
            "Volum", "Colecție / Serie", "Limbă", "Tip document", "ISBN", "DOI",
            "ISSN", "CDU / Subiecte", "Denumire propusă", "Format",
            "Mărime (MB)", "Data fișier", "Încredere", "Surse detecție",
            "Fișier original", "Cale completă"
        };

        static readonly double[] ColWidths = new double[]
        {
            6, 26, 40, 28, 8, 11, 9,
            24, 16, 24, 22, 18,
            12, 22, 8, 18, 16, 22,
            12, 26, 44, 9,
            12, 13, 13, 28,
            34, 48
        };

        public static void Export(string path, IList<DetectedMetadata> items)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Calea XLSX este goală.");
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            if (items == null) items = new List<DetectedMetadata>();

            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                WriteEntry(zip, "[Content_Types].xml", BuildContentTypes());
                WriteEntry(zip, "_rels/.rels", BuildRootRels());
                WriteEntry(zip, "xl/workbook.xml", BuildWorkbook());
                WriteEntry(zip, "xl/_rels/workbook.xml.rels", BuildWorkbookRels());
                WriteEntry(zip, "xl/styles.xml", BuildStyles());
                WriteEntryBytes(zip, "xl/worksheets/sheet1.xml", BuildSheetXmlBytes(items));
            }
        }

        static void WriteEntry(ZipArchive zip, string entryName, string content)
        {
            var e = zip.CreateEntry(entryName, CompressionLevel.Optimal);
            using (var sw = new StreamWriter(e.Open(), new UTF8Encoding(false)))
            {
                sw.Write(content);
            }
        }

        static void WriteEntryBytes(ZipArchive zip, string entryName, byte[] bytes)
        {
            var e = zip.CreateEntry(entryName, CompressionLevel.Optimal);
            using (var s = e.Open())
            {
                s.Write(bytes, 0, bytes.Length);
            }
        }

        static string BuildContentTypes()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n"
                + "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">\n"
                + "  <Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>\n"
                + "  <Default Extension=\"xml\" ContentType=\"application/xml\"/>\n"
                + "  <Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>\n"
                + "  <Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>\n"
                + "  <Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>\n"
                + "</Types>";
        }

        static string BuildRootRels()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n"
                + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">\n"
                + "  <Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>\n"
                + "</Relationships>";
        }

        static string BuildWorkbook()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n"
                + "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">\n"
                + "  <sheets>\n"
                + "    <sheet name=\"Catalog Cărți\" sheetId=\"1\" r:id=\"rId1\"/>\n"
                + "  </sheets>\n"
                + "</workbook>";
        }

        static string BuildWorkbookRels()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n"
                + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">\n"
                + "  <Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>\n"
                + "  <Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>\n"
                + "</Relationships>";
        }

        static string BuildStyles()
        {
            // Stiluri: 0=text wrap stânga, 1=header navy bold alb, 2=număr întreg centrat, 3=număr zecimal 0.00
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n"
                + "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">\n"
                + "  <numFmts count=\"1\"><numFmt numFmtId=\"164\" formatCode=\"0.00\"/></numFmts>\n"
                + "  <fonts count=\"2\">\n"
                + "    <font><sz val=\"10\"/><name val=\"Segoe UI\"/></font>\n"
                + "    <font><b/><sz val=\"10\"/><color rgb=\"FFFFFFFF\"/><name val=\"Segoe UI\"/></font>\n"
                + "  </fonts>\n"
                + "  <fills count=\"3\">\n"
                + "    <fill><patternFill patternType=\"none\"/></fill>\n"
                + "    <fill><patternFill patternType=\"gray125\"/></fill>\n"
                + "    <fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF1E293B\"/></patternFill></fill>\n"
                + "  </fills>\n"
                + "  <borders count=\"2\">\n"
                + "    <border><left style=\"thin\"><color rgb=\"FFE2E8F0\"/></left><right style=\"thin\"><color rgb=\"FFE2E8F0\"/></right><top style=\"thin\"><color rgb=\"FFE2E8F0\"/></top><bottom style=\"thin\"><color rgb=\"FFE2E8F0\"/></bottom></border>\n"
                + "    <border><bottom style=\"medium\"><color rgb=\"FF0284C7\"/></bottom></border>\n"
                + "  </borders>\n"
                + "  <cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>\n"
                + "  <cellXfs count=\"4\">\n"
                + "    <xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyAlignment=\"1\" applyBorder=\"1\"><alignment vertical=\"top\" wrapText=\"1\"/></xf>\n"
                + "    <xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"center\" vertical=\"center\" wrapText=\"1\"/></xf>\n"
                + "    <xf numFmtId=\"1\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\" applyAlignment=\"1\" applyBorder=\"1\"><alignment horizontal=\"center\" vertical=\"top\"/></xf>\n"
                + "    <xf numFmtId=\"164\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\" applyAlignment=\"1\" applyBorder=\"1\"><alignment horizontal=\"right\" vertical=\"top\"/></xf>\n"
                + "  </cellXfs>\n"
                + "</styleSheet>";
        }

        static byte[] BuildSheetXmlBytes(IList<DetectedMetadata> items)
        {
            using (var ms = new MemoryStream())
            {
                var settings = new XmlWriterSettings { OmitXmlDeclaration = false, Encoding = new UTF8Encoding(false), Indent = false };
                using (var xw = XmlWriter.Create(ms, settings))
                {
                const string ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                xw.WriteStartDocument(true);
                xw.WriteStartElement("worksheet", ns);

                // Panou înghețat pe rândul 1
                xw.WriteStartElement("sheetViews", ns);
                xw.WriteStartElement("sheetView", ns);
                xw.WriteAttributeString("workbookViewId", "0");
                xw.WriteStartElement("pane", ns);
                xw.WriteAttributeString("ySplit", "1");
                xw.WriteAttributeString("topLeftCell", "A2");
                xw.WriteAttributeString("activePane", "bottomLeft");
                xw.WriteAttributeString("state", "frozen");
                xw.WriteEndElement();
                xw.WriteEndElement();
                xw.WriteEndElement();

                // Lățimi coloane
                xw.WriteStartElement("cols", ns);
                for (int c = 0; c < Headers.Length; c++)
                {
                    xw.WriteStartElement("col", ns);
                    xw.WriteAttributeString("min", (c + 1).ToString(CultureInfo.InvariantCulture));
                    xw.WriteAttributeString("max", (c + 1).ToString(CultureInfo.InvariantCulture));
                    xw.WriteAttributeString("width", ColWidths[c].ToString("0.#", CultureInfo.InvariantCulture));
                    xw.WriteAttributeString("customWidth", "1");
                    xw.WriteEndElement();
                }
                xw.WriteEndElement();

                xw.WriteStartElement("sheetData", ns);

                // Rând antet (row 1)
                xw.WriteStartElement("row", ns);
                xw.WriteAttributeString("r", "1");
                xw.WriteAttributeString("ht", "24");
                xw.WriteAttributeString("customHeight", "1");
                for (int c = 0; c < Headers.Length; c++)
                    WriteStrCell(xw, ns, ColRef(c, 1), Headers[c], 1);
                xw.WriteEndElement();

                // Rânduri date (rows 2..N+1)
                for (int i = 0; i < items.Count; i++)
                {
                    int r = i + 2;
                    var m = items[i];
                    xw.WriteStartElement("row", ns);
                    xw.WriteAttributeString("r", r.ToString(CultureInfo.InvariantCulture));

                    string cduSubj = JoinNonEmpty(" | ",
                        !string.IsNullOrEmpty(m.Cdu) ? "CDU " + m.Cdu : "", m.SubjectsText);
                    string sources = "T:" + m.TitleSource
                        + (string.IsNullOrEmpty(m.AuthorSource) ? "" : " | A:" + m.AuthorSource)
                        + (string.IsNullOrEmpty(m.YearSource) ? "" : " | Y:" + m.YearSource);

                    WriteNumCell(xw, ns, ColRef(0, r), (i + 1).ToString(CultureInfo.InvariantCulture), 2);
                    WriteStrCell(xw, ns, ColRef(1, r), m.AuthorsText, 0);
                    WriteStrCell(xw, ns, ColRef(2, r), m.Title, 0);
                    WriteStrCell(xw, ns, ColRef(3, r), m.Subtitle, 0);
                    if (m.Year.HasValue) WriteNumCell(xw, ns, ColRef(4, r), m.Year.Value.ToString(CultureInfo.InvariantCulture), 2);
                    else WriteStrCell(xw, ns, ColRef(4, r), "", 0);
                    if (m.OriginalYear.HasValue) WriteNumCell(xw, ns, ColRef(5, r), m.OriginalYear.Value.ToString(CultureInfo.InvariantCulture), 2);
                    else WriteStrCell(xw, ns, ColRef(5, r), "", 0);
                    if (m.PageCount > 0) WriteNumCell(xw, ns, ColRef(6, r), m.PageCount.ToString(CultureInfo.InvariantCulture), 2);
                    else WriteStrCell(xw, ns, ColRef(6, r), "", 0);
                    WriteStrCell(xw, ns, ColRef(7, r), m.Publisher, 0);
                    WriteStrCell(xw, ns, ColRef(8, r), m.City, 0);
                    WriteStrCell(xw, ns, ColRef(9, r), m.TranslatorsText, 0);
                    WriteStrCell(xw, ns, ColRef(10, r), m.EditorsText, 0);
                    WriteStrCell(xw, ns, ColRef(11, r), m.Edition, 0);
                    WriteStrCell(xw, ns, ColRef(12, r), m.Volume, 0);
                    WriteStrCell(xw, ns, ColRef(13, r), m.Series, 0);
                    WriteStrCell(xw, ns, ColRef(14, r), m.Language, 0);
                    WriteStrCell(xw, ns, ColRef(15, r), m.DocumentType, 0);
                    WriteStrCell(xw, ns, ColRef(16, r), m.Isbn, 0);
                    WriteStrCell(xw, ns, ColRef(17, r), m.Doi, 0);
                    WriteStrCell(xw, ns, ColRef(18, r), m.Issn, 0);
                    WriteStrCell(xw, ns, ColRef(19, r), cduSubj, 0);
                    WriteStrCell(xw, ns, ColRef(20, r), m.SuggestedFileName, 0);
                    WriteStrCell(xw, ns, ColRef(21, r), (m.Extension ?? "").TrimStart('.').ToUpperInvariant(), 0);
                    WriteNumCell(xw, ns, ColRef(22, r), m.FileSizeMB.ToString("0.00", CultureInfo.InvariantCulture), 3);
                    WriteStrCell(xw, ns, ColRef(23, r), m.FileDate, 0);
                    WriteStrCell(xw, ns, ColRef(24, r), m.OverallConfidence, 0);
                    WriteStrCell(xw, ns, ColRef(25, r), sources, 0);
                    WriteStrCell(xw, ns, ColRef(26, r), m.FileName, 0);
                    WriteStrCell(xw, ns, ColRef(27, r), m.FilePath, 0);

                    xw.WriteEndElement();
                }

                xw.WriteEndElement(); // sheetData

                string lastCol = ColName(Headers.Length - 1);
                xw.WriteStartElement("autoFilter", ns);
                xw.WriteAttributeString("ref", "A1:" + lastCol + (items.Count + 1).ToString(CultureInfo.InvariantCulture));
                xw.WriteEndElement();

                xw.WriteEndElement(); // worksheet
                xw.WriteEndDocument();
                }
                return ms.ToArray();
            }
        }

        static string JoinNonEmpty(string sep, params string[] arr)
        {
            var list = new List<string>();
            foreach (var s in arr) if (!string.IsNullOrWhiteSpace(s)) list.Add(s);
            return string.Join(sep, list);
        }

        static void WriteStrCell(XmlWriter xw, string ns, string cellRef, string val, int styleIdx)
        {
            xw.WriteStartElement("c", ns);
            xw.WriteAttributeString("r", cellRef);
            xw.WriteAttributeString("s", styleIdx.ToString(CultureInfo.InvariantCulture));
            if (!string.IsNullOrEmpty(val))
            {
                xw.WriteAttributeString("t", "inlineStr");
                xw.WriteStartElement("is", ns);
                xw.WriteStartElement("t", ns);
                string clean = XmlSafe(val);
                if (clean.Length > 0 && (char.IsWhiteSpace(clean[0]) || char.IsWhiteSpace(clean[clean.Length - 1])))
                    xw.WriteAttributeString("xml", "space", null, "preserve");
                xw.WriteString(clean);
                xw.WriteEndElement();
                xw.WriteEndElement();
            }
            xw.WriteEndElement();
        }

        static void WriteNumCell(XmlWriter xw, string ns, string cellRef, string numLiteral, int styleIdx)
        {
            xw.WriteStartElement("c", ns);
            xw.WriteAttributeString("r", cellRef);
            xw.WriteAttributeString("s", styleIdx.ToString(CultureInfo.InvariantCulture));
            xw.WriteAttributeString("t", "n");
            xw.WriteElementString("v", ns, numLiteral);
            xw.WriteEndElement();
        }

        static string ColRef(int colZeroBased, int rowOneBased)
        {
            return ColName(colZeroBased) + rowOneBased.ToString(CultureInfo.InvariantCulture);
        }

        static string ColName(int idx)
        {
            string s = "";
            int n = idx + 1;
            while (n > 0)
            {
                int rem = (n - 1) % 26;
                s = (char)('A' + rem) + s;
                n = (n - 1) / 26;
            }
            return s;
        }

        static string XmlSafe(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c >= 0x20 || c == '\t' || c == '\n' || c == '\r')
                {
                    if (char.IsHighSurrogate(c))
                    {
                        if (i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                        {
                            sb.Append(c);
                            sb.Append(s[i + 1]);
                            i++;
                        }
                    }
                    else if (!char.IsLowSurrogate(c))
                    {
                        sb.Append(c);
                    }
                }
            }
            return sb.ToString();
        }
    }
}
