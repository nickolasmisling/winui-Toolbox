using System;
using System.Collections.Generic;
using System.Text;

namespace Toolbox.Extension.MarkdownStudio.Core;

/// <summary>
/// Root parsed Markdown document containing block AST nodes and extracted document outline headings.
/// </summary>
public sealed record MarkdownDocument(
    IReadOnlyList<MarkdownBlock> Blocks,
    IReadOnlyList<MarkdownHeading> Headings);

/// <summary>
/// Outline entry extracted from an ATX Markdown heading (<c>#</c>–<c>######</c>).
/// </summary>
public sealed record MarkdownHeading(
    int Level,
    string Text,
    string AnchorId,
    int LineIndex)
{
    /// <summary>1-based line number in the Markdown source.</summary>
    public int LineNumber => LineIndex + 1;
}

public enum TableColumnAlignment
{
    Left = 0,
    Center = 1,
    Right = 2
}

/// <summary>Base type for all block-level Markdown AST nodes.</summary>
public abstract record MarkdownBlock(int StartLineIndex, int EndLineIndex);

public sealed record HeadingBlock(
    int Level,
    IReadOnlyList<MarkdownInline> Inlines,
    string PlainText,
    string AnchorId,
    int StartLineIndex,
    int EndLineIndex) : MarkdownBlock(StartLineIndex, EndLineIndex);

public sealed record ParagraphBlock(
    IReadOnlyList<MarkdownInline> Inlines,
    int StartLineIndex,
    int EndLineIndex) : MarkdownBlock(StartLineIndex, EndLineIndex);

public sealed record CodeBlock(
    string Language,
    string Code,
    int StartLineIndex,
    int EndLineIndex) : MarkdownBlock(StartLineIndex, EndLineIndex);

public sealed record BlockquoteBlock(
    IReadOnlyList<MarkdownBlock> Children,
    int StartLineIndex,
    int EndLineIndex) : MarkdownBlock(StartLineIndex, EndLineIndex);

public sealed record ListBlock(
    bool IsOrdered,
    int StartNumber,
    IReadOnlyList<ListItemBlock> Items,
    int StartLineIndex,
    int EndLineIndex) : MarkdownBlock(StartLineIndex, EndLineIndex);

public sealed record ListItemBlock(
    IReadOnlyList<MarkdownInline> Inlines,
    bool IsTaskItem,
    bool IsChecked,
    int LineIndex,
    int IndentLevel);

public sealed record TableBlock(
    IReadOnlyList<TableColumnAlignment> Alignments,
    IReadOnlyList<IReadOnlyList<MarkdownInline>> Headers,
    IReadOnlyList<IReadOnlyList<IReadOnlyList<MarkdownInline>>> Rows,
    int StartLineIndex,
    int EndLineIndex) : MarkdownBlock(StartLineIndex, EndLineIndex);

public sealed record HorizontalRuleBlock(
    int StartLineIndex,
    int EndLineIndex) : MarkdownBlock(StartLineIndex, EndLineIndex);

/// <summary>Base type for all inline Markdown AST nodes.</summary>
public abstract record MarkdownInline;

public sealed record TextInline(string Text) : MarkdownInline;

public sealed record StrongInline(IReadOnlyList<MarkdownInline> Children) : MarkdownInline;

public sealed record EmphasisInline(IReadOnlyList<MarkdownInline> Children) : MarkdownInline;

public sealed record StrikethroughInline(IReadOnlyList<MarkdownInline> Children) : MarkdownInline;

public sealed record CodeInline(string Code) : MarkdownInline;

public sealed record LinkInline(
    string Text,
    string Url,
    IReadOnlyList<MarkdownInline> Children) : MarkdownInline;

public sealed record LineBreakInline() : MarkdownInline;

/// <summary>
/// Helpers for live interactive toggling of GitHub-style task checkboxes (<c>- [ ]</c> / <c>- [x]</c>)
/// directly in Markdown source while preserving original line endings.
/// </summary>
public static class MarkdownTaskHelper
{
    /// <summary>
    /// Toggles the task checkbox on the specified 0-based source line index.
    /// Returns the original markdown unchanged if the line is out of range or not a task item.
    /// </summary>
    public static string ToggleTaskAtLine(string markdown, int lineIndex)
    {
        return ModifyTaskAtLine(markdown, lineIndex, explicitState: null);
    }

    /// <summary>
    /// Sets the task checkbox on the specified 0-based source line index to <paramref name="isChecked"/>.
    /// Returns the original markdown unchanged if the line is out of range or not a task item.
    /// </summary>
    public static string SetTaskStateAtLine(string markdown, int lineIndex, bool isChecked)
    {
        return ModifyTaskAtLine(markdown, lineIndex, explicitState: isChecked);
    }

    private static string ModifyTaskAtLine(string markdown, int lineIndex, bool? explicitState)
    {
        if (string.IsNullOrEmpty(markdown) || lineIndex < 0)
        {
            return markdown ?? string.Empty;
        }

        // Locate start and end of lineIndex preserving exact line endings.
        int currentLine = 0;
        int pos = 0;
        int len = markdown.Length;

        while (currentLine < lineIndex && pos < len)
        {
            if (markdown[pos] == '\r')
            {
                pos += (pos + 1 < len && markdown[pos + 1] == '\n') ? 2 : 1;
                currentLine++;
            }
            else if (markdown[pos] == '\n')
            {
                pos++;
                currentLine++;
            }
            else
            {
                pos++;
            }
        }

        if (currentLine != lineIndex || pos >= len)
        {
            return markdown;
        }

        int lineStart = pos;
        int lineEnd = lineStart;
        while (lineEnd < len && markdown[lineEnd] != '\r' && markdown[lineEnd] != '\n')
        {
            lineEnd++;
        }

        int i = lineStart;

        // Skip optional blockquote prefixes (> ) and indentation.
        while (i < lineEnd)
        {
            while (i < lineEnd && (markdown[i] == ' ' || markdown[i] == '\t'))
            {
                i++;
            }

            if (i < lineEnd && markdown[i] == '>')
            {
                i++;
                if (i < lineEnd && markdown[i] == ' ')
                {
                    i++;
                }
                continue;
            }
            break;
        }

        // Parse unordered (-, *, +) or ordered (1., 1)) list marker.
        if (i < lineEnd && (markdown[i] == '-' || markdown[i] == '*' || markdown[i] == '+'))
        {
            i++;
        }
        else if (i < lineEnd && char.IsDigit(markdown[i]))
        {
            while (i < lineEnd && char.IsDigit(markdown[i]))
            {
                i++;
            }

            if (i < lineEnd && (markdown[i] == '.' || markdown[i] == ')'))
            {
                i++;
            }
            else
            {
                return markdown;
            }
        }
        else
        {
            return markdown;
        }

        // Require at least one space/tab after marker.
        if (i >= lineEnd || (markdown[i] != ' ' && markdown[i] != '\t'))
        {
            return markdown;
        }

        while (i < lineEnd && (markdown[i] == ' ' || markdown[i] == '\t'))
        {
            i++;
        }

        // Expect [ ], [x], or [X] followed by space, tab, or EOL.
        if (i + 2 < lineEnd &&
            markdown[i] == '[' &&
            (markdown[i + 1] == ' ' || markdown[i + 1] == 'x' || markdown[i + 1] == 'X') &&
            markdown[i + 2] == ']' &&
            (i + 3 == lineEnd || markdown[i + 3] == ' ' || markdown[i + 3] == '\t'))
        {
            bool currentlyChecked = markdown[i + 1] is 'x' or 'X';
            bool targetChecked = explicitState ?? !currentlyChecked;
            char replacement = targetChecked ? 'x' : ' ';

            if (markdown[i + 1] == replacement)
            {
                return markdown;
            }

            var sb = new StringBuilder(markdown.Length);
            sb.Append(markdown, 0, i + 1);
            sb.Append(replacement);
            sb.Append(markdown, i + 2, markdown.Length - (i + 2));
            return sb.ToString();
        }

        return markdown;
    }
}
