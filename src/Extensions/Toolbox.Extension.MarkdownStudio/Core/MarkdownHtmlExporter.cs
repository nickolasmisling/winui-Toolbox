using System;
using System.Collections.Generic;
using System.Net;
using System.Text;

namespace Toolbox.Extension.MarkdownStudio.Core;

/// <summary>
/// Exports a parsed <see cref="MarkdownDocument"/> to a clean, standalone, dark/light adaptive HTML5 document
/// or clean semantic HTML body markup.
/// </summary>
public static class MarkdownHtmlExporter
{
    public static string ExportDocument(string? markdown, string title = "Markdown Document")
    {
        return ExportDocument(MarkdownParser.Parse(markdown), title);
    }

    public static string ExportDocument(MarkdownDocument document, string title = "Markdown Document")
    {
        ArgumentNullException.ThrowIfNull(document);

        string safeTitle = EscapeHtml(string.IsNullOrWhiteSpace(title) ? "Markdown Document" : title.Trim());
        string body = ExportBodyHtml(document);

        var sb = new StringBuilder(body.Length + 2048);
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"en\">");
        sb.AppendLine("<head>");
        sb.AppendLine("  <meta charset=\"utf-8\" />");
        sb.AppendLine("  <meta name=\"viewport\" content=\"width=device-width, initial-scale=1\" />");
        sb.AppendLine($"  <title>{safeTitle}</title>");
        sb.AppendLine("  <style>");
        sb.AppendLine("    :root {");
        sb.AppendLine("      color-scheme: light dark;");
        sb.AppendLine("      --bg: #ffffff;");
        sb.AppendLine("      --surface: #f6f8fa;");
        sb.AppendLine("      --surface-header: #eef1f5;");
        sb.AppendLine("      --border: #d8dee4;");
        sb.AppendLine("      --text: #1f2328;");
        sb.AppendLine("      --muted: #59636e;");
        sb.AppendLine("      --accent: #0969da;");
        sb.AppendLine("      --code-text: #953800;");
        sb.AppendLine("      --code-bg: rgba(175, 184, 193, 0.22);");
        sb.AppendLine("      --quote-bg: rgba(9, 105, 218, 0.05);");
        sb.AppendLine("    }");
        sb.AppendLine("    @media (prefers-color-scheme: dark) {");
        sb.AppendLine("      :root {");
        sb.AppendLine("        --bg: #18181b;");
        sb.AppendLine("        --surface: #222226;");
        sb.AppendLine("        --surface-header: #2a2a30;");
        sb.AppendLine("        --border: #3a3a42;");
        sb.AppendLine("        --text: #ececef;");
        sb.AppendLine("        --muted: #a1a1aa;");
        sb.AppendLine("        --accent: #4cc2ff;");
        sb.AppendLine("        --code-text: #ffcb8b;");
        sb.AppendLine("        --code-bg: rgba(110, 118, 129, 0.28);");
        sb.AppendLine("        --quote-bg: rgba(76, 194, 255, 0.08);");
        sb.AppendLine("      }");
        sb.AppendLine("    }");
        sb.AppendLine("    * { box-sizing: border-box; }");
        sb.AppendLine("    body {");
        sb.AppendLine("      margin: 0;");
        sb.AppendLine("      padding: 2.25rem 1.5rem;");
        sb.AppendLine("      background: var(--bg);");
        sb.AppendLine("      color: var(--text);");
        sb.AppendLine("      font-family: 'Segoe UI Variable', 'Segoe UI', -apple-system, BlinkMacSystemFont, Roboto, sans-serif;");
        sb.AppendLine("      font-size: 15px;");
        sb.AppendLine("      line-height: 1.65;");
        sb.AppendLine("    }");
        sb.AppendLine("    main.markdown-body { max-width: 860px; margin: 0 auto; }");
        sb.AppendLine("    h1, h2, h3, h4, h5, h6 { margin-top: 1.5em; margin-bottom: 0.55em; font-weight: 600; line-height: 1.25; }");
        sb.AppendLine("    h1 { font-size: 2rem; padding-bottom: 0.35rem; border-bottom: 1px solid var(--border); }");
        sb.AppendLine("    h2 { font-size: 1.5rem; padding-bottom: 0.28rem; border-bottom: 1px solid var(--border); }");
        sb.AppendLine("    h3 { font-size: 1.22rem; }");
        sb.AppendLine("    h4 { font-size: 1.05rem; }");
        sb.AppendLine("    h5, h6 { font-size: 0.95rem; color: var(--muted); }");
        sb.AppendLine("    p { margin: 0 0 1em; }");
        sb.AppendLine("    a { color: var(--accent); text-decoration: none; }");
        sb.AppendLine("    a:hover { text-decoration: underline; }");
        sb.AppendLine("    del { color: var(--muted); }");
        sb.AppendLine("    code {");
        sb.AppendLine("      font-family: 'Cascadia Mono', 'Cascadia Code', Consolas, 'Courier New', monospace;");
        sb.AppendLine("      font-size: 0.9em;");
        sb.AppendLine("      background: var(--code-bg);");
        sb.AppendLine("      color: var(--code-text);");
        sb.AppendLine("      padding: 0.14em 0.38em;");
        sb.AppendLine("      border-radius: 4px;");
        sb.AppendLine("    }");
        sb.AppendLine("    .code-card {");
        sb.AppendLine("      margin: 1rem 0;");
        sb.AppendLine("      border: 1px solid var(--border);");
        sb.AppendLine("      border-radius: 8px;");
        sb.AppendLine("      overflow: hidden;");
        sb.AppendLine("      background: var(--surface);");
        sb.AppendLine("    }");
        sb.AppendLine("    .code-card-header {");
        sb.AppendLine("      padding: 0.4rem 0.85rem;");
        sb.AppendLine("      background: var(--surface-header);");
        sb.AppendLine("      border-bottom: 1px solid var(--border);");
        sb.AppendLine("      font-family: 'Cascadia Mono', Consolas, monospace;");
        sb.AppendLine("      font-size: 0.78rem;");
        sb.AppendLine("      font-weight: 600;");
        sb.AppendLine("      letter-spacing: 0.04em;");
        sb.AppendLine("      text-transform: uppercase;");
        sb.AppendLine("      color: var(--muted);");
        sb.AppendLine("    }");
        sb.AppendLine("    .code-card pre { margin: 0; padding: 0.9rem 1rem; overflow-x: auto; }");
        sb.AppendLine("    .code-card pre code { background: transparent; color: var(--text); padding: 0; font-size: 0.88rem; }");
        sb.AppendLine("    blockquote {");
        sb.AppendLine("      margin: 1rem 0;");
        sb.AppendLine("      padding: 0.65rem 1rem;");
        sb.AppendLine("      border-left: 3.5px solid var(--accent);");
        sb.AppendLine("      background: var(--quote-bg);");
        sb.AppendLine("      border-radius: 0 6px 6px 0;");
        sb.AppendLine("      color: var(--muted);");
        sb.AppendLine("    }");
        sb.AppendLine("    blockquote > :last-child { margin-bottom: 0; }");
        sb.AppendLine("    ul, ol { margin: 0 0 1rem; padding-left: 1.65rem; }");
        sb.AppendLine("    li { margin: 0.25rem 0; }");
        sb.AppendLine("    ul.task-list { list-style: none; padding-left: 0.25rem; }");
        sb.AppendLine("    li.task-item { display: flex; align-items: baseline; gap: 0.5rem; }");
        sb.AppendLine("    li.task-item.done { color: var(--muted); text-decoration: line-through; }");
        sb.AppendLine("    table { width: 100%; border-collapse: collapse; margin: 1rem 0; border: 1px solid var(--border); }");
        sb.AppendLine("    th, td { padding: 0.55rem 0.75rem; border: 1px solid var(--border); }");
        sb.AppendLine("    thead th { background: var(--surface-header); font-weight: 600; }");
        sb.AppendLine("    tbody tr:nth-child(even) { background: var(--surface); }");
        sb.AppendLine("    hr { border: 0; border-top: 1px solid var(--border); margin: 1.5rem 0; }");
        sb.AppendLine("  </style>");
        sb.AppendLine("</head>");
        sb.AppendLine("<body>");
        sb.AppendLine("  <main class=\"markdown-body\">");
        sb.Append(body);
        sb.AppendLine("  </main>");
        sb.AppendLine("</body>");
        sb.AppendLine("</html>");
        return sb.ToString();
    }

    public static string ExportBodyHtml(string? markdown)
    {
        return ExportBodyHtml(MarkdownParser.Parse(markdown));
    }

    public static string ExportBodyHtml(MarkdownDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var sb = new StringBuilder();
        RenderBlocks(document.Blocks, sb, indentLevel: 2);
        return sb.ToString();
    }

    private static void RenderBlocks(IReadOnlyList<MarkdownBlock> blocks, StringBuilder sb, int indentLevel)
    {
        string indent = new(' ', indentLevel * 2);

        foreach (MarkdownBlock block in blocks)
        {
            switch (block)
            {
                case HeadingBlock h:
                {
                    int lvl = Math.Clamp(h.Level, 1, 6);
                    sb.Append(indent)
                      .Append($"<h{lvl} id=\"{EscapeHtml(h.AnchorId)}\">");
                    RenderInlines(h.Inlines, sb);
                    sb.AppendLine($"</h{lvl}>");
                    break;
                }

                case ParagraphBlock p:
                {
                    sb.Append(indent).Append("<p>");
                    RenderInlines(p.Inlines, sb);
                    sb.AppendLine("</p>");
                    break;
                }

                case CodeBlock code:
                {
                    string lang = string.IsNullOrWhiteSpace(code.Language) ? "text" : code.Language.Trim();
                    string safeLang = EscapeHtml(lang);
                    sb.Append(indent).AppendLine("<div class=\"code-card\">");
                    sb.Append(indent).AppendLine($"  <div class=\"code-card-header\">{safeLang}</div>");
                    sb.Append(indent).Append($"  <pre><code class=\"language-{safeLang}\">");
                    sb.Append(EscapeHtml(code.Code));
                    sb.AppendLine("</code></pre>");
                    sb.Append(indent).AppendLine("</div>");
                    break;
                }

                case BlockquoteBlock bq:
                {
                    sb.Append(indent).AppendLine("<blockquote>");
                    RenderBlocks(bq.Children, sb, indentLevel + 1);
                    sb.Append(indent).AppendLine("</blockquote>");
                    break;
                }

                case ListBlock list:
                {
                    bool hasTasks = false;
                    foreach (ListItemBlock item in list.Items)
                    {
                        if (item.IsTaskItem)
                        {
                            hasTasks = true;
                            break;
                        }
                    }

                    string tag = list.IsOrdered ? "ol" : "ul";
                    string attrs = list.IsOrdered && list.StartNumber != 1
                        ? $" start=\"{list.StartNumber}\""
                        : (!list.IsOrdered && hasTasks ? " class=\"task-list\"" : string.Empty);

                    sb.Append(indent).AppendLine($"<{tag}{attrs}>");
                    foreach (ListItemBlock item in list.Items)
                    {
                        string padStyle = item.IndentLevel > 0 ? $" style=\"margin-left: {item.IndentLevel * 1.25:0.##}rem;\"" : string.Empty;
                        if (item.IsTaskItem)
                        {
                            string itemClass = item.IsChecked ? "task-item done" : "task-item";
                            string checkedAttr = item.IsChecked ? " checked" : string.Empty;
                            sb.Append(indent)
                              .Append($"  <li class=\"{itemClass}\"{padStyle}><input type=\"checkbox\" disabled{checkedAttr} /><span>");
                            RenderInlines(item.Inlines, sb);
                            sb.AppendLine("</span></li>");
                        }
                        else
                        {
                            sb.Append(indent).Append($"  <li{padStyle}>");
                            RenderInlines(item.Inlines, sb);
                            sb.AppendLine("</li>");
                        }
                    }
                    sb.Append(indent).AppendLine($"</{tag}>");
                    break;
                }

                case TableBlock table:
                {
                    sb.Append(indent).AppendLine("<table>");
                    sb.Append(indent).AppendLine("  <thead>");
                    sb.Append(indent).AppendLine("    <tr>");
                    for (int c = 0; c < table.Headers.Count; c++)
                    {
                        string align = c < table.Alignments.Count ? AlignmentAttr(table.Alignments[c]) : string.Empty;
                        sb.Append(indent).Append($"      <th{align}>");
                        RenderInlines(table.Headers[c], sb);
                        sb.AppendLine("</th>");
                    }
                    sb.Append(indent).AppendLine("    </tr>");
                    sb.Append(indent).AppendLine("  </thead>");

                    if (table.Rows.Count > 0)
                    {
                        sb.Append(indent).AppendLine("  <tbody>");
                        foreach (IReadOnlyList<IReadOnlyList<MarkdownInline>> row in table.Rows)
                        {
                            sb.Append(indent).AppendLine("    <tr>");
                            for (int c = 0; c < row.Count; c++)
                            {
                                string align = c < table.Alignments.Count ? AlignmentAttr(table.Alignments[c]) : string.Empty;
                                sb.Append(indent).Append($"      <td{align}>");
                                RenderInlines(row[c], sb);
                                sb.AppendLine("</td>");
                            }
                            sb.Append(indent).AppendLine("    </tr>");
                        }
                        sb.Append(indent).AppendLine("  </tbody>");
                    }

                    sb.Append(indent).AppendLine("</table>");
                    break;
                }

                case HorizontalRuleBlock:
                {
                    sb.Append(indent).AppendLine("<hr />");
                    break;
                }
            }
        }
    }

    private static void RenderInlines(IReadOnlyList<MarkdownInline> inlines, StringBuilder sb)
    {
        foreach (MarkdownInline inline in inlines)
        {
            switch (inline)
            {
                case TextInline t:
                    sb.Append(EscapeHtml(t.Text));
                    break;
                case StrongInline s:
                    sb.Append("<strong>");
                    RenderInlines(s.Children, sb);
                    sb.Append("</strong>");
                    break;
                case EmphasisInline e:
                    sb.Append("<em>");
                    RenderInlines(e.Children, sb);
                    sb.Append("</em>");
                    break;
                case StrikethroughInline st:
                    sb.Append("<del>");
                    RenderInlines(st.Children, sb);
                    sb.Append("</del>");
                    break;
                case CodeInline c:
                    sb.Append("<code>").Append(EscapeHtml(c.Code)).Append("</code>");
                    break;
                case LinkInline l:
                {
                    string safeUrl = SanitizeHref(l.Url);
                    sb.Append($"<a href=\"{EscapeHtml(safeUrl)}\" rel=\"noopener noreferrer\">");
                    if (l.Children.Count > 0)
                    {
                        RenderInlines(l.Children, sb);
                    }
                    else
                    {
                        sb.Append(EscapeHtml(l.Text));
                    }
                    sb.Append("</a>");
                    break;
                }
                case LineBreakInline:
                    sb.Append("<br />");
                    break;
            }
        }
    }

    private static string AlignmentAttr(TableColumnAlignment alignment) => alignment switch
    {
        TableColumnAlignment.Center => " style=\"text-align: center;\"",
        TableColumnAlignment.Right => " style=\"text-align: right;\"",
        _ => string.Empty
    };

    private static string SanitizeHref(string url)
    {
        string trimmed = url.Trim();
        if (trimmed.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("vbscript:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return "#";
        }
        return trimmed;
    }

    private static string EscapeHtml(string value) => WebUtility.HtmlEncode(value);
}
