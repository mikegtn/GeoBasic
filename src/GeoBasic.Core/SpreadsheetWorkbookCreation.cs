using System.IO.Compression;
using System.Xml.Linq;

namespace GeoBasic.Core;

internal static partial class SpreadsheetWorkbookWriter
{
    private static readonly XNamespace Xlsx = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace DocumentRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace OdfManifest = "urn:oasis:names:tc:opendocument:xmlns:manifest:1.0";
    private const string OdsMime = "application/vnd.oasis.opendocument.spreadsheet";
    private const string XlsxContentTypePrefix = "application/vnd.openxmlformats-officedocument.spreadsheetml.";

    internal static void ValidateSheetName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 31 ||
            name.IndexOfAny(['[', ']', ':', '*', '?', '/', '\\']) >= 0 ||
            name.Any(char.IsControl) || name.StartsWith('\'') || name.EndsWith('\''))
            throw new InvalidOperationException("Worksheet names must contain 1 to 31 characters, without brackets, colon, wildcards, slashes or leading/trailing apostrophes.");
        System.Xml.XmlConvert.VerifyXmlChars(name);
    }

    internal static void Create(string destinationPath, string sheetName = "Sheet1")
    {
        ValidateSheetName(sheetName);
        string extension = Path.GetExtension(destinationPath).ToLowerInvariant();
        if (extension is not (".xlsx" or ".ods"))
            throw new InvalidOperationException("Workbook creation requires XLSX or ODS.");
        using var output = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write);
        using var package = new ZipArchive(output, ZipArchiveMode.Create);
        if (extension == ".xlsx")
        {
            var rootRelationships = new XElement(RelationshipsNamespace + "Relationships");
            AddRelationship(rootRelationships, "rId1", DocumentRelationships.NamespaceName + "/officeDocument", "xl/workbook.xml");
            var workbookRelationships = new XElement(RelationshipsNamespace + "Relationships");
            AddRelationship(workbookRelationships, "rId1", DocumentRelationships.NamespaceName + "/worksheet", "worksheets/sheet1.xml");
            var types = new XElement(ContentTypesNamespace + "Types",
                new XElement(ContentTypesNamespace + "Default", new XAttribute("Extension", "rels"),
                    new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                new XElement(ContentTypesNamespace + "Default", new XAttribute("Extension", "xml"),
                    new XAttribute("ContentType", "application/xml")));
            AddContentType(types, "xl/workbook.xml", "sheet.main+xml");
            AddContentType(types, "xl/worksheets/sheet1.xml", "worksheet+xml");
            AddPart(package, "[Content_Types].xml", new XDocument(types));
            AddPart(package, "_rels/.rels", new XDocument(rootRelationships));
            AddPart(package, "xl/_rels/workbook.xml.rels", new XDocument(workbookRelationships));
            AddPart(package, "xl/workbook.xml", new XDocument(new XElement(Xlsx + "workbook",
                new XAttribute(XNamespace.Xmlns + "r", DocumentRelationships),
                new XElement(Xlsx + "sheets", new XElement(Xlsx + "sheet", new XAttribute("name", sheetName),
                    new XAttribute("sheetId", 1), new XAttribute(DocumentRelationships + "id", "rId1"))))));
            AddPart(package, "xl/worksheets/sheet1.xml", EmptyXlsxSheet(Xlsx));
        }
        else
        {
            using (var entry = package.CreateEntry("mimetype", CompressionLevel.NoCompression).Open())
            {
                byte[] data = System.Text.Encoding.ASCII.GetBytes(OdsMime);
                entry.Write(data);
            }
            AddPart(package, "content.xml", new XDocument(new XElement(Office + "document-content",
                new XAttribute(XNamespace.Xmlns + "office", Office), new XAttribute(XNamespace.Xmlns + "table", Table),
                new XAttribute(XNamespace.Xmlns + "text", Text),
                new XAttribute(XNamespace.Xmlns + "of", "urn:oasis:names:tc:opendocument:xmlns:of:1.2"),
                new XAttribute(Office + "version", "1.2"), new XElement(Office + "automatic-styles"),
                new XElement(Office + "body", new XElement(Office + "spreadsheet",
                    // Match criteria and lookups with '*' and '?', as the evaluator does.
                    new XElement(Table + "calculation-settings", new XAttribute(Table + "use-regular-expressions", "false"),
                        new XAttribute(Table + "use-wildcards", "true")),
                    EmptyOdfSheet(sheetName))))));
            AddPart(package, "META-INF/manifest.xml", new XDocument(new XElement(OdfManifest + "manifest",
                new XAttribute(XNamespace.Xmlns + "manifest", OdfManifest), new XAttribute(OdfManifest + "version", "1.2"),
                new XElement(OdfManifest + "file-entry", new XAttribute(OdfManifest + "full-path", "/"),
                    new XAttribute(OdfManifest + "media-type", OdsMime), new XAttribute(OdfManifest + "version", "1.2")),
                new XElement(OdfManifest + "file-entry", new XAttribute(OdfManifest + "full-path", "content.xml"),
                    new XAttribute(OdfManifest + "media-type", "text/xml")))));
        }
    }

    private static XDocument EmptyXlsxSheet(XNamespace ns) => new(new XElement(ns + "worksheet",
        new XElement(ns + "dimension", new XAttribute("ref", "A1")), new XElement(ns + "sheetData")));

    private static XElement EmptyOdfSheet(string name) => new(Table + "table",
        new XAttribute(Table + "name", name), new XElement(Table + "table-row", new XElement(Table + "table-cell")));

    private static void AddRelationship(XElement relationships, string id, string type, string target) =>
        relationships.Add(new XElement(RelationshipsNamespace + "Relationship", new XAttribute("Id", id),
            new XAttribute("Type", type), new XAttribute("Target", target)));

    private static void AddContentType(XElement types, string path, string subtype) =>
        types.Add(new XElement(ContentTypesNamespace + "Override", new XAttribute("PartName", "/" + path),
            new XAttribute("ContentType", XlsxContentTypePrefix + subtype)));

    private static void AddPart(ZipArchive package, string path, XDocument document)
    {
        using var stream = package.CreateEntry(path, CompressionLevel.Optimal).Open();
        SaveDocument(stream, document);
    }
}
