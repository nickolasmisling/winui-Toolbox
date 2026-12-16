using System;
using System.Collections.Generic;

namespace Toolbox.Extension.DocumentStudio.Core;

public sealed class DocumentTemplate
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public DocumentKind DefaultKind { get; init; }
    public IReadOnlyList<DocumentKind> SupportedKinds { get; init; } = Array.Empty<DocumentKind>();
    public string DocumentTitle { get; init; } = string.Empty;
    public string MarkdownContent { get; init; } = string.Empty;
    public List<(string SheetName, string CsvContent)> WorkbookSheets { get; init; } = new();
}

/// <summary>
/// Built-in starter templates for Document Studio: Invoice (DOCX + PDF),
/// Project Status Report (PDF), Sprint Metrics Workbook (XLSX, 2 sheets), and Meeting Notes (DOCX).
/// </summary>
public static class DocumentTemplates
{
    public static IReadOnlyList<DocumentTemplate> All { get; } =
    [
        new DocumentTemplate
        {
            Id = "invoice",
            Name = "Invoice",
            Description = "Client invoice with billing summary and line-item table (DOCX / PDF).",
            DefaultKind = DocumentKind.Pdf,
            SupportedKinds = [DocumentKind.Pdf, DocumentKind.Docx],
            DocumentTitle = "Invoice INV-2026-104",
            MarkdownContent = """
                # INVOICE #INV-2026-104
                Issued: 2026-11-29 | Due: 2026-12-29 | Terms: Net 30

                ## Billed To
                Northwind Systems Inc., 450 Market Street, Suite 900, Seattle, WA 98101

                ## Line Items
                | Description | Qty | Unit Price | Amount |
                | --- | --- | --- | --- |
                | WinUI 3 Plugin Architecture Review | 12 | $180.00 | $2,160.00 |
                | Document Pipeline & OCR Integration | 16 | $180.00 | $2,880.00 |
                | Automated Verification Suite | 6 | $160.00 | $960.00 |

                ## Payment Instructions
                - Wire Transfer: Routing 121000358, Account 8842-1904
                - Please reference INV-2026-104 on all remittances.
                - Total Due: $6,000.00 USD
                """
        },
        new DocumentTemplate
        {
            Id = "status-report",
            Name = "Project Status Report",
            Description = "Executive engineering status update with milestones and risks (PDF).",
            DefaultKind = DocumentKind.Pdf,
            SupportedKinds = [DocumentKind.Pdf, DocumentKind.Docx],
            DocumentTitle = "Project Status Report - Q4 Release",
            MarkdownContent = """
                # Project Status Report: WinUI Toolbox v5
                Reporting Period: Nov 16 - Nov 29, 2026 | Owner: Platform Engineering

                ## Executive Summary
                All core workbench modules and dynamic extension contracts are green. Memory footprint remains under 140 MB with 17 extensions loaded dynamically.

                ## Key Milestones
                | Milestone | Target Date | Status | Owner |
                | --- | --- | --- | --- |
                | Extension Hot-Installer (.tbx) | 2026-11-24 | Complete | Shell Team |
                | Document Studio (PDF/DOCX/XLSX) | 2026-11-29 | In Review | Document Team |
                | Full Regression & UI Smoke | 2026-12-02 | Scheduled | QA Team |

                ## Risks & Mitigations
                - Windows OCR language packs may not be preinstalled on minimal VMs; UI surfaces clear install guidance.
                - Non-WinAnsi glyphs in PDF Type1 output are mapped to '?' with explicit warnings.
                """
        },
        new DocumentTemplate
        {
            Id = "sprint-metrics",
            Name = "Sprint Metrics Workbook",
            Description = "Multi-sheet XLSX workbook with Sprint Summary and Task Breakdown.",
            DefaultKind = DocumentKind.Xlsx,
            SupportedKinds = [DocumentKind.Xlsx],
            DocumentTitle = "Sprint 24 Metrics",
            WorkbookSheets =
            [
                ("Sprint Summary", """
                    Metric,Planned,Completed,CompletionRate,TargetMet,SnapshotDate
                    Story Points,55,52,0.945,true,2026-11-29
                    Bugs Resolved,18,18,1.0,true,2026-11-29
                    PRs Merged,34,31,0.912,true,2026-11-29
                    Code Coverage,85,87.4,1.028,true,2026-11-29
                    """),
                ("Task Breakdown", """
                    TaskId,Title,Owner,Points,Done,DueDate
                    DOC-101,Pure-C# PDF 1.4 Writer,Alex,8,true,2026-11-25
                    DOC-102,OOXML DOCX & XLSX Writers,Priya,8,true,2026-11-26
                    DOC-103,PDF Text & CMap Extractor,Alex,5,true,2026-11-27
                    DOC-104,Windows OCR Adapter,Jordan,5,true,2026-11-28
                    DOC-105,Async Job Queue & History,Priya,3,true,2026-11-29
                    """)
            ]
        },
        new DocumentTemplate
        {
            Id = "meeting-notes",
            Name = "Meeting Notes",
            Description = "Structured engineering sync notes with action items (DOCX).",
            DefaultKind = DocumentKind.Docx,
            SupportedKinds = [DocumentKind.Docx, DocumentKind.Pdf],
            DocumentTitle = "Architecture Sync - 2026-11-29",
            MarkdownContent = """
                # Architecture Sync Notes
                Date: 2026-11-29 | Attendees: Platform, Document Studio, QA

                ## Agenda
                - Review pure-C# WinUI 3 plugin constraints (zero XAML/XBF).
                - Confirm round-trip fidelity for PDF, DOCX, and XLSX.
                - Align on cross-extension handoffs (Data Studio, JSON Schema, File Explorer).

                ## Decisions Made
                - Use standard PDF Type1 fonts (Helvetica, Helvetica-Bold, Courier) for zero-dependency PDF output.
                - Freeze header row and apply date number format (style 2) in generated XLSX sheets.
                - Limit async job queue concurrency to 2 and keep 200-job bounded history.

                ## Action Items
                | Action | Owner | Due |
                | --- | --- | --- |
                | Finalize PDF ToUnicode CMap parser | Document Team | 2026-11-29 |
                | Add DocumentStudio.csproj to solution | Shell Team | 2026-11-29 |
                | Run headless Core + UI smoke suite | QA Team | 2026-11-30 |
                """
        }
    ];

    public static DocumentTemplate FindById(string? id)
    {
        foreach (DocumentTemplate t in All)
        {
            if (string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase))
            {
                return t;
            }
        }
        return All[0];
    }
}
