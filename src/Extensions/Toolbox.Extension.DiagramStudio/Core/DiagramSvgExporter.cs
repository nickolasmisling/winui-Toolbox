using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Toolbox.Extension.DiagramStudio.Core;

/// <summary>
/// Exports any <see cref="DiagramLayoutResult"/> to a clean, self-contained, valid SVG 1.1 vector document
/// with Dark and Light palettes, vector arrowheads, dot-grid background option, and crisp typography.
/// </summary>
public static class DiagramSvgExporter
{
    public static string ExportSvg(DiagramLayoutResult layout, bool isLight = false, bool showGrid = true)
    {
        ArgumentNullException.ThrowIfNull(layout);

        SvgPalette p = isLight ? SvgPalette.Light : SvgPalette.Dark;
        double width = Math.Max(200, Math.Ceiling(layout.Width));
        double height = Math.Max(140, Math.Ceiling(layout.Height));

        var sb = new StringBuilder(4096);
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        sb.AppendLine($"<svg xmlns=\"http://www.w3.org/2000/svg\" version=\"1.1\" width=\"{F(width)}\" height=\"{F(height)}\" viewBox=\"0 0 {F(width)} {F(height)}\">");
        sb.AppendLine("  <defs>");
        sb.AppendLine($"    <marker id=\"arrow-solid\" viewBox=\"0 0 10 10\" refX=\"9\" refY=\"5\" markerWidth=\"7\" markerHeight=\"7\" orient=\"auto-start-reverse\">");
        sb.AppendLine($"      <path d=\"M 0 1.2 L 9.5 5 L 0 8.8 z\" fill=\"{p.EdgeStroke}\" />");
        sb.AppendLine("    </marker>");
        sb.AppendLine($"    <marker id=\"arrow-thick\" viewBox=\"0 0 10 10\" refX=\"9\" refY=\"5\" markerWidth=\"7.5\" markerHeight=\"7.5\" orient=\"auto-start-reverse\">");
        sb.AppendLine($"      <path d=\"M 0 1 L 9.5 5 L 0 9 z\" fill=\"{p.AccentStroke}\" />");
        sb.AppendLine("    </marker>");
        sb.AppendLine($"    <marker id=\"arrow-back\" viewBox=\"0 0 10 10\" refX=\"9\" refY=\"5\" markerWidth=\"7\" markerHeight=\"7\" orient=\"auto-start-reverse\">");
        sb.AppendLine($"      <path d=\"M 0 1.2 L 9.5 5 L 0 8.8 z\" fill=\"{p.BackEdgeStroke}\" />");
        sb.AppendLine("    </marker>");
        if (showGrid)
        {
            sb.AppendLine("    <pattern id=\"dot-grid\" width=\"24\" height=\"24\" patternUnits=\"userSpaceOnUse\">");
            sb.AppendLine($"      <circle cx=\"2\" cy=\"2\" r=\"1.1\" fill=\"{p.GridDot}\" />");
            sb.AppendLine("    </pattern>");
        }
        sb.AppendLine("  </defs>");

        // Background
        sb.AppendLine($"  <rect x=\"0\" y=\"0\" width=\"{F(width)}\" height=\"{F(height)}\" fill=\"{p.CanvasBackground}\" />");
        if (showGrid)
        {
            sb.AppendLine($"  <rect x=\"0\" y=\"0\" width=\"{F(width)}\" height=\"{F(height)}\" fill=\"url(#dot-grid)\" />");
        }

        switch (layout.Kind)
        {
            case DiagramKind.Sequence:
                WriteSequenceSvg(sb, layout, p);
                break;
            case DiagramKind.EntityRelationship:
                WriteErSvg(sb, layout, p);
                break;
            default:
                WriteFlowchartSvg(sb, layout, p);
                break;
        }

        sb.AppendLine("</svg>");
        return sb.ToString();
    }

    // ==================== FLOWCHART SVG ====================

    private static void WriteFlowchartSvg(StringBuilder sb, DiagramLayoutResult layout, SvgPalette p)
    {
        // 1. Subgraph containers
        if (layout.SubgraphBoxes.Count > 0)
        {
            sb.AppendLine("  <g id=\"subgraphs\">");
            foreach (LayoutSubgraphBox sg in layout.SubgraphBoxes)
            {
                string fill = p.SubgraphFills[sg.ColorIndex % p.SubgraphFills.Length];
                string stroke = p.SubgraphStrokes[sg.ColorIndex % p.SubgraphStrokes.Length];
                sb.AppendLine($"    <rect x=\"{F(sg.X)}\" y=\"{F(sg.Y)}\" width=\"{F(sg.Width)}\" height=\"{F(sg.Height)}\" rx=\"10\" ry=\"10\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"1.4\" stroke-dasharray=\"6 4\" />");
                sb.AppendLine($"    <text x=\"{F(sg.X + 14)}\" y=\"{F(sg.Y + 23)}\" fill=\"{stroke}\" font-family=\"Segoe UI, system-ui, sans-serif\" font-size=\"12\" font-weight=\"700\">{Esc(sg.Title)}</text>");
            }
            sb.AppendLine("  </g>");
        }

        // 2. Edges
        sb.AppendLine("  <g id=\"edges\">");
        foreach (LayoutEdge edge in layout.Edges)
        {
            if (edge.Points.Count < 2) continue;

            string pts = string.Join(" ", edge.Points.Select(pt => $"{F(pt.X)},{F(pt.Y)}"));
            string stroke = edge.IsBackEdge
                ? p.BackEdgeStroke
                : (edge.Style == EdgeStyle.Thick ? p.AccentStroke : p.EdgeStroke);
            string strokeW = edge.Style == EdgeStyle.Thick ? "2.6" : "1.8";
            string dashAttr = edge.Style == EdgeStyle.Dashed ? " stroke-dasharray=\"6 4\"" : string.Empty;
            string markerUrl = edge.IsBackEdge
                ? "url(#arrow-back)"
                : (edge.Style == EdgeStyle.Thick ? "url(#arrow-thick)" : "url(#arrow-solid)");
            string markerAttr = edge.HasArrowHead ? $" marker-end=\"{markerUrl}\"" : string.Empty;

            sb.AppendLine($"    <polyline points=\"{pts}\" fill=\"none\" stroke=\"{stroke}\" stroke-width=\"{strokeW}\" stroke-linejoin=\"round\" stroke-linecap=\"round\"{dashAttr}{markerAttr} />");

            if (!string.IsNullOrWhiteSpace(edge.Label))
            {
                WriteLabelPill(sb, edge.Label, edge.LabelPos.X, edge.LabelPos.Y, p.LabelPillFill, p.LabelPillStroke, p.SecondaryText);
            }
        }
        sb.AppendLine("  </g>");

        // 3. Nodes
        sb.AppendLine("  <g id=\"nodes\">");
        foreach (LayoutNode node in layout.Nodes)
        {
            (string fill, string stroke) = p.GetNodeColors(node.Shape);

            switch (node.Shape)
            {
                case NodeShape.Diamond:
                {
                    string pts = $"{F(node.CenterX)},{F(node.Y)} {F(node.Right)},{F(node.CenterY)} {F(node.CenterX)},{F(node.Bottom)} {F(node.X)},{F(node.CenterY)}";
                    sb.AppendLine($"    <polygon points=\"{pts}\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"1.8\" stroke-linejoin=\"round\" />");
                    break;
                }
                case NodeShape.Hexagon:
                {
                    double indent = Math.Min(20.0, node.Width * 0.16);
                    string pts = $"{F(node.X + indent)},{F(node.Y)} {F(node.Right - indent)},{F(node.Y)} {F(node.Right)},{F(node.CenterY)} {F(node.Right - indent)},{F(node.Bottom)} {F(node.X + indent)},{F(node.Bottom)} {F(node.X)},{F(node.CenterY)}";
                    sb.AppendLine($"    <polygon points=\"{pts}\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"1.8\" stroke-linejoin=\"round\" />");
                    break;
                }
                case NodeShape.Cylinder:
                {
                    double rx = node.Width / 2.0;
                    double ry = 9.0;
                    double bodyTop = node.Y + ry;
                    double bodyBot = node.Bottom - ry;
                    double bodyH = Math.Max(10.0, bodyBot - bodyTop);
                    sb.AppendLine($"    <ellipse cx=\"{F(node.CenterX)}\" cy=\"{F(bodyBot)}\" rx=\"{F(rx)}\" ry=\"{F(ry)}\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"1.8\" />");
                    sb.AppendLine($"    <rect x=\"{F(node.X)}\" y=\"{F(bodyTop)}\" width=\"{F(node.Width)}\" height=\"{F(bodyH)}\" fill=\"{fill}\" stroke=\"none\" />");
                    sb.AppendLine($"    <line x1=\"{F(node.X)}\" y1=\"{F(bodyTop)}\" x2=\"{F(node.X)}\" y2=\"{F(bodyBot)}\" stroke=\"{stroke}\" stroke-width=\"1.8\" />");
                    sb.AppendLine($"    <line x1=\"{F(node.Right)}\" y1=\"{F(bodyTop)}\" x2=\"{F(node.Right)}\" y2=\"{F(bodyBot)}\" stroke=\"{stroke}\" stroke-width=\"1.8\" />");
                    sb.AppendLine($"    <ellipse cx=\"{F(node.CenterX)}\" cy=\"{F(bodyTop)}\" rx=\"{F(rx)}\" ry=\"{F(ry)}\" fill=\"{p.CylinderCapFill}\" stroke=\"{stroke}\" stroke-width=\"1.8\" />");
                    break;
                }
                case NodeShape.Stadium:
                {
                    double r = node.Height / 2.0;
                    sb.AppendLine($"    <rect x=\"{F(node.X)}\" y=\"{F(node.Y)}\" width=\"{F(node.Width)}\" height=\"{F(node.Height)}\" rx=\"{F(r)}\" ry=\"{F(r)}\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"1.8\" />");
                    break;
                }
                case NodeShape.Rounded:
                    sb.AppendLine($"    <rect x=\"{F(node.X)}\" y=\"{F(node.Y)}\" width=\"{F(node.Width)}\" height=\"{F(node.Height)}\" rx=\"12\" ry=\"12\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"1.8\" />");
                    break;
                default:
                    sb.AppendLine($"    <rect x=\"{F(node.X)}\" y=\"{F(node.Y)}\" width=\"{F(node.Width)}\" height=\"{F(node.Height)}\" rx=\"5\" ry=\"5\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"1.8\" />");
                    break;
            }

            double textCenterY = node.Shape == NodeShape.Cylinder ? node.CenterY + 4.0 : node.CenterY;
            WriteCenteredMultilineText(sb, node.Label, node.CenterX, textCenterY, p.PrimaryText, 12.5, "600");
        }
        sb.AppendLine("  </g>");
    }

    // ==================== SEQUENCE SVG ====================

    private static void WriteSequenceSvg(StringBuilder sb, DiagramLayoutResult layout, SvgPalette p)
    {
        // 1. Vertical lifelines
        sb.AppendLine("  <g id=\"lifelines\">");
        foreach (LayoutSequenceLifeline ll in layout.SequenceLifelines)
        {
            sb.AppendLine($"    <line x1=\"{F(ll.LifelineX)}\" y1=\"{F(ll.LifelineTopY)}\" x2=\"{F(ll.LifelineX)}\" y2=\"{F(ll.LifelineBottomY)}\" stroke=\"{p.LifelineStroke}\" stroke-width=\"1.6\" stroke-dasharray=\"5 5\" />");
        }
        sb.AppendLine("  </g>");

        // 2. Participant top & bottom header cards
        sb.AppendLine("  <g id=\"participants\">");
        foreach (LayoutSequenceLifeline ll in layout.SequenceLifelines)
        {
            string accent = p.HeaderAccents[ll.ColorIndex % p.HeaderAccents.Length];
            WriteParticipantCard(sb, ll.BoxX, ll.BoxY, ll.BoxWidth, ll.BoxHeight, ll.Label, ll.IsActor, p.NodeFill, accent, p.PrimaryText);
            WriteParticipantCard(sb, ll.BoxX, ll.LifelineBottomY, ll.BoxWidth, ll.BoxHeight, ll.Label, ll.IsActor, p.NodeFill, accent, p.PrimaryText);
        }
        sb.AppendLine("  </g>");

        // 3. Messages & Notes
        sb.AppendLine("  <g id=\"messages\">");
        foreach (LayoutSequenceArrow arrow in layout.SequenceArrows)
        {
            if (arrow.IsNote)
            {
                sb.AppendLine($"    <rect x=\"{F(arrow.NoteX)}\" y=\"{F(arrow.NoteY)}\" width=\"{F(arrow.NoteWidth)}\" height=\"{F(arrow.NoteHeight)}\" rx=\"6\" ry=\"6\" fill=\"{p.NoteFill}\" stroke=\"{p.NoteStroke}\" stroke-width=\"1.4\" />");
                WriteCenteredMultilineText(sb, arrow.Label, arrow.LabelPos.X, arrow.LabelPos.Y, p.NoteText, 11.5, "600");
                continue;
            }

            if (arrow.Points.Count < 2) continue;
            string pts = string.Join(" ", arrow.Points.Select(pt => $"{F(pt.X)},{F(pt.Y)}"));
            string dashAttr = arrow.Style == EdgeStyle.Dashed ? " stroke-dasharray=\"6 4\"" : string.Empty;
            string stroke = arrow.Style == EdgeStyle.Dashed ? p.EdgeStroke : p.AccentStroke;
            string marker = arrow.Style == EdgeStyle.Dashed ? "url(#arrow-solid)" : "url(#arrow-thick)";

            sb.AppendLine($"    <polyline points=\"{pts}\" fill=\"none\" stroke=\"{stroke}\" stroke-width=\"1.9\" stroke-linejoin=\"round\"{dashAttr} marker-end=\"{marker}\" />");

            if (!string.IsNullOrWhiteSpace(arrow.Label))
            {
                WriteLabelPill(sb, arrow.Label, arrow.LabelPos.X, arrow.LabelPos.Y, p.LabelPillFill, p.LabelPillStroke, p.PrimaryText);
            }
        }
        sb.AppendLine("  </g>");
    }

    private static void WriteParticipantCard(
        StringBuilder sb,
        double x,
        double y,
        double w,
        double h,
        string label,
        bool isActor,
        string fill,
        string accent,
        string textColor)
    {
        double rx = isActor ? h / 2.0 : 8.0;
        sb.AppendLine($"    <rect x=\"{F(x)}\" y=\"{F(y)}\" width=\"{F(w)}\" height=\"{F(h)}\" rx=\"{F(rx)}\" ry=\"{F(rx)}\" fill=\"{fill}\" stroke=\"{accent}\" stroke-width=\"1.8\" />");
        WriteCenteredMultilineText(sb, label, x + (w / 2.0), y + (h / 2.0), textColor, 12.5, "600");
    }

    // ==================== ER DIAGRAM SVG ====================

    private static void WriteErSvg(StringBuilder sb, DiagramLayoutResult layout, SvgPalette p)
    {
        // 1. Relationship links
        sb.AppendLine("  <g id=\"er-links\">");
        foreach (LayoutErLink link in layout.ErLinks)
        {
            if (link.Points.Count < 2) continue;
            string pts = string.Join(" ", link.Points.Select(pt => $"{F(pt.X)},{F(pt.Y)}"));
            string dashAttr = link.IsIdentifying ? string.Empty : " stroke-dasharray=\"6 4\"";
            sb.AppendLine($"    <polyline points=\"{pts}\" fill=\"none\" stroke=\"{p.EdgeStroke}\" stroke-width=\"1.8\" stroke-linejoin=\"round\"{dashAttr} />");

            WriteLabelPill(sb, FormatCardinality(link.LeftSymbol), link.LeftCardinalityPos.X, link.LeftCardinalityPos.Y, p.BadgeFill, p.EdgeStroke, p.AccentStroke, fontSize: 10.5);
            WriteLabelPill(sb, FormatCardinality(link.RightSymbol), link.RightCardinalityPos.X, link.RightCardinalityPos.Y, p.BadgeFill, p.EdgeStroke, p.AccentStroke, fontSize: 10.5);

            if (!string.IsNullOrWhiteSpace(link.Label))
            {
                WriteLabelPill(sb, link.Label, link.LabelPos.X, link.LabelPos.Y, p.LabelPillFill, p.LabelPillStroke, p.SecondaryText);
            }
        }
        sb.AppendLine("  </g>");

        // 2. Entity cards
        sb.AppendLine("  <g id=\"er-entities\">");
        foreach (LayoutErBox box in layout.ErBoxes)
        {
            string accent = p.HeaderAccents[box.ColorIndex % p.HeaderAccents.Length];
            sb.AppendLine($"    <rect x=\"{F(box.X)}\" y=\"{F(box.Y)}\" width=\"{F(box.Width)}\" height=\"{F(box.Height)}\" rx=\"8\" ry=\"8\" fill=\"{p.NodeFill}\" stroke=\"{accent}\" stroke-width=\"1.8\" />");
            sb.AppendLine($"    <rect x=\"{F(box.X)}\" y=\"{F(box.Y)}\" width=\"{F(box.Width)}\" height=\"{F(box.HeaderHeight)}\" rx=\"8\" ry=\"8\" fill=\"{p.ErHeaderFill}\" />");
            sb.AppendLine($"    <rect x=\"{F(box.X)}\" y=\"{F(box.Y + box.HeaderHeight - 8)}\" width=\"{F(box.Width)}\" height=\"8\" fill=\"{p.ErHeaderFill}\" />");
            sb.AppendLine($"    <line x1=\"{F(box.X)}\" y1=\"{F(box.Y + box.HeaderHeight)}\" x2=\"{F(box.Right)}\" y2=\"{F(box.Y + box.HeaderHeight)}\" stroke=\"{accent}\" stroke-width=\"1.2\" />");
            sb.AppendLine($"    <text x=\"{F(box.CenterX)}\" y=\"{F(box.Y + (box.HeaderHeight / 2.0) + 4.5)}\" text-anchor=\"middle\" fill=\"{p.PrimaryText}\" font-family=\"Segoe UI, system-ui, sans-serif\" font-size=\"13\" font-weight=\"700\">{Esc(box.Name)}</text>");

            if (box.Attributes.Count == 0)
            {
                double rowY = box.Y + box.HeaderHeight + 18.0;
                sb.AppendLine($"    <text x=\"{F(box.CenterX)}\" y=\"{F(rowY)}\" text-anchor=\"middle\" fill=\"{p.SecondaryText}\" font-family=\"Segoe UI, sans-serif\" font-size=\"11\" font-style=\"italic\">(no attributes)</text>");
            }
            else
            {
                for (int i = 0; i < box.Attributes.Count; i++)
                {
                    ErAttribute attr = box.Attributes[i];
                    double rowTop = box.Y + box.HeaderHeight + (i * box.RowHeight) + 4.0;
                    double baseline = rowTop + 17.0;

                    if (i % 2 == 1)
                    {
                        sb.AppendLine($"    <rect x=\"{F(box.X + 2)}\" y=\"{F(rowTop)}\" width=\"{F(box.Width - 4)}\" height=\"{F(box.RowHeight)}\" fill=\"{p.ZebraFill}\" />");
                    }

                    double textX = box.X + 12.0;
                    if (attr.IsPrimaryKey)
                    {
                        WriteKeyBadge(sb, textX, rowTop + 4.0, "PK", p.PkFill, p.PkText);
                        textX += 30.0;
                    }
                    if (attr.IsForeignKey)
                    {
                        WriteKeyBadge(sb, textX, rowTop + 4.0, "FK", p.FkFill, p.FkText);
                        textX += 30.0;
                    }
                    if (attr.IsUnique)
                    {
                        WriteKeyBadge(sb, textX, rowTop + 4.0, "UK", p.UkFill, p.UkText);
                        textX += 30.0;
                    }

                    sb.AppendLine($"    <text x=\"{F(textX)}\" y=\"{F(baseline)}\" fill=\"{p.PrimaryText}\" font-family=\"Cascadia Mono, Consolas, monospace\" font-size=\"11.5\" font-weight=\"600\">{Esc(attr.Name)}</text>");
                    sb.AppendLine($"    <text x=\"{F(box.Right - 12)}\" y=\"{F(baseline)}\" text-anchor=\"end\" fill=\"{p.SecondaryText}\" font-family=\"Cascadia Mono, Consolas, monospace\" font-size=\"11\">{Esc(attr.Type)}</text>");
                }
            }
        }
        sb.AppendLine("  </g>");
    }

    private static void WriteKeyBadge(StringBuilder sb, double x, double y, string label, string fill, string textColor)
    {
        sb.AppendLine($"    <rect x=\"{F(x)}\" y=\"{F(y)}\" width=\"24\" height=\"16\" rx=\"3\" ry=\"3\" fill=\"{fill}\" />");
        sb.AppendLine($"    <text x=\"{F(x + 12)}\" y=\"{F(y + 11.5)}\" text-anchor=\"middle\" fill=\"{textColor}\" font-family=\"Segoe UI, sans-serif\" font-size=\"9.5\" font-weight=\"700\">{Esc(label)}</text>");
    }

    private static void WriteLabelPill(
        StringBuilder sb,
        string label,
        double cx,
        double cy,
        string fill,
        string stroke,
        string textColor,
        double fontSize = 11.0)
    {
        double w = Math.Max(26.0, (label.Length * (fontSize * 0.62)) + 16.0);
        double h = fontSize + 10.0;
        double x = cx - (w / 2.0);
        double y = cy - (h / 2.0);

        sb.AppendLine($"    <rect x=\"{F(x)}\" y=\"{F(y)}\" width=\"{F(w)}\" height=\"{F(h)}\" rx=\"10\" ry=\"10\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"1\" />");
        sb.AppendLine($"    <text x=\"{F(cx)}\" y=\"{F(cy + (fontSize * 0.35))}\" text-anchor=\"middle\" fill=\"{textColor}\" font-family=\"Segoe UI, system-ui, sans-serif\" font-size=\"{F(fontSize)}\" font-weight=\"600\">{Esc(label)}</text>");
    }

    private static void WriteCenteredMultilineText(
        StringBuilder sb,
        string text,
        double cx,
        double cy,
        string fill,
        double fontSize,
        string fontWeight)
    {
        string[] lines = (text ?? string.Empty).Split('\n');
        double lineHeight = fontSize + 4.5;
        double startY = cy - (((lines.Length - 1) * lineHeight) / 2.0) + (fontSize * 0.36);

        sb.Append($"    <text x=\"{F(cx)}\" y=\"{F(startY)}\" text-anchor=\"middle\" fill=\"{fill}\" font-family=\"Segoe UI, system-ui, sans-serif\" font-size=\"{F(fontSize)}\" font-weight=\"{fontWeight}\">");
        for (int i = 0; i < lines.Length; i++)
        {
            if (i == 0)
            {
                sb.Append(Esc(lines[i]));
            }
            else
            {
                sb.Append($"<tspan x=\"{F(cx)}\" dy=\"{F(lineHeight)}\">{Esc(lines[i])}</tspan>");
            }
        }
        sb.AppendLine("</text>");
    }

    public static string FormatCardinality(string symbol) => symbol switch
    {
        "||" => "1",
        "|o" or "o|" => "0..1",
        "}o" or "o{" => "0..*",
        "}|" or "|{" => "1..*",
        _ => symbol
    };

    private static string F(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Esc(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("'", "&apos;", StringComparison.Ordinal);
    }

    private sealed class SvgPalette
    {
        public string CanvasBackground { get; init; } = string.Empty;
        public string GridDot { get; init; } = string.Empty;
        public string NodeFill { get; init; } = string.Empty;
        public string CylinderCapFill { get; init; } = string.Empty;
        public string PrimaryText { get; init; } = string.Empty;
        public string SecondaryText { get; init; } = string.Empty;
        public string EdgeStroke { get; init; } = string.Empty;
        public string AccentStroke { get; init; } = string.Empty;
        public string BackEdgeStroke { get; init; } = string.Empty;
        public string LifelineStroke { get; init; } = string.Empty;
        public string LabelPillFill { get; init; } = string.Empty;
        public string LabelPillStroke { get; init; } = string.Empty;
        public string NoteFill { get; init; } = string.Empty;
        public string NoteStroke { get; init; } = string.Empty;
        public string NoteText { get; init; } = string.Empty;
        public string ErHeaderFill { get; init; } = string.Empty;
        public string ZebraFill { get; init; } = string.Empty;
        public string BadgeFill { get; init; } = string.Empty;
        public string PkFill { get; init; } = string.Empty;
        public string PkText { get; init; } = string.Empty;
        public string FkFill { get; init; } = string.Empty;
        public string FkText { get; init; } = string.Empty;
        public string UkFill { get; init; } = string.Empty;
        public string UkText { get; init; } = string.Empty;
        public string[] SubgraphFills { get; init; } = Array.Empty<string>();
        public string[] SubgraphStrokes { get; init; } = Array.Empty<string>();
        public string[] HeaderAccents { get; init; } = Array.Empty<string>();
        public Func<NodeShape, (string Fill, string Stroke)> GetNodeColors { get; init; } = _ => ("#26262C", "#4CC2FF");

        public static SvgPalette Dark { get; } = new()
        {
            CanvasBackground = "#18191D",
            GridDot = "#2C2E36",
            NodeFill = "#242731",
            CylinderCapFill = "#2C3140",
            PrimaryText = "#F3F5F9",
            SecondaryText = "#B4B9C6",
            EdgeStroke = "#8A94A8",
            AccentStroke = "#4CC2FF",
            BackEdgeStroke = "#F5A623",
            LifelineStroke = "#5B6478",
            LabelPillFill = "#1F222B",
            LabelPillStroke = "#3E4454",
            NoteFill = "#332B1A",
            NoteStroke = "#D29922",
            NoteText = "#FCE09B",
            ErHeaderFill = "#2B303E",
            ZebraFill = "#20232C",
            BadgeFill = "#1C222D",
            PkFill = "#423315",
            PkText = "#FCD34D",
            FkFill = "#16324A",
            FkText = "#76D1FF",
            UkFill = "#35214A",
            UkText = "#D6A8FF",
            SubgraphFills = ["#1D2534", "#271F33", "#1A2B28", "#2E251B"],
            SubgraphStrokes = ["#4CC2FF", "#C084FC", "#4ADE80", "#FBBF24"],
            HeaderAccents = ["#4CC2FF", "#C084FC", "#4ADE80", "#FBBF24", "#FB7185"],
            GetNodeColors = shape => shape switch
            {
                NodeShape.Diamond => ("#2F261A", "#FBBF24"),
                NodeShape.Cylinder => ("#1B2B2B", "#2DD4BF"),
                NodeShape.Hexagon => ("#2A2036", "#C084FC"),
                NodeShape.Stadium => ("#1A2B22", "#4ADE80"),
                NodeShape.Rounded => ("#1D283A", "#60A5FA"),
                _ => ("#242731", "#4CC2FF")
            }
        };

        public static SvgPalette Light { get; } = new()
        {
            CanvasBackground = "#F8F9FC",
            GridDot = "#D9DEE8",
            NodeFill = "#FFFFFF",
            CylinderCapFill = "#EBF7F5",
            PrimaryText = "#181B22",
            SecondaryText = "#525B6B",
            EdgeStroke = "#637086",
            AccentStroke = "#0067C0",
            BackEdgeStroke = "#C26D00",
            LifelineStroke = "#98A4B8",
            LabelPillFill = "#FFFFFF",
            LabelPillStroke = "#CBD3E1",
            NoteFill = "#FFF7E0",
            NoteStroke = "#D99B00",
            NoteText = "#734B00",
            ErHeaderFill = "#EEF3FA",
            ZebraFill = "#F5F7FB",
            BadgeFill = "#EEF5FC",
            PkFill = "#FEF3C7",
            PkText = "#92400E",
            FkFill = "#DBEAFE",
            FkText = "#1E40AF",
            UkFill = "#F3E8FF",
            UkText = "#6B21A8",
            SubgraphFills = ["#EDF5FF", "#F6F0FF", "#ECFDF5", "#FFF7ED"],
            SubgraphStrokes = ["#0067C0", "#7C3AED", "#0F7B45", "#C26D00"],
            HeaderAccents = ["#0067C0", "#7C3AED", "#0F7B45", "#C26D00", "#BE123C"],
            GetNodeColors = shape => shape switch
            {
                NodeShape.Diamond => ("#FFFBEB", "#D97706"),
                NodeShape.Cylinder => ("#F0FDFA", "#0D9488"),
                NodeShape.Hexagon => ("#FAF5FF", "#7C3AED"),
                NodeShape.Stadium => ("#F0FDF4", "#15803D"),
                NodeShape.Rounded => ("#EFF6FF", "#2563EB"),
                _ => ("#FFFFFF", "#0067C0")
            }
        };
    }
}
