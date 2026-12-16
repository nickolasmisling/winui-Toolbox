using System;
using System.Collections.Generic;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Toolbox.Extension.MarkdownStudio.Core;
using Windows.UI.Text;

namespace Toolbox.Extension.MarkdownStudio.UI;

/// <summary>
/// Result of rendering a <see cref="MarkdownDocument"/> into native WinUI 3 controls.
/// </summary>
internal sealed record PreviewRenderResult(
    UIElement RootElement,
    IReadOnlyDictionary<string, FrameworkElement> AnchorElements,
    IReadOnlyDictionary<int, FrameworkElement> LineElements);

/// <summary>
/// Zero-WebView2 native WinUI 3 renderer that converts <see cref="MarkdownDocument"/> AST nodes
/// into styled headings, inline <see cref="RichTextBlock"/> runs, bordered Code Block Cards
/// (with Copy + JSON Schema handoff), styled blockquotes, clickable task checkboxes,
/// bordered tables, and dividers.
/// </summary>
internal sealed class MarkdownPreviewRenderer
{
    private readonly FrameworkElement _themeHost;
    private readonly Action<int, bool> _onToggleTask;
    private readonly Action<string> _onCopyCode;
    private readonly Action<string, string> _onSendJsonToSchema;
    private readonly Action<string> _onOpenLink;

    public MarkdownPreviewRenderer(
        FrameworkElement themeHost,
        Action<int, bool> onToggleTask,
        Action<string> onCopyCode,
        Action<string, string> onSendJsonToSchema,
        Action<string> onOpenLink)
    {
        _themeHost = themeHost;
        _onToggleTask = onToggleTask;
        _onCopyCode = onCopyCode;
        _onSendJsonToSchema = onSendJsonToSchema;
        _onOpenLink = onOpenLink;
    }

    public PreviewRenderResult Render(MarkdownDocument document)
    {
        var anchorMap = new Dictionary<string, FrameworkElement>(StringComparer.OrdinalIgnoreCase);
        var lineMap = new Dictionary<int, FrameworkElement>();

        var container = new StackPanel
        {
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        if (document.Blocks.Count == 0)
        {
            container.Children.Add(new TextBlock
            {
                Text = "Start typing Markdown on the left to see live native WinUI 3 preview…",
                FontSize = 13.5,
                FontStyle = FontStyle.Italic,
                Foreground = MarkdownTheme.MutedText(_themeHost),
                Margin = new Thickness(4, 20, 4, 20),
                TextWrapping = TextWrapping.Wrap
            });
            return new PreviewRenderResult(container, anchorMap, lineMap);
        }

        RenderBlockList(document.Blocks, container, anchorMap, lineMap, isInBlockquote: false);
        return new PreviewRenderResult(container, anchorMap, lineMap);
    }

    private void RenderBlockList(
        IReadOnlyList<MarkdownBlock> blocks,
        StackPanel parent,
        Dictionary<string, FrameworkElement> anchorMap,
        Dictionary<int, FrameworkElement> lineMap,
        bool isInBlockquote)
    {
        for (int i = 0; i < blocks.Count; i++)
        {
            MarkdownBlock block = blocks[i];
            FrameworkElement element = block switch
            {
                HeadingBlock h => BuildHeading(h, isFirst: i == 0 && !isInBlockquote, anchorMap),
                ParagraphBlock p => BuildParagraph(p, isInBlockquote),
                CodeBlock c => BuildCodeBlockCard(c),
                BlockquoteBlock bq => BuildBlockquote(bq, anchorMap, lineMap),
                ListBlock list => BuildList(list, isInBlockquote),
                TableBlock table => BuildTable(table),
                HorizontalRuleBlock => BuildHorizontalRule(),
                _ => new Grid()
            };

            lineMap.TryAdd(block.StartLineIndex, element);
            parent.Children.Add(element);
        }
    }

    private FrameworkElement BuildHeading(
        HeadingBlock heading,
        bool isFirst,
        Dictionary<string, FrameworkElement> anchorMap)
    {
        double fontSize = heading.Level switch
        {
            1 => 24,
            2 => 19.5,
            3 => 16.5,
            4 => 14.5,
            5 => 13.5,
            _ => 12.5
        };

        FontWeight weight = heading.Level <= 2 ? FontWeights.Bold : FontWeights.SemiBold;
        Brush foreground = heading.Level <= 4
            ? MarkdownTheme.PrimaryText(_themeHost)
            : MarkdownTheme.SecondaryText(_themeHost);

        var rtb = CreateRichTextBlock(fontSize, weight, foreground, lineHeight: fontSize * 1.32);
        var para = new Paragraph();
        PopulateInlines(heading.Inlines, para.Inlines, isStrikethroughParent: false, isInsideLink: false);
        rtb.Blocks.Add(para);

        var stack = new StackPanel
        {
            Spacing = heading.Level <= 2 ? 6 : 0,
            Margin = new Thickness(0, isFirst ? 0 : (heading.Level <= 2 ? 10 : 6), 0, 2)
        };
        stack.Children.Add(rtb);

        if (heading.Level <= 2)
        {
            stack.Children.Add(new Border
            {
                Height = 1,
                Background = MarkdownTheme.DividerBrush(_themeHost),
                HorizontalAlignment = HorizontalAlignment.Stretch
            });
        }

        anchorMap[heading.AnchorId] = stack;
        return stack;
    }

    private FrameworkElement BuildParagraph(ParagraphBlock paragraph, bool isInBlockquote)
    {
        Brush fg = isInBlockquote
            ? MarkdownTheme.SecondaryText(_themeHost)
            : MarkdownTheme.PrimaryText(_themeHost);

        var rtb = CreateRichTextBlock(13.5, FontWeights.Normal, fg, lineHeight: 22);
        var para = new Paragraph();
        PopulateInlines(paragraph.Inlines, para.Inlines, isStrikethroughParent: false, isInsideLink: false);
        rtb.Blocks.Add(para);
        return rtb;
    }

    private FrameworkElement BuildCodeBlockCard(CodeBlock codeBlock)
    {
        string lang = string.IsNullOrWhiteSpace(codeBlock.Language) ? "text" : codeBlock.Language.Trim();
        bool isJson = lang.Equals("json", StringComparison.OrdinalIgnoreCase) ||
                      lang.Equals("jsonc", StringComparison.OrdinalIgnoreCase);

        var cardGrid = new Grid();
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Header bar: Language pill + optional "Generate JSON Schema" + "Copy"
        var headerGrid = new Grid
        {
            Background = MarkdownTheme.CodeHeaderBackground(_themeHost),
            Padding = new Thickness(10, 6, 8, 6),
            BorderBrush = MarkdownTheme.CardBorder(_themeHost),
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var langBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 2, 7, 2),
            Background = isJson
                ? MarkdownTheme.JsonAccentBackground(_themeHost)
                : MarkdownTheme.SubtleSurface(_themeHost),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = lang.ToUpperInvariant(),
                FontFamily = MarkdownTheme.MonospaceFont,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = isJson
                    ? MarkdownTheme.JsonAccentForeground(_themeHost)
                    : MarkdownTheme.SecondaryText(_themeHost)
            }
        };
        Grid.SetColumn(langBadge, 0);
        headerGrid.Children.Add(langBadge);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (isJson)
        {
            var schemaBtn = new Button
            {
                Padding = new Thickness(9, 3, 9, 3),
                MinHeight = 25,
                Background = MarkdownTheme.JsonAccentBackground(_themeHost),
                BorderBrush = MarkdownTheme.JsonAccentForeground(_themeHost),
                BorderThickness = new Thickness(1),
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 5,
                    Children =
                    {
                        MarkdownTheme.MakeIcon("\uE943", 12, MarkdownTheme.JsonAccentForeground(_themeHost)),
                        new TextBlock
                        {
                            Text = "Generate JSON Schema",
                            FontSize = 11.5,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = MarkdownTheme.JsonAccentForeground(_themeHost),
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    }
                }
            };
            ToolTipService.SetToolTip(schemaBtn, "Infer a JSON Schema from this JSON block in JSON Schema Builder");
            string capturedCode = codeBlock.Code;
            schemaBtn.Click += (_, _) => _onSendJsonToSchema(capturedCode, "Markdown JSON Block");
            actions.Children.Add(schemaBtn);
        }

        var copyLabel = new TextBlock
        {
            Text = "Copy",
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        var copyBtn = new Button
        {
            Padding = new Thickness(8, 3, 8, 3),
            MinHeight = 25,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    MarkdownTheme.MakeIcon("\uE8C8", 11.5),
                    copyLabel
                }
            }
        };
        ToolTipService.SetToolTip(copyBtn, $"Copy {lang} code to clipboard");
        string codeToCopy = codeBlock.Code;
        copyBtn.Click += (_, _) =>
        {
            _onCopyCode(codeToCopy);
            copyLabel.Text = "Copied";
        };
        actions.Children.Add(copyBtn);

        Grid.SetColumn(actions, 2);
        headerGrid.Children.Add(actions);

        Grid.SetRow(headerGrid, 0);
        cardGrid.Children.Add(headerGrid);

        // Code body
        var codeText = new TextBlock
        {
            Text = codeBlock.Code,
            FontFamily = MarkdownTheme.MonospaceFont,
            FontSize = 12.5,
            Foreground = MarkdownTheme.PrimaryText(_themeHost),
            IsTextSelectionEnabled = true,
            TextWrapping = TextWrapping.NoWrap,
            Padding = new Thickness(12, 10, 12, 10)
        };

        var codeScroll = new ScrollViewer
        {
            Content = codeText,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        Grid.SetRow(codeScroll, 1);
        cardGrid.Children.Add(codeScroll);

        return new Border
        {
            Background = MarkdownTheme.CodeCardBackground(_themeHost),
            BorderBrush = MarkdownTheme.CardBorder(_themeHost),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Margin = new Thickness(0, 2, 0, 2),
            Child = cardGrid
        };
    }

    private FrameworkElement BuildBlockquote(
        BlockquoteBlock blockquote,
        Dictionary<string, FrameworkElement> anchorMap,
        Dictionary<int, FrameworkElement> lineMap)
    {
        var innerStack = new StackPanel
        {
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        RenderBlockList(blockquote.Children, innerStack, anchorMap, lineMap, isInBlockquote: true);

        return new Border
        {
            Background = MarkdownTheme.BlockquoteBackground(_themeHost),
            BorderBrush = MarkdownTheme.BlockquoteAccent(_themeHost),
            BorderThickness = new Thickness(3.5, 0, 0, 0),
            CornerRadius = new CornerRadius(0, 6, 6, 0),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 2, 0, 2),
            Child = innerStack
        };
    }

    private FrameworkElement BuildList(ListBlock list, bool isInBlockquote)
    {
        var listStack = new StackPanel
        {
            Spacing = 5,
            Margin = new Thickness(0, 2, 0, 2)
        };

        int number = list.StartNumber;
        foreach (ListItemBlock item in list.Items)
        {
            var row = new Grid
            {
                ColumnSpacing = 8,
                Margin = new Thickness(item.IndentLevel * 18, 0, 0, 0)
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            if (item.IsTaskItem)
            {
                var checkBox = new CheckBox
                {
                    IsChecked = item.IsChecked,
                    MinWidth = 0,
                    MinHeight = 0,
                    Padding = new Thickness(0),
                    Margin = new Thickness(0, 1, 0, 0),
                    VerticalAlignment = VerticalAlignment.Top
                };
                ToolTipService.SetToolTip(checkBox, "Click to toggle task in Markdown source");

                int capturedLine = item.LineIndex;
                // Attach events strictly AFTER initial IsChecked assignment so initial render never re-triggers!
                checkBox.Checked += (_, _) => _onToggleTask(capturedLine, true);
                checkBox.Unchecked += (_, _) => _onToggleTask(capturedLine, false);

                Grid.SetColumn(checkBox, 0);
                row.Children.Add(checkBox);

                Brush fg = item.IsChecked
                    ? MarkdownTheme.MutedText(_themeHost)
                    : (isInBlockquote ? MarkdownTheme.SecondaryText(_themeHost) : MarkdownTheme.PrimaryText(_themeHost));

                var rtb = CreateRichTextBlock(13.5, FontWeights.Normal, fg, lineHeight: 21);
                var para = new Paragraph();
                PopulateInlines(item.Inlines, para.Inlines, isStrikethroughParent: item.IsChecked, isInsideLink: false);
                rtb.Blocks.Add(para);

                Grid.SetColumn(rtb, 1);
                row.Children.Add(rtb);
            }
            else
            {
                string marker = list.IsOrdered
                    ? $"{number}."
                    : item.IndentLevel switch
                    {
                        0 => "•",
                        1 => "◦",
                        _ => "▪"
                    };
                number++;

                var markerText = new TextBlock
                {
                    Text = marker,
                    FontSize = 13.5,
                    FontWeight = list.IsOrdered ? FontWeights.SemiBold : FontWeights.Bold,
                    Foreground = MarkdownTheme.AccentText(_themeHost),
                    MinWidth = list.IsOrdered ? 20 : 12,
                    TextAlignment = list.IsOrdered ? TextAlignment.Right : TextAlignment.Center,
                    Margin = new Thickness(2, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Top
                };
                Grid.SetColumn(markerText, 0);
                row.Children.Add(markerText);

                Brush fg = isInBlockquote
                    ? MarkdownTheme.SecondaryText(_themeHost)
                    : MarkdownTheme.PrimaryText(_themeHost);

                var rtb = CreateRichTextBlock(13.5, FontWeights.Normal, fg, lineHeight: 21);
                var para = new Paragraph();
                PopulateInlines(item.Inlines, para.Inlines, isStrikethroughParent: false, isInsideLink: false);
                rtb.Blocks.Add(para);

                Grid.SetColumn(rtb, 1);
                row.Children.Add(rtb);
            }

            listStack.Children.Add(row);
        }

        return listStack;
    }

    private FrameworkElement BuildTable(TableBlock table)
    {
        int colCount = table.Headers.Count;
        if (colCount == 0)
        {
            return new Grid();
        }

        var grid = new Grid();
        for (int c = 0; c < colCount; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = GridLength.Auto,
                MinWidth = 110
            });
        }

        // Header row
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int c = 0; c < colCount; c++)
        {
            TableColumnAlignment align = c < table.Alignments.Count ? table.Alignments[c] : TableColumnAlignment.Left;
            var rtb = CreateRichTextBlock(12.5, FontWeights.SemiBold, MarkdownTheme.PrimaryText(_themeHost), lineHeight: 19);
            rtb.TextAlignment = ToTextAlignment(align);
            rtb.MaxWidth = 340;
            var para = new Paragraph();
            PopulateInlines(table.Headers[c], para.Inlines, isStrikethroughParent: false, isInsideLink: false);
            rtb.Blocks.Add(para);

            var cell = new Border
            {
                Background = MarkdownTheme.TableHeaderBackground(_themeHost),
                BorderBrush = MarkdownTheme.DividerBrush(_themeHost),
                BorderThickness = new Thickness(c == 0 ? 0 : 1, 0, 0, 1),
                Padding = new Thickness(11, 7, 11, 7),
                Child = rtb
            };

            Grid.SetRow(cell, 0);
            Grid.SetColumn(cell, c);
            grid.Children.Add(cell);
        }

        // Body rows
        for (int r = 0; r < table.Rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            IReadOnlyList<IReadOnlyList<MarkdownInline>> rowCells = table.Rows[r];
            bool striped = (r & 1) == 1;
            Brush rowBg = striped ? MarkdownTheme.TableStripeBackground(_themeHost) : MarkdownTheme.PreviewSurface(_themeHost);

            for (int c = 0; c < colCount; c++)
            {
                TableColumnAlignment align = c < table.Alignments.Count ? table.Alignments[c] : TableColumnAlignment.Left;
                var rtb = CreateRichTextBlock(12.5, FontWeights.Normal, MarkdownTheme.PrimaryText(_themeHost), lineHeight: 19);
                rtb.TextAlignment = ToTextAlignment(align);
                rtb.MaxWidth = 340;

                var para = new Paragraph();
                if (c < rowCells.Count)
                {
                    PopulateInlines(rowCells[c], para.Inlines, isStrikethroughParent: false, isInsideLink: false);
                }
                rtb.Blocks.Add(para);

                var cell = new Border
                {
                    Background = rowBg,
                    BorderBrush = MarkdownTheme.DividerBrush(_themeHost),
                    BorderThickness = new Thickness(c == 0 ? 0 : 1, 0, 0, r == table.Rows.Count - 1 ? 0 : 1),
                    Padding = new Thickness(11, 6, 11, 6),
                    Child = rtb
                };

                Grid.SetRow(cell, r + 1);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }

        var scroll = new ScrollViewer
        {
            Content = grid,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        return new Border
        {
            BorderBrush = MarkdownTheme.CardBorder(_themeHost),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Margin = new Thickness(0, 2, 0, 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = scroll
        };
    }

    private FrameworkElement BuildHorizontalRule()
    {
        return new Border
        {
            Height = 1,
            Background = MarkdownTheme.DividerBrush(_themeHost),
            Margin = new Thickness(0, 8, 0, 8),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
    }

    private static RichTextBlock CreateRichTextBlock(
        double fontSize,
        FontWeight fontWeight,
        Brush foreground,
        double lineHeight)
    {
        return new RichTextBlock
        {
            FontSize = fontSize,
            FontWeight = fontWeight,
            Foreground = foreground,
            LineHeight = lineHeight,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        };
    }

    private void PopulateInlines(
        IReadOnlyList<MarkdownInline> inlines,
        InlineCollection target,
        bool isStrikethroughParent,
        bool isInsideLink)
    {
        foreach (MarkdownInline inline in inlines)
        {
            switch (inline)
            {
                case TextInline t:
                {
                    var run = new Run { Text = t.Text };
                    if (isStrikethroughParent)
                    {
                        run.TextDecorations = TextDecorations.Strikethrough;
                    }
                    target.Add(run);
                    break;
                }

                case StrongInline s:
                {
                    var bold = new Bold();
                    PopulateInlines(s.Children, bold.Inlines, isStrikethroughParent, isInsideLink);
                    target.Add(bold);
                    break;
                }

                case EmphasisInline e:
                {
                    var italic = new Italic();
                    PopulateInlines(e.Children, italic.Inlines, isStrikethroughParent, isInsideLink);
                    target.Add(italic);
                    break;
                }

                case StrikethroughInline st:
                {
                    var span = new Span
                    {
                        Foreground = MarkdownTheme.MutedText(_themeHost)
                    };
                    PopulateInlines(st.Children, span.Inlines, isStrikethroughParent: true, isInsideLink);
                    target.Add(span);
                    break;
                }

                case CodeInline c:
                {
                    var run = new Run
                    {
                        Text = c.Code,
                        FontFamily = MarkdownTheme.MonospaceFont,
                        FontSize = 12.5,
                        Foreground = MarkdownTheme.InlineCodeForeground(_themeHost)
                    };
                    if (isStrikethroughParent)
                    {
                        run.TextDecorations = TextDecorations.Strikethrough;
                    }
                    target.Add(run);
                    break;
                }

                case LinkInline l:
                {
                    if (isInsideLink)
                    {
                        var fallback = new Run { Text = l.Text };
                        target.Add(fallback);
                    }
                    else
                    {
                        var hyperlink = new Hyperlink
                        {
                            Foreground = MarkdownTheme.LinkBrush(_themeHost)
                        };
                        string capturedUrl = l.Url;
                        hyperlink.Click += (_, _) => _onOpenLink(capturedUrl);

                        if (l.Children.Count > 0)
                        {
                            PopulateInlines(l.Children, hyperlink.Inlines, isStrikethroughParent, isInsideLink: true);
                        }
                        else
                        {
                            hyperlink.Inlines.Add(new Run { Text = l.Text });
                        }

                        target.Add(hyperlink);
                    }
                    break;
                }

                case LineBreakInline:
                {
                    target.Add(new LineBreak());
                    break;
                }
            }
        }
    }

    private static TextAlignment ToTextAlignment(TableColumnAlignment alignment) => alignment switch
    {
        TableColumnAlignment.Center => TextAlignment.Center,
        TableColumnAlignment.Right => TextAlignment.Right,
        _ => TextAlignment.Left
    };
}
