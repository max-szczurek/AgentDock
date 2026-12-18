using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using AgentDock.Core.Runtime;

namespace AgentDock.Tests.Unit;

[TestClass]
public sealed class AttachmentTests
{
    [TestMethod]
    public void PagePolicyCanOnlyNarrowTheAgentPolicy()
    {
        var policy = new AttachmentPolicy { Enabled = true, AllowedTypes = ["csv", "xlsx"], MaxFileMiB = 3, MaxFiles = 2 };
        var effective = policy.Narrow(new(true, ["csv", "pdf"], MaxFileMiB: 10, MaxFiles: 5));
        CollectionAssert.AreEqual(new[] { "csv" }, effective.AllowedTypes);
        Assert.AreEqual(3, effective.MaxFileMiB);
        Assert.AreEqual(2, effective.MaxFiles);
        Assert.IsFalse((policy with { Enabled = false }).Narrow(new(true)).Enabled);
        Assert.IsFalse(policy.Narrow(new(false)).Enabled);
    }

    [TestMethod]
    public void ReadsQuotedCsvAndComputesAColumnTotalBeyondThePreview()
    {
        var id = Guid.NewGuid();
        var csv = "Part,Quantity\r\n\"Box, large\",5\r\nSmall,2\r\n" + string.Concat(Enumerable.Repeat("Spare,3\r\n", 200));
        var document = AttachmentDocument.Read(new(id, "stock.csv", Encoding.UTF8.GetBytes(csv)));
        Assert.AreEqual("Box, large", document.Sections[0].Rows[1][0]);
        var attachments = new AttachmentContext([document]);
        var value = JsonNode.Parse(attachments.Read(new JsonObject { ["id"] = id.ToString(), ["sumColumn"] = 2 }))!;
        Assert.AreEqual(607m, value["sum"]!.GetValue<decimal>());
    }

    [TestMethod]
    public void RejectsSpoofedBinaryTypesAndExternalXmlEntities()
    {
        Assert.ThrowsExactly<InvalidDataException>(() =>
            AttachmentDocument.Read(new(Guid.NewGuid(), "document.pdf", "not a PDF"u8.ToArray())));
        var word = Zip(("word/document.xml", """
            <!DOCTYPE x [<!ENTITY test SYSTEM "file:///invalid">]>
            <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>&test;</w:body></w:document>
            """));
        Assert.ThrowsExactly<System.Xml.XmlException>(() =>
            AttachmentDocument.Read(new(Guid.NewGuid(), "document.docx", word)));
    }

    [TestMethod]
    public void ReadsWordTablesAndPreservesExcelCellPositions()
    {
        var word = Zip(("word/document.xml", """
            <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>
            <w:p><w:r><w:t>Receipt</w:t></w:r></w:p><w:tbl><w:tr><w:tc><w:p><w:r><w:t>Part A</w:t></w:r></w:p></w:tc>
            <w:tc><w:p><w:r><w:t>20</w:t></w:r></w:p></w:tc></w:tr></w:tbl></w:body></w:document>
            """));
        var book = Zip(
            ("xl/workbook.xml", """
                <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
                <sheets><sheet name="Parts" r:id="rId1"/></sheets></workbook>
                """),
            ("xl/_rels/workbook.xml.rels", """
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                <Relationship Id="rId1" Target="worksheets/sheet1.xml"/></Relationships>
                """),
            ("xl/worksheets/sheet1.xml", """
                <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                <sheetData><row r="3"><c r="B3"><f>10+10</f><v>20</v></c></row></sheetData></worksheet>
                """));
        CollectionAssert.AreEqual(new[] { "Part A", "20" },
            AttachmentDocument.Read(new(Guid.NewGuid(), "receipt.docx", word)).Sections[0].Rows[1]);
        var sheet = AttachmentDocument.Read(new(Guid.NewGuid(), "parts.xlsx", book)).Sections[0];
        Assert.AreEqual("Parts", sheet.Name);
        Assert.AreEqual(0, sheet.Rows[1].Length);
        CollectionAssert.AreEqual(new[] { "", "20" }, sheet.Rows[2]);
    }

    [TestMethod]
    public void AddsAttachmentContentToLatestUserMessageWithoutChangingStoredHistory()
    {
        var docs = new AttachmentContext([AttachmentDocument.Read(new(Guid.NewGuid(), "note.md", "Part A"u8.ToArray()))]);
        var original = JsonNode.Parse("""{"role":"user","content":"What is this part?"}""")!;
        var toolResult = JsonNode.Parse("""{"role":"user","content":[{"type":"tool_result"}]}""")!;
        var result = docs.Attach([original, toolResult]);
        Assert.AreEqual("What is this part?", original["content"]!.GetValue<string>());
        Assert.IsTrue(result[0]["content"]!.ToJsonString().Contains("note.md"));
        Assert.AreSame(toolResult, result[1]);
    }

    private static byte[] Zip(params (string Path, string Xml)[] entries)
    {
        using var data = new MemoryStream();
        using (var archive = new ZipArchive(data, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, xml) in entries)
            {
                using var entry = new StreamWriter(archive.CreateEntry(path).Open());
                entry.Write(xml);
            }
        }
        return data.ToArray();
    }
}
