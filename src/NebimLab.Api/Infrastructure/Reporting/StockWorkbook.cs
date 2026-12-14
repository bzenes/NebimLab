using System.IO.Compression;
using System.Xml;

namespace NebimLab.Api.Infrastructure.Reporting;

internal sealed record StockRow(string Name, string Barcode, decimal Price, int Available, int Reserved);

internal static class StockWorkbook
{
    private const string Sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Relations = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    internal static byte[] Create(IEnumerable<StockRow> products)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Part(string name, string xml)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(xml);
            }

            Part("[Content_Types].xml", """
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                  <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                  <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                </Types>
                """);
            string Link(string type, string target) => $"""
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="{Relations}/{type}" Target="{target}"/>
                </Relationships>
                """;
            Part("_rels/.rels", Link("officeDocument", "xl/workbook.xml"));
            Part("xl/_rels/workbook.xml.rels", Link("worksheet", "worksheets/sheet1.xml"));
            Part("xl/workbook.xml", $"""
                <workbook xmlns="{Sheet}" xmlns:r="{Relations}">
                  <sheets><sheet name="Stok" sheetId="1" r:id="rId1"/></sheets>
                </workbook>
                """);
            using var stream = archive.CreateEntry("xl/worksheets/sheet1.xml").Open();
            using var xml = XmlWriter.Create(stream);
            xml.WriteStartElement("worksheet", Sheet);
            xml.WriteStartElement("cols", Sheet);
            for (int i = 1; i <= 5; i++)
            {
                xml.WriteStartElement("col", Sheet);
                xml.WriteAttributeString("min", XmlConvert.ToString(i));
                xml.WriteAttributeString("max", XmlConvert.ToString(i));
                xml.WriteAttributeString("width", i == 1 ? "48" : i == 2 ? "26" : "16");
                xml.WriteAttributeString("customWidth", "1");
                xml.WriteEndElement();
            }
            xml.WriteEndElement();
            xml.WriteStartElement("sheetData", Sheet);
            void Row(params object[] values)
            {
                xml.WriteStartElement("row", Sheet);
                foreach (var value in values)
                {
                    xml.WriteStartElement("c", Sheet);
                    if (value is string text)
                    {
                        // Inline strings preserve leading zeros and never execute as formulas.
                        xml.WriteAttributeString("t", "inlineStr");
                        xml.WriteStartElement("is", Sheet);
                        xml.WriteElementString("t", Sheet, string.Concat(text.Where(c => XmlConvert.IsXmlChar(c) || char.IsSurrogate(c))));
                        xml.WriteEndElement();
                    }
                    else
                    {
                        xml.WriteStartElement("v", Sheet);
                        xml.WriteValue(value);
                        xml.WriteEndElement();
                    }
                    xml.WriteEndElement();
                }
                xml.WriteEndElement();
            }
            Row("Ürün", "Barkod", "Fiyat", "Kullanılabilir", "Rezerve");
            foreach (var p in products) Row(p.Name, p.Barcode, p.Price, p.Available, p.Reserved);
            xml.WriteEndElement();
            xml.WriteEndElement();
        }
        return buffer.ToArray();
    }
}
