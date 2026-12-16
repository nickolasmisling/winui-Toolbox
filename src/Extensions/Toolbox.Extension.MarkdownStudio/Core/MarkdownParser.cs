using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Toolbox.Extension.MarkdownStudio.Core;

/// <summary>
/// Clean, zero-dependency, linear-time Markdown parser supporting ATX headings (H1–H6) with outline
/// extraction, inline formatting (bold, italic, strikethrough, inline code, links), fenced code blocks,
/// blockquotes, unordered/ordered lists, GitHub-style interactive task lists, pipe tables, and horizontal rules.
/// </summary>
public static class MarkdownParser
{
    public static MarkdownDocument Parse(string? markdown)
    {
        if (string.IsNullOrEmpty(markdown))
        {
            return new MarkdownDocument(Array.Empty<MarkdownBlock>(), Array.Empty<MarkdownHeading>());
        }

        string[] lines = SplitLines(markdown);
        var headings = new List<MarkdownHeading>();
        var slugCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        IReadOnlyList<MarkdownBlock> blocks = ParseBlocks(lines, baseLineIndex: 0, headings, slugCounts);
        return new MarkdownDocument(blocks, headings);
    }

    /// <summary>
    /// Parses inline Markdown spans (bold, italic, strikethrough, inline code, links, escapes).
    /// </summary>
    public static IReadOnlyList<MarkdownInline> ParseInlines(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return Array.Empty<MarkdownInline>();
        }

        var result = new List<MarkdownInline>();
        ParseInlinesCore(text, 0, text.Length, result, allowLinks: true);
        return CoalesceTextInlines(result);
    }

    /// <summary>
    /// Extracts plain readable text from parsed inline AST nodes.
    /// </summary>
    public static string ExtractPlainText(IReadOnlyList<MarkdownInline> inlines)
    {
        if (inlines.Count == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        AppendPlainText(inlines, sb);
        return sb.ToString();
    }

    private static void AppendPlainText(IReadOnlyList<MarkdownInline> inlines, StringBuilder sb)
    {
        foreach (MarkdownInline inline in inlines)
        {
            switch (inline)
            {
                case TextInline t:
                    sb.Append(t.Text);
                    break;
                case CodeInline c:
                    sb.Append(c.Code);
                    break;
                case StrongInline s:
                    AppendPlainText(s.Children, sb);
                    break;
                case EmphasisInline e:
                    AppendPlainText(e.Children, sb);
                    break;
                case StrikethroughInline st:
                    AppendPlainText(st.Children, sb);
                    break;
                case LinkInline l:
                    if (l.Children.Count > 0)
                    {
                        AppendPlainText(l.Children, sb);
                    }
                    else
                    {
                        sb.Append(l.Text);
                    }
                    break;
                case LineBreakInline:
                    sb.Append(' ');
                    break;
            }
        }
    }

    private static IReadOnlyList<MarkdownBlock> ParseBlocks(
        string[] lines,
        int baseLineIndex,
        List<MarkdownHeading> headings,
        Dictionary<string, int> slugCounts)
    {
        var blocks = new List<MarkdownBlock>();
        int i = 0;
        int count = lines.Length;

        while (i < count)
        {
            string line = lines[i];

            // Skip blank lines
            if (string.IsNullOrWhiteSpace(line))
            {
                i++;
                continue;
            }

            // 1. Fenced code block (``` or ~~~)
            if (TryParseFenceStart(line, out char fenceChar, out int fenceLen, out int fenceIndent, out string language))
            {
                int startIdx = i;
                i++;
                var codeLines = new List<string>();
                while (i < count)
                {
                    if (IsFenceEnd(lines[i], fenceChar, fenceLen))
                    {
                        i++;
                        break;
                    }
                    codeLines.Add(StripUpToIndent(lines[i], fenceIndent));
                    i++;
                }

                int endIdx = Math.Max(startIdx, i - 1);
                blocks.Add(new CodeBlock(
                    Language: language,
                    Code: string.Join("\n", codeLines),
                    StartLineIndex: baseLineIndex + startIdx,
                    EndLineIndex: baseLineIndex + endIdx));
                continue;
            }

            // 2. ATX Heading (# .. ######)
            if (TryParseHeading(line, out int level, out string headingRaw))
            {
                IReadOnlyList<MarkdownInline> inlines = ParseInlines(headingRaw);
                string plainText = ExtractPlainText(inlines).Trim();
                if (string.IsNullOrEmpty(plainText))
                {
                    plainText = headingRaw.Trim();
                }

                string anchor = CreateUniqueSlug(plainText, slugCounts);
                int absoluteLine = baseLineIndex + i;

                headings.Add(new MarkdownHeading(level, plainText, anchor, absoluteLine));
                blocks.Add(new HeadingBlock(level, inlines, plainText, anchor, absoluteLine, absoluteLine));
                i++;
                continue;
            }

            // 3. Horizontal rule (---, ***, ___)
            if (IsHorizontalRule(line))
            {
                int absoluteLine = baseLineIndex + i;
                blocks.Add(new HorizontalRuleBlock(absoluteLine, absoluteLine));
                i++;
                continue;
            }

            // 4. Pipe Table (header row + delimiter row)
            if (i + 1 < count && TryParseTableHeaderAndSeparator(lines[i], lines[i + 1], out List<string> headerCells, out List<TableColumnAlignment> alignments))
            {
                int startIdx = i;
                int colCount = Math.Max(headerCells.Count, alignments.Count);
                while (alignments.Count < colCount)
                {
                    alignments.Add(TableColumnAlignment.Left);
                }

                var parsedHeaders = new List<IReadOnlyList<MarkdownInline>>(colCount);
                for (int c = 0; c < colCount; c++)
                {
                    string cellText = c < headerCells.Count ? headerCells[c] : string.Empty;
                    parsedHeaders.Add(ParseInlines(cellText));
                }

                i += 2;
                var parsedRows = new List<IReadOnlyList<IReadOnlyList<MarkdownInline>>>();
                while (i < count)
                {
                    string rowLine = lines[i];
                    if (string.IsNullOrWhiteSpace(rowLine) ||
                        !rowLine.Contains('|') ||
                        TryParseFenceStart(rowLine, out _, out _, out _, out _) ||
                        TryParseHeading(rowLine, out _, out _) ||
                        IsHorizontalRule(rowLine))
                    {
                        break;
                    }

                    List<string> rawCells = SplitTableRow(rowLine);
                    var row = new List<IReadOnlyList<MarkdownInline>>(colCount);
                    for (int c = 0; c < colCount; c++)
                    {
                        string cellText = c < rawCells.Count ? rawCells[c] : string.Empty;
                        row.Add(ParseInlines(cellText));
                    }
                    parsedRows.Add(row);
                    i++;
                }

                blocks.Add(new TableBlock(
                    Alignments: alignments,
                    Headers: parsedHeaders,
                    Rows: parsedRows,
                    StartLineIndex: baseLineIndex + startIdx,
                    EndLineIndex: baseLineIndex + i - 1));
                continue;
            }

            // 5. Blockquote (> ...)
            if (IsBlockquoteLine(line))
            {
                int startIdx = i;
                var quoteLines = new List<string>();
                while (i < count && IsBlockquoteLine(lines[i]))
                {
                    quoteLines.Add(StripBlockquotePrefix(lines[i]));
                    i++;
                }

                IReadOnlyList<MarkdownBlock> children = ParseBlocks(
                    quoteLines.ToArray(),
                    baseLineIndex: baseLineIndex + startIdx,
                    headings,
                    slugCounts);

                blocks.Add(new BlockquoteBlock(
                    Children: children,
                    StartLineIndex: baseLineIndex + startIdx,
                    EndLineIndex: baseLineIndex + i - 1));
                continue;
            }

            // 6. Unordered / Ordered / Task List
            if (TryParseListItem(line, out bool isOrdered, out int orderNum, out int indentSpaces, out bool isTask, out bool isChecked, out string itemText))
            {
                int startIdx = i;
                var items = new List<ListItemBlock>();
                int startNumber = isOrdered ? orderNum : 1;

                while (i < count)
                {
                    if (string.IsNullOrWhiteSpace(lines[i]))
                    {
                        // Allow a single blank line between loose list items only if the next non-blank line continues same list type.
                        if (i + 1 < count &&
                            !IsHorizontalRule(lines[i + 1]) &&
                            TryParseListItem(lines[i + 1], out bool nextOrd, out _, out _, out _, out _, out _) &&
                            nextOrd == isOrdered)
                        {
                            i++;
                            continue;
                        }
                        break;
                    }

                    if (IsHorizontalRule(lines[i]))
                    {
                        break;
                    }

                    if (TryParseListItem(lines[i], out bool curOrd, out _, out int curIndent, out bool curTask, out bool curChecked, out string curText) &&
                        curOrd == isOrdered)
                    {
                        int itemLineIndex = baseLineIndex + i;
                        int indentLevel = Math.Min(6, curIndent / 2);

                        // Gather optional indented continuation lines that aren't new blocks.
                        var textBuilder = new StringBuilder(curText);
                        i++;
                        while (i < count &&
                               !string.IsNullOrWhiteSpace(lines[i]) &&
                               CountLeadingSpaces(lines[i]) >= curIndent + 2 &&
                               !TryParseListItem(lines[i], out _, out _, out _, out _, out _, out _) &&
                               !TryParseFenceStart(lines[i], out _, out _, out _, out _) &&
                               !TryParseHeading(lines[i], out _, out _) &&
                               !IsHorizontalRule(lines[i]) &&
                               !IsBlockquoteLine(lines[i]))
                        {
                            textBuilder.Append(' ').Append(lines[i].Trim());
                            i++;
                        }

                        items.Add(new ListItemBlock(
                            Inlines: ParseInlines(textBuilder.ToString()),
                            IsTaskItem: curTask,
                            IsChecked: curChecked,
                            LineIndex: itemLineIndex,
                            IndentLevel: indentLevel));
                        continue;
                    }

                    break;
                }

                blocks.Add(new ListBlock(
                    IsOrdered: isOrdered,
                    StartNumber: startNumber,
                    Items: items,
                    StartLineIndex: baseLineIndex + startIdx,
                    EndLineIndex: baseLineIndex + Math.Max(startIdx, i - 1)));
                continue;
            }

            // 7. Paragraph (collect lines until blank line or another block start)
            {
                int startIdx = i;
                var paraLines = new List<string> { line };
                i++;

                while (i < count)
                {
                    string next = lines[i];
                    if (string.IsNullOrWhiteSpace(next) ||
                        TryParseFenceStart(next, out _, out _, out _, out _) ||
                        TryParseHeading(next, out _, out _) ||
                        IsHorizontalRule(next) ||
                        IsBlockquoteLine(next) ||
                        TryParseListItem(next, out _, out _, out _, out _, out _, out _) ||
                        (i + 1 < count && TryParseTableHeaderAndSeparator(next, lines[i + 1], out _, out _)))
                    {
                        break;
                    }

                    paraLines.Add(next);
                    i++;
                }

                IReadOnlyList<MarkdownInline> inlines = ParseParagraphInlines(paraLines);
                blocks.Add(new ParagraphBlock(
                    Inlines: inlines,
                    StartLineIndex: baseLineIndex + startIdx,
                    EndLineIndex: baseLineIndex + i - 1));
            }
        }

        return blocks;
    }

    private static IReadOnlyList<MarkdownInline> ParseParagraphInlines(List<string> paraLines)
    {
        if (paraLines.Count == 1)
        {
            return ParseInlines(paraLines[0].Trim());
        }

        var combined = new List<MarkdownInline>();
        for (int idx = 0; idx < paraLines.Count; idx++)
        {
            string raw = paraLines[idx];
            bool hardBreak = raw.EndsWith("  ", StringComparison.Ordinal) || raw.EndsWith("\\", StringComparison.Ordinal);
            string trimmed = raw.Trim();
            if (raw.EndsWith("\\", StringComparison.Ordinal) && trimmed.EndsWith("\\", StringComparison.Ordinal))
            {
                trimmed = trimmed[..^1].TrimEnd();
            }

            IReadOnlyList<MarkdownInline> lineInlines = ParseInlines(trimmed);
            combined.AddRange(lineInlines);

            if (idx < paraLines.Count - 1)
            {
                if (hardBreak)
                {
                    combined.Add(new LineBreakInline());
                }
                else
                {
                    combined.Add(new TextInline(" "));
                }
            }
        }

        return CoalesceTextInlines(combined);
    }

    private static string[] SplitLines(string text)
    {
        var list = new List<string>();
        int start = 0;
        int len = text.Length;
        for (int i = 0; i < len; i++)
        {
            if (text[i] == '\r')
            {
                list.Add(text.Substring(start, i - start));
                if (i + 1 < len && text[i + 1] == '\n')
                {
                    i++;
                }
                start = i + 1;
            }
            else if (text[i] == '\n')
            {
                list.Add(text.Substring(start, i - start));
                start = i + 1;
            }
        }

        if (start <= len)
        {
            list.Add(text.Substring(start));
        }

        return list.ToArray();
    }

    private static int CountLeadingSpaces(string line)
    {
        int count = 0;
        foreach (char c in line)
        {
            if (c == ' ')
            {
                count++;
            }
            else if (c == '\t')
            {
                count += 4;
            }
            else
            {
                break;
            }
        }
        return count;
    }

    private static string StripUpToIndent(string line, int maxSpaces)
    {
        if (maxSpaces <= 0 || line.Length == 0)
        {
            return line;
        }

        int removed = 0;
        int idx = 0;
        while (idx < line.Length && removed < maxSpaces && line[idx] == ' ')
        {
            idx++;
            removed++;
        }
        return idx > 0 ? line[idx..] : line;
    }

    private static bool TryParseFenceStart(
        string line,
        out char fenceChar,
        out int fenceLength,
        out int indent,
        out string language)
    {
        fenceChar = '\0';
        fenceLength = 0;
        indent = 0;
        language = string.Empty;

        int i = 0;
        while (i < line.Length && line[i] == ' ' && i < 4)
        {
            i++;
        }

        if (i >= line.Length || (line[i] != '`' && line[i] != '~'))
        {
            return false;
        }

        char ch = line[i];
        int start = i;
        while (i < line.Length && line[i] == ch)
        {
            i++;
        }

        int len = i - start;
        if (len < 3)
        {
            return false;
        }

        string rest = line[i..].Trim();
        // Backtick info strings cannot contain backticks (otherwise it's inline code).
        if (ch == '`' && rest.Contains('`'))
        {
            return false;
        }

        // Language token is the first whitespace-separated token of the info string.
        string lang = rest;
        int wsIdx = rest.IndexOfAny([' ', '\t']);
        if (wsIdx >= 0)
        {
            lang = rest[..wsIdx];
        }

        fenceChar = ch;
        fenceLength = len;
        indent = start;
        language = lang.Trim();
        return true;
    }

    private static bool IsFenceEnd(string line, char fenceChar, int minFenceLength)
    {
        int i = 0;
        while (i < line.Length && line[i] == ' ' && i < 4)
        {
            i++;
        }

        int count = 0;
        while (i < line.Length && line[i] == fenceChar)
        {
            i++;
            count++;
        }

        if (count < minFenceLength)
        {
            return false;
        }

        while (i < line.Length)
        {
            if (line[i] != ' ' && line[i] != '\t')
            {
                return false;
            }
            i++;
        }

        return true;
    }

    private static bool TryParseHeading(string line, out int level, out string text)
    {
        level = 0;
        text = string.Empty;

        int i = 0;
        while (i < line.Length && line[i] == ' ' && i < 4)
        {
            i++;
        }

        int hashes = 0;
        while (i < line.Length && line[i] == '#' && hashes < 7)
        {
            i++;
            hashes++;
        }

        if (hashes < 1 || hashes > 6)
        {
            return false;
        }

        if (i < line.Length && line[i] != ' ' && line[i] != '\t')
        {
            return false;
        }

        string content = i < line.Length ? line[i..].Trim() : string.Empty;

        // Strip optional closing ### sequence preceded by whitespace.
        int end = content.Length;
        while (end > 0 && content[end - 1] == '#')
        {
            end--;
        }
        if (end < content.Length && (end == 0 || content[end - 1] == ' ' || content[end - 1] == '\t'))
        {
            content = content[..end].TrimEnd();
        }

        level = hashes;
        text = content;
        return true;
    }

    private static bool IsHorizontalRule(string line)
    {
        int i = 0;
        while (i < line.Length && line[i] == ' ' && i < 4)
        {
            i++;
        }

        if (i >= line.Length)
        {
            return false;
        }

        char marker = line[i];
        if (marker != '-' && marker != '*' && marker != '_')
        {
            return false;
        }

        int markerCount = 0;
        while (i < line.Length)
        {
            char c = line[i];
            if (c == marker)
            {
                markerCount++;
            }
            else if (c != ' ' && c != '\t')
            {
                return false;
            }
            i++;
        }

        return markerCount >= 3;
    }

    private static bool IsBlockquoteLine(string line)
    {
        int i = 0;
        while (i < line.Length && line[i] == ' ' && i < 4)
        {
            i++;
        }
        return i < line.Length && line[i] == '>';
    }

    private static string StripBlockquotePrefix(string line)
    {
        int i = 0;
        while (i < line.Length && line[i] == ' ' && i < 4)
        {
            i++;
        }

        if (i < line.Length && line[i] == '>')
        {
            i++;
            if (i < line.Length && line[i] == ' ')
            {
                i++;
            }
        }

        return i < line.Length ? line[i..] : string.Empty;
    }

    private static bool TryParseListItem(
        string line,
        out bool isOrdered,
        out int orderNumber,
        out int indentSpaces,
        out bool isTaskItem,
        out bool isChecked,
        out string itemText)
    {
        isOrdered = false;
        orderNumber = 1;
        indentSpaces = 0;
        isTaskItem = false;
        isChecked = false;
        itemText = string.Empty;

        int i = 0;
        while (i < line.Length && (line[i] == ' ' || line[i] == '\t'))
        {
            indentSpaces += line[i] == '\t' ? 4 : 1;
            i++;
        }

        if (i >= line.Length)
        {
            return false;
        }

        if (line[i] == '-' || line[i] == '*' || line[i] == '+')
        {
            i++;
            isOrdered = false;
        }
        else if (char.IsDigit(line[i]))
        {
            int numStart = i;
            int digits = 0;
            while (i < line.Length && char.IsDigit(line[i]) && digits < 9)
            {
                i++;
                digits++;
            }

            if (i >= line.Length || (line[i] != '.' && line[i] != ')'))
            {
                return false;
            }

            string numStr = line.Substring(numStart, digits);
            orderNumber = int.TryParse(numStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedNum)
                ? parsedNum
                : 1;
            i++;
            isOrdered = true;
        }
        else
        {
            return false;
        }

        if (i >= line.Length || (line[i] != ' ' && line[i] != '\t'))
        {
            return false;
        }

        while (i < line.Length && (line[i] == ' ' || line[i] == '\t'))
        {
            i++;
        }

        string rest = i < line.Length ? line[i..] : string.Empty;

        // Check GitHub task list prefix: [ ], [x], [X]
        if (rest.Length >= 3 &&
            rest[0] == '[' &&
            (rest[1] == ' ' || rest[1] == 'x' || rest[1] == 'X') &&
            rest[2] == ']' &&
            (rest.Length == 3 || rest[3] == ' ' || rest[3] == '\t'))
        {
            isTaskItem = true;
            isChecked = rest[1] is 'x' or 'X';
            rest = rest.Length > 3 ? rest[3..].TrimStart() : string.Empty;
        }

        itemText = rest;
        return true;
    }

    private static bool TryParseTableHeaderAndSeparator(
        string headerLine,
        string separatorLine,
        out List<string> headers,
        out List<TableColumnAlignment> alignments)
    {
        headers = new List<string>();
        alignments = new List<TableColumnAlignment>();

        if (!headerLine.Contains('|') || !separatorLine.Contains('-'))
        {
            return false;
        }

        if (!separatorLine.Contains('|'))
        {
            return false;
        }

        List<string> sepCells = SplitTableRow(separatorLine);
        if (sepCells.Count == 0)
        {
            return false;
        }

        foreach (string rawCell in sepCells)
        {
            string cell = rawCell.Trim();
            if (cell.Length == 0)
            {
                return false;
            }

            bool leftColon = cell[0] == ':';
            bool rightColon = cell.Length > 1 && cell[^1] == ':';

            int dashStart = leftColon ? 1 : 0;
            int dashEnd = rightColon ? cell.Length - 1 : cell.Length;
            int dashCount = dashEnd - dashStart;
            if (dashCount < 1)
            {
                return false;
            }

            for (int k = dashStart; k < dashEnd; k++)
            {
                if (cell[k] != '-')
                {
                    return false;
                }
            }

            TableColumnAlignment align = (leftColon, rightColon) switch
            {
                (true, true) => TableColumnAlignment.Center,
                (false, true) => TableColumnAlignment.Right,
                _ => TableColumnAlignment.Left
            };
            alignments.Add(align);
        }

        headers = SplitTableRow(headerLine);
        return headers.Count > 0;
    }

    private static List<string> SplitTableRow(string line)
    {
        string trimmed = line.Trim();
        int start = trimmed.StartsWith('|') ? 1 : 0;
        int end = trimmed.Length;
        if (end > start && trimmed[end - 1] == '|' && !IsEscaped(trimmed, end - 1))
        {
            end--;
        }

        var cells = new List<string>();
        var current = new StringBuilder();
        bool inCode = false;

        for (int i = start; i < end; i++)
        {
            char c = trimmed[i];
            if (c == '\\' && i + 1 < end && trimmed[i + 1] == '|')
            {
                current.Append('|');
                i++;
                continue;
            }

            if (c == '`')
            {
                inCode = !inCode;
                current.Append(c);
                continue;
            }

            if (c == '|' && !inCode)
            {
                cells.Add(current.ToString().Trim());
                current.Clear();
                continue;
            }

            current.Append(c);
        }

        cells.Add(current.ToString().Trim());
        return cells;
    }

    private static bool IsEscaped(string text, int index)
    {
        int backslashes = 0;
        int i = index - 1;
        while (i >= 0 && text[i] == '\\')
        {
            backslashes++;
            i--;
        }
        return (backslashes & 1) == 1;
    }

    private static string CreateUniqueSlug(string text, Dictionary<string, int> slugCounts)
    {
        var sb = new StringBuilder(text.Length);
        bool lastWasDash = false;

        foreach (char c in text.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(c);
                lastWasDash = false;
            }
            else if (c == ' ' || c == '-' || c == '_')
            {
                if (sb.Length > 0 && !lastWasDash)
                {
                    sb.Append('-');
                    lastWasDash = true;
                }
            }
        }

        string baseSlug = sb.ToString().Trim('-');
        if (string.IsNullOrEmpty(baseSlug))
        {
            baseSlug = "section";
        }

        if (slugCounts.TryGetValue(baseSlug, out int existing))
        {
            slugCounts[baseSlug] = existing + 1;
            return $"{baseSlug}-{existing}";
        }

        slugCounts[baseSlug] = 1;
        return baseSlug;
    }

    private static void ParseInlinesCore(
        string text,
        int start,
        int end,
        List<MarkdownInline> output,
        bool allowLinks)
    {
        var literal = new StringBuilder();
        int i = start;

        void FlushLiteral()
        {
            if (literal.Length > 0)
            {
                output.Add(new TextInline(literal.ToString()));
                literal.Clear();
            }
        }

        while (i < end)
        {
            char c = text[i];

            // 1. Backslash escape
            if (c == '\\' && i + 1 < end && IsEscapablePunctuation(text[i + 1]))
            {
                literal.Append(text[i + 1]);
                i += 2;
                continue;
            }

            // 2. Inline code (`...` or ``...``)
            if (c == '`')
            {
                int ticks = 0;
                while (i + ticks < end && text[i + ticks] == '`')
                {
                    ticks++;
                }

                int closePos = FindClosingBackticks(text, i + ticks, end, ticks);
                if (closePos >= 0)
                {
                    FlushLiteral();
                    string codeContent = text.Substring(i + ticks, closePos - (i + ticks));
                    // CommonMark: trim a single leading & trailing space if code starts & ends with space and isn't all spaces
                    if (codeContent.Length >= 2 &&
                        codeContent[0] == ' ' &&
                        codeContent[^1] == ' ' &&
                        !string.IsNullOrWhiteSpace(codeContent))
                    {
                        codeContent = codeContent[1..^1];
                    }

                    output.Add(new CodeInline(codeContent));
                    i = closePos + ticks;
                    continue;
                }

                // Unmatched backticks are literal
                literal.Append(text, i, ticks);
                i += ticks;
                continue;
            }

            // 3. Links [label](url)
            if (allowLinks && c == '[' && TryParseLink(text, i, end, out string labelRaw, out string url, out int afterLink))
            {
                FlushLiteral();
                var linkChildren = new List<MarkdownInline>();
                ParseInlinesCore(labelRaw, 0, labelRaw.Length, linkChildren, allowLinks: false);
                IReadOnlyList<MarkdownInline> coalesced = CoalesceTextInlines(linkChildren);
                string plainLabel = ExtractPlainText(coalesced);
                if (string.IsNullOrEmpty(plainLabel))
                {
                    plainLabel = labelRaw;
                }

                output.Add(new LinkInline(plainLabel, url, coalesced));
                i = afterLink;
                continue;
            }

            // 4. Bare autolinks (https://... or http://...)
            if (allowLinks &&
                c == 'h' &&
                (i == start || !char.IsLetterOrDigit(text[i - 1])) &&
                TryParseBareUrl(text, i, end, out string bareUrl, out int afterUrl))
            {
                FlushLiteral();
                output.Add(new LinkInline(bareUrl, bareUrl, [new TextInline(bareUrl)]));
                i = afterUrl;
                continue;
            }

            // 5. Strikethrough ~~...~~
            if (c == '~' && i + 1 < end && text[i + 1] == '~')
            {
                int closePos = FindClosingDelimiter(text, i + 2, end, "~~", requireWordBoundary: false);
                if (closePos > i + 2)
                {
                    FlushLiteral();
                    var children = new List<MarkdownInline>();
                    ParseInlinesCore(text, i + 2, closePos, children, allowLinks);
                    output.Add(new StrikethroughInline(CoalesceTextInlines(children)));
                    i = closePos + 2;
                    continue;
                }
            }

            // 6. Bold + Italic ***...***
            if (c == '*' && i + 2 < end && text[i + 1] == '*' && text[i + 2] == '*')
            {
                int closePos = FindClosingDelimiter(text, i + 3, end, "***", requireWordBoundary: false);
                if (closePos > i + 3)
                {
                    FlushLiteral();
                    var children = new List<MarkdownInline>();
                    ParseInlinesCore(text, i + 3, closePos, children, allowLinks);
                    output.Add(new StrongInline([new EmphasisInline(CoalesceTextInlines(children))]));
                    i = closePos + 3;
                    continue;
                }
            }

            // 7. Bold **...** or __...__
            if ((c == '*' || c == '_') && i + 1 < end && text[i + 1] == c)
            {
                bool wordBoundary = c == '_';
                if (!wordBoundary || i == start || !char.IsLetterOrDigit(text[i - 1]))
                {
                    string delim = c == '*' ? "**" : "__";
                    int closePos = FindClosingDelimiter(text, i + 2, end, delim, requireWordBoundary: wordBoundary);
                    if (closePos > i + 2)
                    {
                        FlushLiteral();
                        var children = new List<MarkdownInline>();
                        ParseInlinesCore(text, i + 2, closePos, children, allowLinks);
                        output.Add(new StrongInline(CoalesceTextInlines(children)));
                        i = closePos + 2;
                        continue;
                    }
                }
            }

            // 8. Italic *...* or _..._
            if (c == '*' || c == '_')
            {
                bool wordBoundary = c == '_';
                if (!wordBoundary || i == start || !char.IsLetterOrDigit(text[i - 1]))
                {
                    if (i + 1 < end && !char.IsWhiteSpace(text[i + 1]) && text[i + 1] != c)
                    {
                        int closePos = FindClosingSingleDelimiter(text, i + 1, end, c, requireWordBoundary: wordBoundary);
                        if (closePos > i + 1)
                        {
                            FlushLiteral();
                            var children = new List<MarkdownInline>();
                            ParseInlinesCore(text, i + 1, closePos, children, allowLinks);
                            output.Add(new EmphasisInline(CoalesceTextInlines(children)));
                            i = closePos + 1;
                            continue;
                        }
                    }
                }
            }

            literal.Append(c);
            i++;
        }

        FlushLiteral();
    }

    private static bool IsEscapablePunctuation(char c) =>
        c is '\\' or '`' or '*' or '_' or '{' or '}' or '[' or ']' or '(' or ')' or '#' or '+' or '-' or '.' or '!' or '~' or '|' or '>';

    private static int FindClosingBackticks(string text, int start, int end, int tickCount)
    {
        int i = start;
        while (i < end)
        {
            if (text[i] == '`')
            {
                int runStart = i;
                while (i < end && text[i] == '`')
                {
                    i++;
                }

                if (i - runStart == tickCount)
                {
                    return runStart;
                }
            }
            else
            {
                i++;
            }
        }
        return -1;
    }

    private static int FindClosingDelimiter(string text, int start, int end, string delim, bool requireWordBoundary)
    {
        int dLen = delim.Length;
        if (start >= end || char.IsWhiteSpace(text[start]))
        {
            return -1;
        }

        int i = start;
        while (i + dLen <= end)
        {
            if (text[i] == '\\')
            {
                i += 2;
                continue;
            }

            if (text[i] == '`')
            {
                int ticks = 0;
                while (i + ticks < end && text[i + ticks] == '`')
                {
                    ticks++;
                }

                int closeCode = FindClosingBackticks(text, i + ticks, end, ticks);
                if (closeCode >= 0)
                {
                    i = closeCode + ticks;
                    continue;
                }
            }

            if (MatchesAt(text, i, delim))
            {
                bool prevNotSpace = i > start && !char.IsWhiteSpace(text[i - 1]);
                bool afterBoundaryOk = !requireWordBoundary || i + dLen >= end || !char.IsLetterOrDigit(text[i + dLen]);
                if (prevNotSpace && afterBoundaryOk)
                {
                    return i;
                }
            }

            i++;
        }

        return -1;
    }

    private static int FindClosingSingleDelimiter(string text, int start, int end, char delim, bool requireWordBoundary)
    {
        int i = start;
        while (i < end)
        {
            if (text[i] == '\\')
            {
                i += 2;
                continue;
            }

            if (text[i] == '`')
            {
                int ticks = 0;
                while (i + ticks < end && text[i + ticks] == '`')
                {
                    ticks++;
                }

                int closeCode = FindClosingBackticks(text, i + ticks, end, ticks);
                if (closeCode >= 0)
                {
                    i = closeCode + ticks;
                    continue;
                }
            }

            if (text[i] == delim)
            {
                // Skip double delimiters (e.g. ** inside *...*)
                if (i + 1 < end && text[i + 1] == delim)
                {
                    i += 2;
                    continue;
                }

                bool prevNotSpace = i > start && !char.IsWhiteSpace(text[i - 1]);
                bool afterBoundaryOk = !requireWordBoundary || i + 1 >= end || !char.IsLetterOrDigit(text[i + 1]);
                if (prevNotSpace && afterBoundaryOk)
                {
                    return i;
                }
            }

            i++;
        }

        return -1;
    }

    private static bool MatchesAt(string text, int index, string value)
    {
        for (int k = 0; k < value.Length; k++)
        {
            if (text[index + k] != value[k])
            {
                return false;
            }
        }
        return true;
    }

    private static bool TryParseLink(
        string text,
        int start,
        int end,
        out string label,
        out string url,
        out int afterIndex)
    {
        label = string.Empty;
        url = string.Empty;
        afterIndex = start;

        // Find matching ']' allowing nested brackets and inline code.
        int i = start + 1;
        int bracketDepth = 1;
        while (i < end && bracketDepth > 0)
        {
            if (text[i] == '\\')
            {
                i += 2;
                continue;
            }
            if (text[i] == '[')
            {
                bracketDepth++;
            }
            else if (text[i] == ']')
            {
                bracketDepth--;
                if (bracketDepth == 0)
                {
                    break;
                }
            }
            i++;
        }

        if (bracketDepth != 0 || i + 1 >= end || text[i + 1] != '(')
        {
            return false;
        }

        int labelEnd = i;
        int urlStart = i + 2;
        int j = urlStart;
        int parenDepth = 1;
        while (j < end && parenDepth > 0)
        {
            if (text[j] == '\\')
            {
                j += 2;
                continue;
            }
            if (text[j] == '(')
            {
                parenDepth++;
            }
            else if (text[j] == ')')
            {
                parenDepth--;
                if (parenDepth == 0)
                {
                    break;
                }
            }
            j++;
        }

        if (parenDepth != 0)
        {
            return false;
        }

        string rawTarget = text.Substring(urlStart, j - urlStart).Trim();
        // Optional title: (https://example.com "Title")
        int spaceIdx = rawTarget.IndexOfAny([' ', '\t']);
        string cleanUrl = spaceIdx >= 0 ? rawTarget[..spaceIdx].Trim() : rawTarget;
        if (cleanUrl.StartsWith('<') && cleanUrl.EndsWith('>') && cleanUrl.Length >= 2)
        {
            cleanUrl = cleanUrl[1..^1];
        }

        if (string.IsNullOrWhiteSpace(cleanUrl))
        {
            return false;
        }

        label = text.Substring(start + 1, labelEnd - (start + 1));
        url = cleanUrl;
        afterIndex = j + 1;
        return true;
    }

    private static bool TryParseBareUrl(string text, int start, int end, out string url, out int afterIndex)
    {
        url = string.Empty;
        afterIndex = start;

        int remaining = end - start;
        bool isHttps = remaining >= 8 && string.Compare(text, start, "https://", 0, 8, StringComparison.OrdinalIgnoreCase) == 0;
        bool isHttp = !isHttps && remaining >= 7 && string.Compare(text, start, "http://", 0, 7, StringComparison.OrdinalIgnoreCase) == 0;
        if (!isHttps && !isHttp)
        {
            return false;
        }

        int i = start + (isHttps ? 8 : 7);
        while (i < end && !char.IsWhiteSpace(text[i]) && text[i] is not '<' and not '>' and not '"' and not '\'')
        {
            i++;
        }

        // Trim trailing sentence punctuation.
        while (i > start + 8 && text[i - 1] is '.' or ',' or ';' or ':' or '!' or '?' or ')' or ']')
        {
            if (text[i - 1] == ')' && text.Substring(start, i - start).Contains('('))
            {
                break;
            }
            i--;
        }

        if (i <= start + (isHttps ? 8 : 7))
        {
            return false;
        }

        url = text.Substring(start, i - start);
        afterIndex = i;
        return true;
    }

    private static IReadOnlyList<MarkdownInline> CoalesceTextInlines(List<MarkdownInline> inlines)
    {
        if (inlines.Count <= 1)
        {
            return inlines;
        }

        var result = new List<MarkdownInline>(inlines.Count);
        for (int i = 0; i < inlines.Count; i++)
        {
            if (inlines[i] is TextInline currentText &&
                result.Count > 0 &&
                result[^1] is TextInline prevText)
            {
                result[^1] = new TextInline(prevText.Text + currentText.Text);
            }
            else
            {
                result.Add(inlines[i]);
            }
        }

        return result;
    }
}
