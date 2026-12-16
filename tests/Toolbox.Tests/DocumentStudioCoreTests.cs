using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Toolbox.Extension.DocumentStudio.Core;
using Xunit;

namespace Toolbox.Tests;

public sealed class DocumentStudioCoreTests
{
    [Fact]
    public void PdfDocxAndXlsxWritersAndExtractors_RoundTripContentAndValidatePackageStructure()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "WinUIToolbox_DocTest_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            DocumentSpec spec = MarkdownBlockParser.ParseDocument(
                "Architecture Review",
                "WinUI Toolbox",
                """
                # Architecture Review

                This document verifies PDF and DOCX round-trip generation.

                - First bullet item
                - Second bullet item

                | Component | Status |
                | --- | --- |
                | PdfWriter | Ready |
                | DocxWriter | Ready |
                """);

            // 1. PDF 1.4 round-trip
            string pdfPath = Path.Combine(tempDir, "review.pdf");
            PdfWriteResult pdfWritten = PdfWriter.Write(spec, pdfPath);
            Assert.True(File.Exists(pdfPath));
            Assert.True(pdfWritten.PageCount >= 1);

            ExtractionResult pdfExtracted = PdfTextExtractor.Extract(pdfPath);
            Assert.Equal(ExtractionMethod.PdfTextLayer, pdfExtracted.Method);
            Assert.Contains("Architecture Review", pdfExtracted.FullText);
            Assert.Contains("PdfWriter", pdfExtracted.FullText);

            // 2. DOCX OOXML round-trip + ZipArchive XML validation
            string docxPath = Path.Combine(tempDir, "review.docx");
            byte[] docxBytes = DocxWriter.Write(spec, docxPath);
            Assert.True(docxBytes.Length > 0);
            using (var zip = ZipFile.OpenRead(docxPath))
            {
                ZipArchiveEntry? docEntry = zip.GetEntry("word/document.xml");
                Assert.NotNull(docEntry);
                using Stream s = docEntry!.Open();
                XDocument.Load(s);
            }

            ExtractionResult docxExtracted = DocxTextExtractor.Extract(docxPath);
            Assert.Equal(ExtractionMethod.DocxOpenXml, docxExtracted.Method);
            Assert.Contains("Architecture Review", docxExtracted.FullText);
            Assert.Single(docxExtracted.Tables);

            // 3. XLSX typed cells round-trip
            string xlsxPath = Path.Combine(tempDir, "metrics.xlsx");
            var sheet = new SheetSpec
            {
                Name = "Metrics",
                HasHeaderRow = true,
                Rows =
                {
                    new() { SheetCell.FromString("Metric"), SheetCell.FromString("Value"), SheetCell.FromString("Active"), SheetCell.FromString("Date") },
                    new() { SheetCell.FromString("LatencyMs"), SheetCell.FromNumber(55), SheetCell.FromBool(true), SheetCell.FromDate(new DateTime(2026, 11, 29)) }
                }
            };
            var wb = new WorkbookSpec { Sheets = { sheet } };
            XlsxWriter.Write(wb, xlsxPath);

            ExtractionResult xlsxExtracted = XlsxDataExtractor.Extract(xlsxPath);
            Assert.Equal(ExtractionMethod.XlsxOpenXml, xlsxExtracted.Method);
            Assert.Single(xlsxExtracted.Tables);
            Assert.Contains("55", xlsxExtracted.FullText);
            Assert.Contains("2026-11-29", xlsxExtracted.FullText);

            string csvExport = ExtractionExporter.Export(xlsxExtracted, ExportFormat.Csv);
            Assert.Contains("LatencyMs", csvExport);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task DocumentJobQueue_ExecutesJobsAndSupportsCancellation()
    {
        using var queue = new DocumentJobQueue();
        Assert.NotEmpty(DocumentTemplates.All);

        var job1 = new DocumentJob { Kind = DocumentJobKind.Generate, Title = "Generate Sample", ResultPath = "out.pdf" };
        DocumentJob succeededJob = await queue.EnqueueAsync(
            job1,
            async (progress, ct) =>
            {
                progress.Report((50, "Working"));
                await Task.Delay(10, ct);
            });

        Assert.Equal(DocumentJobStatus.Succeeded, succeededJob.Status);
        Assert.Equal("out.pdf", succeededJob.ResultPath);

        var job2 = new DocumentJob { Kind = DocumentJobKind.Extract, Title = "Cancelled Extract" };
        Task<DocumentJob> cancelledTask = queue.EnqueueAsync(
            job2,
            async (_, ct) =>
            {
                await Task.Delay(5000, ct);
            });
        queue.Cancel(job2.Id);
        DocumentJob cancelledJob = await cancelledTask;

        Assert.Equal(DocumentJobStatus.Cancelled, cancelledJob.Status);
        Assert.True(queue.GetJobsSnapshot().Count >= 2);
    }
}
