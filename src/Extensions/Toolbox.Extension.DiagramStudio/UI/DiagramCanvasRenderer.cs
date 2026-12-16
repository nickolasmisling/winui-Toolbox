using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Toolbox.Extension.DiagramStudio.Core;
using Windows.Foundation;

namespace Toolbox.Extension.DiagramStudio.UI;

/// <summary>
/// Pure-C# WinUI 3 native vector <see cref="Canvas"/> renderer for Flowcharts, Sequence Diagrams,
/// and ER Diagrams. Renders rounded cards, diamonds, database cylinders, hexagons, subgraph containers,
/// routed polylines with vector arrowheads, sequence lifelines/notes, and ER attribute tables with
/// interactive click-to-highlight selection.
/// </summary>
internal static class DiagramCanvasRenderer
{
    public static void Render(
        Canvas canvas,
        DiagramLayoutResult layout,
        FrameworkElement themeHost,
        string? selectedElementId,
        Action<string?> onElementSelected)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(layout);

        canvas.Children.Clear();
        canvas.Width = Math.Max(300.0, layout.Width);
        canvas.Height = Math.Max(200.0, layout.Height);
        canvas.Background = DiagramTheme.CanvasBackground(themeHost);

        DrawSubtleGrid(canvas, themeHost);

        switch (layout.Kind)
        {
            case DiagramKind.Sequence:
                RenderSequence(canvas, layout, themeHost, selectedElementId, onElementSelected);
                break;
            case DiagramKind.EntityRelationship:
                RenderEntityRelationship(canvas, layout, themeHost, selectedElementId, onElementSelected);
                break;
            default:
                RenderFlowchart(canvas, layout, themeHost, selectedElementId, onElementSelected);
                break;
        }
    }

    private static void DrawSubtleGrid(Canvas canvas, FrameworkElement host)
    {
        const double step = 32.0;
        Brush gridBrush = DiagramTheme.CanvasGridLine(host);

        for (double x = step; x < canvas.Width; x += step)
        {
            canvas.Children.Add(new Line
            {
                X1 = x,
                Y1 = 0,
                X2 = x,
                Y2 = canvas.Height,
                Stroke = gridBrush,
                StrokeThickness = 0.65,
                IsHitTestVisible = false
            });
        }

        for (double y = step; y < canvas.Height; y += step)
        {
            canvas.Children.Add(new Line
            {
                X1 = 0,
                Y1 = y,
                X2 = canvas.Width,
                Y2 = y,
                Stroke = gridBrush,
                StrokeThickness = 0.65,
                IsHitTestVisible = false
            });
        }
    }

    // ==================== FLOWCHART RENDERER ====================

    private static void RenderFlowchart(
        Canvas canvas,
        DiagramLayoutResult layout,
        FrameworkElement host,
        string? selectedId,
        Action<string?> onElementSelected)
    {
        // 1. Subgraph Containers
        foreach (LayoutSubgraphBox sg in layout.SubgraphBoxes)
        {
            (Brush fill, Brush stroke) = DiagramTheme.GetSubgraphPalette(host, sg.ColorIndex);

            var dashedRect = new Rectangle
            {
                Width = sg.Width,
                Height = sg.Height,
                RadiusX = 10,
                RadiusY = 10,
                Fill = fill,
                Stroke = stroke,
                StrokeThickness = 1.4,
                StrokeDashArray = new DoubleCollection { 6, 4 },
                IsHitTestVisible = false
            };
            Canvas.SetLeft(dashedRect, sg.X);
            Canvas.SetTop(dashedRect, sg.Y);
            canvas.Children.Add(dashedRect);

            var titleBadge = new Border
            {
                Background = DiagramTheme.LabelPillFill(host),
                BorderBrush = stroke,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 2, 8, 2),
                IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = sg.Title,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = stroke
                }
            };
            Canvas.SetLeft(titleBadge, sg.X + 12);
            Canvas.SetTop(titleBadge, sg.Y + 8);
            canvas.Children.Add(titleBadge);
        }

        // 2. Edges & Arrowheads
        foreach (LayoutEdge edge in layout.Edges)
        {
            if (edge.Points.Count < 2) continue;

            bool isConnected = !string.IsNullOrEmpty(selectedId) &&
                               (string.Equals(edge.FromId, selectedId, StringComparison.Ordinal) ||
                                string.Equals(edge.ToId, selectedId, StringComparison.Ordinal));

            Brush stroke = isConnected
                ? DiagramTheme.SelectedHighlightBrush(host)
                : (edge.IsBackEdge
                    ? DiagramTheme.BackEdgeStroke(host)
                    : (edge.Style == EdgeStyle.Thick ? DiagramTheme.AccentBrush(host) : DiagramTheme.EdgeStroke(host)));

            double thickness = isConnected ? 2.8 : (edge.Style == EdgeStyle.Thick ? 2.6 : 1.8);

            var polyline = new Polyline
            {
                Stroke = stroke,
                StrokeThickness = thickness,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                IsHitTestVisible = false
            };
            if (edge.Style == EdgeStyle.Dashed)
            {
                polyline.StrokeDashArray = new DoubleCollection { 6, 4 };
            }

            var pts = new PointCollection();
            foreach (LayoutPoint pt in edge.Points)
            {
                pts.Add(new Point(pt.X, pt.Y));
            }
            polyline.Points = pts;
            canvas.Children.Add(polyline);

            if (edge.HasArrowHead)
            {
                LayoutPoint fromPt = edge.Points[^2];
                LayoutPoint tipPt = edge.Points[^1];
                canvas.Children.Add(MakeArrowHead(fromPt, tipPt, stroke, isConnected ? 11.0 : 9.5));
            }

            if (!string.IsNullOrWhiteSpace(edge.Label))
            {
                AddCenteredPill(
                    canvas,
                    edge.Label,
                    edge.LabelPos.X,
                    edge.LabelPos.Y,
                    host,
                    isConnected ? DiagramTheme.SelectedHighlightBrush(host) : DiagramTheme.SecondaryText(host),
                    isConnected ? DiagramTheme.SelectedHighlightBrush(host) : DiagramTheme.LabelPillBorder(host));
            }
        }

        // 3. Nodes (interactive click-to-select)
        foreach (LayoutNode node in layout.Nodes)
        {
            bool isSelected = !string.IsNullOrEmpty(selectedId) &&
                              string.Equals(node.Id, selectedId, StringComparison.Ordinal);

            UIElement nodeVisual = BuildFlowchartNodeVisual(node, host, isSelected, onElementSelected);
            Canvas.SetLeft(nodeVisual, node.X);
            Canvas.SetTop(nodeVisual, node.Y);
            canvas.Children.Add(nodeVisual);
        }
    }

    private static UIElement BuildFlowchartNodeVisual(
        LayoutNode node,
        FrameworkElement host,
        bool isSelected,
        Action<string?> onElementSelected)
    {
        (Brush fill, Brush baseStroke, Brush capFill) = DiagramTheme.GetShapePalette(host, node.Shape);
        Brush stroke = isSelected ? DiagramTheme.SelectedHighlightBrush(host) : baseStroke;
        double strokeThickness = isSelected ? 2.8 : 1.7;

        var container = new Grid
        {
            Width = node.Width,
            Height = node.Height
        };

        if (isSelected)
        {
            container.Children.Add(new Border
            {
                Margin = new Thickness(-5),
                CornerRadius = new CornerRadius(node.Shape == NodeShape.Stadium ? (node.Height / 2.0) + 5 : 12),
                Background = DiagramTheme.SelectedHaloBrush(host),
                IsHitTestVisible = false
            });
        }

        switch (node.Shape)
        {
            case NodeShape.Diamond:
            {
                var diamond = new Polygon
                {
                    Fill = fill,
                    Stroke = stroke,
                    StrokeThickness = strokeThickness,
                    StrokeLineJoin = PenLineJoin.Round,
                    Points = new PointCollection
                    {
                        new(node.Width / 2.0, 1),
                        new(node.Width - 1, node.Height / 2.0),
                        new(node.Width / 2.0, node.Height - 1),
                        new(1, node.Height / 2.0)
                    }
                };
                container.Children.Add(diamond);
                break;
            }
            case NodeShape.Hexagon:
            {
                double indent = Math.Min(20.0, node.Width * 0.16);
                var hex = new Polygon
                {
                    Fill = fill,
                    Stroke = stroke,
                    StrokeThickness = strokeThickness,
                    StrokeLineJoin = PenLineJoin.Round,
                    Points = new PointCollection
                    {
                        new(indent, 1),
                        new(node.Width - indent, 1),
                        new(node.Width - 1, node.Height / 2.0),
                        new(node.Width - indent, node.Height - 1),
                        new(indent, node.Height - 1),
                        new(1, node.Height / 2.0)
                    }
                };
                container.Children.Add(hex);
                break;
            }
            case NodeShape.Cylinder:
            {
                const double capH = 18.0;
                double halfCap = capH / 2.0;
                double bodyH = Math.Max(12.0, node.Height - capH);

                var cylCanvas = new Canvas
                {
                    Width = node.Width,
                    Height = node.Height
                };

                var bottomCap = new Ellipse
                {
                    Width = node.Width,
                    Height = capH,
                    Fill = fill,
                    Stroke = stroke,
                    StrokeThickness = strokeThickness
                };
                Canvas.SetTop(bottomCap, node.Height - capH);
                cylCanvas.Children.Add(bottomCap);

                var bodyRect = new Rectangle
                {
                    Width = node.Width,
                    Height = bodyH,
                    Fill = fill
                };
                Canvas.SetTop(bodyRect, halfCap);
                cylCanvas.Children.Add(bodyRect);

                cylCanvas.Children.Add(new Line
                {
                    X1 = strokeThickness / 2.0,
                    Y1 = halfCap,
                    X2 = strokeThickness / 2.0,
                    Y2 = node.Height - halfCap,
                    Stroke = stroke,
                    StrokeThickness = strokeThickness
                });
                cylCanvas.Children.Add(new Line
                {
                    X1 = node.Width - (strokeThickness / 2.0),
                    Y1 = halfCap,
                    X2 = node.Width - (strokeThickness / 2.0),
                    Y2 = node.Height - halfCap,
                    Stroke = stroke,
                    StrokeThickness = strokeThickness
                });

                var topCap = new Ellipse
                {
                    Width = node.Width,
                    Height = capH,
                    Fill = capFill,
                    Stroke = stroke,
                    StrokeThickness = strokeThickness
                };
                Canvas.SetTop(topCap, 0);
                cylCanvas.Children.Add(topCap);

                container.Children.Add(cylCanvas);
                break;
            }
            default:
            {
                double radius = node.Shape switch
                {
                    NodeShape.Stadium => node.Height / 2.0,
                    NodeShape.Rounded => 12.0,
                    _ => 6.0
                };
                container.Children.Add(new Border
                {
                    Background = fill,
                    BorderBrush = stroke,
                    BorderThickness = new Thickness(strokeThickness),
                    CornerRadius = new CornerRadius(radius)
                });
                break;
            }
        }

        var label = new TextBlock
        {
            Text = node.Label,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = DiagramTheme.PrimaryText(host),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = node.Shape switch
            {
                NodeShape.Diamond => new Thickness(22, 10, 22, 10),
                NodeShape.Cylinder => new Thickness(12, 16, 12, 8),
                NodeShape.Hexagon => new Thickness(20, 6, 20, 6),
                _ => new Thickness(12, 6, 12, 6)
            },
            IsHitTestVisible = false
        };
        container.Children.Add(label);

        ToolTipService.SetToolTip(container, $"{node.Id} ({node.Shape}) — click to inspect connections");
        string capturedId = node.Id;
        container.Tapped += (_, e) =>
        {
            e.Handled = true;
            onElementSelected(capturedId);
        };

        return container;
    }

    // ==================== SEQUENCE DIAGRAM RENDERER ====================

    private static void RenderSequence(
        Canvas canvas,
        DiagramLayoutResult layout,
        FrameworkElement host,
        string? selectedId,
        Action<string?> onElementSelected)
    {
        // 1. Vertical Lifelines
        foreach (LayoutSequenceLifeline ll in layout.SequenceLifelines)
        {
            bool isSelected = !string.IsNullOrEmpty(selectedId) &&
                              string.Equals(ll.ParticipantId, selectedId, StringComparison.Ordinal);

            canvas.Children.Add(new Line
            {
                X1 = ll.LifelineX,
                Y1 = ll.LifelineTopY,
                X2 = ll.LifelineX,
                Y2 = ll.LifelineBottomY,
                Stroke = isSelected ? DiagramTheme.SelectedHighlightBrush(host) : DiagramTheme.LifelineStroke(host),
                StrokeThickness = isSelected ? 2.4 : 1.6,
                StrokeDashArray = new DoubleCollection { 5, 5 },
                IsHitTestVisible = false
            });
        }

        // 2. Top & Bottom Participant Cards
        foreach (LayoutSequenceLifeline ll in layout.SequenceLifelines)
        {
            bool isSelected = !string.IsNullOrEmpty(selectedId) &&
                              string.Equals(ll.ParticipantId, selectedId, StringComparison.Ordinal);
            Brush accent = isSelected
                ? DiagramTheme.SelectedHighlightBrush(host)
                : DiagramTheme.GetSeriesAccent(host, ll.ColorIndex);

            AddParticipantCard(canvas, ll.BoxX, ll.BoxY, ll.BoxWidth, ll.BoxHeight, ll, host, accent, isSelected, onElementSelected);
            AddParticipantCard(canvas, ll.BoxX, ll.LifelineBottomY, ll.BoxWidth, ll.BoxHeight, ll, host, accent, isSelected, onElementSelected);
        }

        // 3. Message Arrows & Notes
        foreach (LayoutSequenceArrow arrow in layout.SequenceArrows)
        {
            if (arrow.IsNote)
            {
                var noteCard = new Border
                {
                    Width = arrow.NoteWidth,
                    Height = arrow.NoteHeight,
                    Background = DiagramTheme.NoteFill(host),
                    BorderBrush = DiagramTheme.NoteBorder(host),
                    BorderThickness = new Thickness(1.4),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 4, 10, 4),
                    Child = new TextBlock
                    {
                        Text = arrow.Label,
                        FontSize = 11.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = DiagramTheme.NoteText(host),
                        TextAlignment = TextAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    }
                };
                Canvas.SetLeft(noteCard, arrow.NoteX);
                Canvas.SetTop(noteCard, arrow.NoteY);
                canvas.Children.Add(noteCard);
                continue;
            }

            if (arrow.Points.Count < 2) continue;

            bool isConnected = !string.IsNullOrEmpty(selectedId) &&
                               (string.Equals(arrow.FromId, selectedId, StringComparison.Ordinal) ||
                                string.Equals(arrow.ToId, selectedId, StringComparison.Ordinal));

            Brush stroke = isConnected
                ? DiagramTheme.SelectedHighlightBrush(host)
                : (arrow.Style == EdgeStyle.Dashed ? DiagramTheme.EdgeStroke(host) : DiagramTheme.AccentBrush(host));

            var polyline = new Polyline
            {
                Stroke = stroke,
                StrokeThickness = isConnected ? 2.6 : 1.9,
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false
            };
            if (arrow.Style == EdgeStyle.Dashed)
            {
                polyline.StrokeDashArray = new DoubleCollection { 6, 4 };
            }

            var pts = new PointCollection();
            foreach (LayoutPoint pt in arrow.Points)
            {
                pts.Add(new Point(pt.X, pt.Y));
            }
            polyline.Points = pts;
            canvas.Children.Add(polyline);

            canvas.Children.Add(MakeArrowHead(arrow.Points[^2], arrow.Points[^1], stroke, 9.5));

            if (!string.IsNullOrWhiteSpace(arrow.Label))
            {
                AddCenteredPill(
                    canvas,
                    arrow.Label,
                    arrow.LabelPos.X,
                    arrow.LabelPos.Y,
                    host,
                    isConnected ? DiagramTheme.SelectedHighlightBrush(host) : DiagramTheme.PrimaryText(host),
                    isConnected ? DiagramTheme.SelectedHighlightBrush(host) : DiagramTheme.LabelPillBorder(host));
            }
        }
    }

    private static void AddParticipantCard(
        Canvas canvas,
        double x,
        double y,
        double w,
        double h,
        LayoutSequenceLifeline ll,
        FrameworkElement host,
        Brush accent,
        bool isSelected,
        Action<string?> onElementSelected)
    {
        var card = new Border
        {
            Width = w,
            Height = h,
            Background = isSelected ? DiagramTheme.SelectedHaloBrush(host) : DiagramTheme.ErCardFill(host),
            BorderBrush = accent,
            BorderThickness = new Thickness(isSelected ? 2.6 : 1.8),
            CornerRadius = new CornerRadius(ll.IsActor ? h / 2.0 : 8.0),
            Padding = new Thickness(10, 4, 10, 4),
            Child = new TextBlock
            {
                Text = ll.Label,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = DiagramTheme.PrimaryText(host),
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            }
        };

        ToolTipService.SetToolTip(card, $"{ll.Label} ({ll.ParticipantId}) — click to inspect messages");
        string capturedId = ll.ParticipantId;
        card.Tapped += (_, e) =>
        {
            e.Handled = true;
            onElementSelected(capturedId);
        };

        Canvas.SetLeft(card, x);
        Canvas.SetTop(card, y);
        canvas.Children.Add(card);
    }

    // ==================== ER DIAGRAM RENDERER ====================

    private static void RenderEntityRelationship(
        Canvas canvas,
        DiagramLayoutResult layout,
        FrameworkElement host,
        string? selectedId,
        Action<string?> onElementSelected)
    {
        // 1. Relationship Connectors
        foreach (LayoutErLink link in layout.ErLinks)
        {
            if (link.Points.Count < 2) continue;

            bool isConnected = !string.IsNullOrEmpty(selectedId) &&
                               (string.Equals(link.Left, selectedId, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(link.Right, selectedId, StringComparison.OrdinalIgnoreCase));

            Brush stroke = isConnected ? DiagramTheme.SelectedHighlightBrush(host) : DiagramTheme.EdgeStroke(host);
            var polyline = new Polyline
            {
                Stroke = stroke,
                StrokeThickness = isConnected ? 2.6 : 1.8,
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false
            };
            if (!link.IsIdentifying)
            {
                polyline.StrokeDashArray = new DoubleCollection { 6, 4 };
            }

            var pts = new PointCollection();
            foreach (LayoutPoint pt in link.Points)
            {
                pts.Add(new Point(pt.X, pt.Y));
            }
            polyline.Points = pts;
            canvas.Children.Add(polyline);

            // Cardinality endpoint badges
            AddCenteredPill(
                canvas,
                DiagramSvgExporter.FormatCardinality(link.LeftSymbol),
                link.LeftCardinalityPos.X,
                link.LeftCardinalityPos.Y,
                host,
                DiagramTheme.AccentBrush(host),
                stroke,
                fontSize: 10.5);

            AddCenteredPill(
                canvas,
                DiagramSvgExporter.FormatCardinality(link.RightSymbol),
                link.RightCardinalityPos.X,
                link.RightCardinalityPos.Y,
                host,
                DiagramTheme.AccentBrush(host),
                stroke,
                fontSize: 10.5);

            if (!string.IsNullOrWhiteSpace(link.Label))
            {
                AddCenteredPill(
                    canvas,
                    link.Label,
                    link.LabelPos.X,
                    link.LabelPos.Y,
                    host,
                    isConnected ? DiagramTheme.SelectedHighlightBrush(host) : DiagramTheme.SecondaryText(host),
                    isConnected ? DiagramTheme.SelectedHighlightBrush(host) : DiagramTheme.LabelPillBorder(host));
            }
        }

        // 2. Entity Cards with PK/FK/UK badges
        foreach (LayoutErBox box in layout.ErBoxes)
        {
            bool isSelected = !string.IsNullOrEmpty(selectedId) &&
                              string.Equals(box.Name, selectedId, StringComparison.OrdinalIgnoreCase);
            Brush accent = isSelected
                ? DiagramTheme.SelectedHighlightBrush(host)
                : DiagramTheme.GetSeriesAccent(host, box.ColorIndex);

            var cardGrid = new Grid();
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(box.HeaderHeight) });
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var header = new Border
            {
                Background = DiagramTheme.ErHeaderFill(host),
                BorderBrush = accent,
                BorderThickness = new Thickness(0, 0, 0, 1.2),
                CornerRadius = new CornerRadius(7, 7, 0, 0),
                Padding = new Thickness(10, 0, 10, 0),
                Child = new TextBlock
                {
                    Text = box.Name,
                    FontSize = 13,
                    FontWeight = FontWeights.Bold,
                    Foreground = DiagramTheme.PrimaryText(host),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            };
            Grid.SetRow(header, 0);
            cardGrid.Children.Add(header);

            var rowsStack = new StackPanel { Padding = new Thickness(0, 4, 0, 4) };
            if (box.Attributes.Count == 0)
            {
                rowsStack.Children.Add(new TextBlock
                {
                    Text = "(no attributes)",
                    FontSize = 11,
                    FontStyle = Windows.UI.Text.FontStyle.Italic,
                    Foreground = DiagramTheme.SecondaryText(host),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 4, 0, 4)
                });
            }
            else
            {
                for (int i = 0; i < box.Attributes.Count; i++)
                {
                    ErAttribute attr = box.Attributes[i];
                    var rowGrid = new Grid
                    {
                        Height = box.RowHeight,
                        Padding = new Thickness(10, 0, 10, 0),
                        ColumnSpacing = 6,
                        Background = i % 2 == 1 ? DiagramTheme.ErZebraFill(host) : null
                    };
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var keysStack = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 3,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    if (attr.IsPrimaryKey) keysStack.Children.Add(MakeKeyChip("PK", DiagramTheme.PkBackground(host), DiagramTheme.PkForeground(host)));
                    if (attr.IsForeignKey) keysStack.Children.Add(MakeKeyChip("FK", DiagramTheme.FkBackground(host), DiagramTheme.FkForeground(host)));
                    if (attr.IsUnique) keysStack.Children.Add(MakeKeyChip("UK", DiagramTheme.UkBackground(host), DiagramTheme.UkForeground(host)));

                    Grid.SetColumn(keysStack, 0);
                    rowGrid.Children.Add(keysStack);

                    var nameTb = new TextBlock
                    {
                        Text = attr.Name,
                        FontFamily = DiagramTheme.MonospaceFont,
                        FontSize = 11.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = DiagramTheme.PrimaryText(host),
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    Grid.SetColumn(nameTb, 1);
                    rowGrid.Children.Add(nameTb);

                    var typeTb = new TextBlock
                    {
                        Text = attr.Type,
                        FontFamily = DiagramTheme.MonospaceFont,
                        FontSize = 11,
                        Foreground = DiagramTheme.SecondaryText(host),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(typeTb, 2);
                    rowGrid.Children.Add(typeTb);

                    rowsStack.Children.Add(rowGrid);
                }
            }

            Grid.SetRow(rowsStack, 1);
            cardGrid.Children.Add(rowsStack);

            var cardBorder = new Border
            {
                Width = box.Width,
                Height = box.Height,
                Background = DiagramTheme.ErCardFill(host),
                BorderBrush = accent,
                BorderThickness = new Thickness(isSelected ? 2.8 : 1.8),
                CornerRadius = new CornerRadius(8),
                Child = cardGrid
            };

            ToolTipService.SetToolTip(cardBorder, $"{box.Name} ({box.Attributes.Count} attributes) — click to inspect relationships");
            string capturedName = box.Name;
            cardBorder.Tapped += (_, e) =>
            {
                e.Handled = true;
                onElementSelected(capturedName);
            };

            Canvas.SetLeft(cardBorder, box.X);
            Canvas.SetTop(cardBorder, box.Y);
            canvas.Children.Add(cardBorder);
        }
    }

    // ==================== SHARED GEOMETRY HELPERS ====================

    private static Polygon MakeArrowHead(LayoutPoint from, LayoutPoint tip, Brush fill, double size)
    {
        double dx = tip.X - from.X;
        double dy = tip.Y - from.Y;
        double len = Math.Sqrt((dx * dx) + (dy * dy));
        if (len < 1e-4)
        {
            dx = 1;
            dy = 0;
            len = 1;
        }

        double ux = dx / len;
        double uy = dy / len;
        double px = -uy;
        double py = ux;

        double halfWidth = size * 0.44;
        var baseCenter = new Point(tip.X - (ux * size), tip.Y - (uy * size));
        var left = new Point(baseCenter.X + (px * halfWidth), baseCenter.Y + (py * halfWidth));
        var right = new Point(baseCenter.X - (px * halfWidth), baseCenter.Y - (py * halfWidth));

        return new Polygon
        {
            Fill = fill,
            IsHitTestVisible = false,
            Points = new PointCollection
            {
                new(tip.X, tip.Y),
                left,
                right
            }
        };
    }

    private static void AddCenteredPill(
        Canvas canvas,
        string text,
        double cx,
        double cy,
        FrameworkElement host,
        Brush foreground,
        Brush borderBrush,
        double fontSize = 11.0)
    {
        double estWidth = Math.Max(26.0, (text.Length * (fontSize * 0.64)) + 18.0);
        double estHeight = fontSize + 10.0;

        var pill = new Border
        {
            MinWidth = estWidth,
            Height = estHeight,
            Background = DiagramTheme.LabelPillFill(host),
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(estHeight / 2.0),
            Padding = new Thickness(7, 1, 7, 1),
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = text,
                FontSize = fontSize,
                FontWeight = FontWeights.SemiBold,
                Foreground = foreground,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            }
        };

        Canvas.SetLeft(pill, cx - (estWidth / 2.0));
        Canvas.SetTop(pill, cy - (estHeight / 2.0));
        canvas.Children.Add(pill);
    }

    private static Border MakeKeyChip(string text, Brush background, Brush foreground)
    {
        return new Border
        {
            Background = background,
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(4, 1, 4, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontSize = 9.5,
                FontWeight = FontWeights.Bold,
                Foreground = foreground
            }
        };
    }
}
