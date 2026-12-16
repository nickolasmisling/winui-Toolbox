using System;
using System.Collections.Generic;

namespace Toolbox.Extension.MarkdownStudio.Core;

/// <summary>
/// Live statistics calculated for a Markdown document.
/// </summary>
public sealed record MarkdownStats(
    int WordCount,
    int CharacterCount,
    int NonWhitespaceCharacterCount,
    int LineCount,
    int HeadingCount,
    int CodeBlockCount,
    int TotalTaskCount,
    int CompletedTaskCount,
    int EstimatedReadingMinutes)
{
    public string ReadingTimeDisplay => WordCount switch
    {
        0 => "0 min read",
        < 100 => "< 1 min read",
        _ => $"{EstimatedReadingMinutes} min read"
    };

    public string TaskProgressDisplay => TotalTaskCount > 0
        ? $"{CompletedTaskCount}/{TotalTaskCount} tasks"
        : "0 tasks";

    public string StatusBarSummary => TotalTaskCount > 0
        ? $"Notes: {WordCount:N0} words · {CompletedTaskCount}/{TotalTaskCount} tasks"
        : $"Notes: {WordCount:N0} words";
}

/// <summary>
/// Computes word count, character count, line count, headings, code blocks, task completion,
/// and estimated reading time from Markdown source and its parsed AST.
/// </summary>
public static class MarkdownStatsCalculator
{
    private const double WordsPerMinute = 200.0;

    public static MarkdownStats Calculate(string? markdown, MarkdownDocument? parsed = null)
    {
        string source = markdown ?? string.Empty;
        MarkdownDocument doc = parsed ?? MarkdownParser.Parse(source);

        int charCount = source.Length;
        int nonWsChars = 0;
        int lineCount = source.Length == 0 ? 0 : 1;

        for (int i = 0; i < source.Length; i++)
        {
            char c = source[i];
            if (!char.IsWhiteSpace(c))
            {
                nonWsChars++;
            }

            if (c == '\r')
            {
                lineCount++;
                if (i + 1 < source.Length && source[i + 1] == '\n')
                {
                    i++;
                }
            }
            else if (c == '\n')
            {
                lineCount++;
            }
        }

        int wordCount = CountWords(source);
        int headingCount = doc.Headings.Count;
        int codeBlockCount = 0;
        int totalTasks = 0;
        int completedTasks = 0;

        AccumulateBlockStats(doc.Blocks, ref codeBlockCount, ref totalTasks, ref completedTasks);

        int readingMinutes = wordCount == 0
            ? 0
            : Math.Max(1, (int)Math.Ceiling(wordCount / WordsPerMinute));

        return new MarkdownStats(
            WordCount: wordCount,
            CharacterCount: charCount,
            NonWhitespaceCharacterCount: nonWsChars,
            LineCount: lineCount,
            HeadingCount: headingCount,
            CodeBlockCount: codeBlockCount,
            TotalTaskCount: totalTasks,
            CompletedTaskCount: completedTasks,
            EstimatedReadingMinutes: readingMinutes);
    }

    private static void AccumulateBlockStats(
        IReadOnlyList<MarkdownBlock> blocks,
        ref int codeBlockCount,
        ref int totalTasks,
        ref int completedTasks)
    {
        foreach (MarkdownBlock block in blocks)
        {
            switch (block)
            {
                case CodeBlock:
                    codeBlockCount++;
                    break;
                case BlockquoteBlock bq:
                    AccumulateBlockStats(bq.Children, ref codeBlockCount, ref totalTasks, ref completedTasks);
                    break;
                case ListBlock list:
                    foreach (ListItemBlock item in list.Items)
                    {
                        if (item.IsTaskItem)
                        {
                            totalTasks++;
                            if (item.IsChecked)
                            {
                                completedTasks++;
                            }
                        }
                    }
                    break;
            }
        }
    }

    private static int CountWords(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return 0;
        }

        int words = 0;
        bool inToken = false;
        bool tokenHasWordChar = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c))
            {
                if (inToken && tokenHasWordChar)
                {
                    words++;
                }
                inToken = false;
                tokenHasWordChar = false;
            }
            else
            {
                inToken = true;
                if (char.IsLetterOrDigit(c))
                {
                    tokenHasWordChar = true;
                }
            }
        }

        if (inToken && tokenHasWordChar)
        {
            words++;
        }

        return words;
    }
}
