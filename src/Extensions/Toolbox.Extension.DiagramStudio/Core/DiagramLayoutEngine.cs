using System;
using System.Collections.Generic;
using System.Linq;

namespace Toolbox.Extension.DiagramStudio.Core;

/// <summary>
/// Pure-C# deterministic auto-layout engine for Flowcharts (LR/TD, cycle-safe DFS layering +
/// barycenter crossing minimization + subgraph bounds + border-intersected routing),
/// Sequence Diagrams (lifelines, messages, self-calls, notes), and ER Diagrams (attribute-sized
/// entity cards + orthogonal cardinality-labeled connectors).
/// </summary>
public static class DiagramLayoutEngine
{
    private const double OuterMargin = 48.0;

    public static DiagramLayoutResult ComputeLayout(DiagramDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        return document.Kind switch
        {
            DiagramKind.Sequence => LayoutSequence(document),
            DiagramKind.EntityRelationship => LayoutEntityRelationship(document),
            _ => LayoutFlowchart(document)
        };
    }

    // =========================================================================
    // 1. FLOWCHART LAYOUT (Cycle-Safe Layered Sugiyama-style Auto-Layout)
    // =========================================================================

    private static DiagramLayoutResult LayoutFlowchart(DiagramDocument doc)
    {
        var result = new DiagramLayoutResult
        {
            Kind = DiagramKind.Flowchart,
            Direction = doc.Direction
        };

        if (doc.Nodes.Count == 0)
        {
            result.Width = 420;
            result.Height = 220;
            return result;
        }

        // Declaration order index for deterministic tie-breaking
        var declIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < doc.Nodes.Count; i++)
        {
            declIndex[doc.Nodes[i].Id] = i;
        }

        var subgraphOrder = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < doc.Subgraphs.Count; i++)
        {
            subgraphOrder[doc.Subgraphs[i].Id] = i;
        }

        // Step 1: Cycle-safe DFS back-edge detection
        var outgoing = new Dictionary<string, List<DiagramEdge>>(StringComparer.Ordinal);
        var inDegreeRaw = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (DiagramNode node in doc.Nodes)
        {
            outgoing[node.Id] = new List<DiagramEdge>();
            inDegreeRaw[node.Id] = 0;
        }

        foreach (DiagramEdge edge in doc.Edges)
        {
            if (outgoing.ContainsKey(edge.FromId) && inDegreeRaw.ContainsKey(edge.ToId))
            {
                outgoing[edge.FromId].Add(edge);
                if (!string.Equals(edge.FromId, edge.ToId, StringComparison.Ordinal))
                {
                    inDegreeRaw[edge.ToId]++;
                }
            }
        }

        var backEdgeIds = new HashSet<string>(StringComparer.Ordinal);
        var visitState = new Dictionary<string, int>(StringComparer.Ordinal); // 0=unvisited, 1=visiting, 2=visited
        foreach (DiagramNode node in doc.Nodes)
        {
            visitState[node.Id] = 0;
        }

        void RunDfs(string u)
        {
            visitState[u] = 1;
            foreach (DiagramEdge edge in outgoing[u])
            {
                string v = edge.ToId;
                if (string.Equals(u, v, StringComparison.Ordinal) || visitState[v] == 1)
                {
                    backEdgeIds.Add(edge.Id);
                }
                else if (visitState[v] == 0)
                {
                    RunDfs(v);
                }
            }
            visitState[u] = 2;
        }

        // Prefer starting DFS from zero-in-degree roots, then remaining nodes in declaration order
        foreach (DiagramNode node in doc.Nodes.OrderBy(n => inDegreeRaw[n.Id] == 0 ? 0 : 1).ThenBy(n => declIndex[n.Id]))
        {
            if (visitState[node.Id] == 0)
            {
                RunDfs(node.Id);
            }
        }

        // Step 2: Longest-path topological layering on the cycle-free DAG
        var dagOut = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var dagIn = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var dagInDeg = new Dictionary<string, int>(StringComparer.Ordinal);
        var layerOf = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (DiagramNode node in doc.Nodes)
        {
            dagOut[node.Id] = new List<string>();
            dagIn[node.Id] = new List<string>();
            dagInDeg[node.Id] = 0;
            layerOf[node.Id] = 0;
        }

        foreach (DiagramEdge edge in doc.Edges)
        {
            if (backEdgeIds.Contains(edge.Id))
            {
                continue;
            }
            if (dagOut.ContainsKey(edge.FromId) && dagIn.ContainsKey(edge.ToId))
            {
                dagOut[edge.FromId].Add(edge.ToId);
                dagIn[edge.ToId].Add(edge.FromId);
                dagInDeg[edge.ToId]++;
            }
        }

        var queue = new Queue<string>(
            doc.Nodes.Where(n => dagInDeg[n.Id] == 0).OrderBy(n => declIndex[n.Id]).Select(n => n.Id));

        while (queue.Count > 0)
        {
            string u = queue.Dequeue();
            int nextLayer = layerOf[u] + 1;
            foreach (string v in dagOut[u])
            {
                if (nextLayer > layerOf[v])
                {
                    layerOf[v] = nextLayer;
                }
                dagInDeg[v]--;
                if (dagInDeg[v] == 0)
                {
                    queue.Enqueue(v);
                }
            }
        }

        int maxLayer = layerOf.Values.DefaultIfEmpty(0).Max();
        var layers = new List<List<DiagramNode>>(maxLayer + 1);
        for (int l = 0; l <= maxLayer; l++)
        {
            layers.Add(new List<DiagramNode>());
        }

        foreach (DiagramNode node in doc.Nodes)
        {
            layers[layerOf[node.Id]].Add(node);
        }

        // Initial deterministic ordering within each layer: keep subgraphs grouped, then declaration order
        var orderInLayer = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int l = 0; l < layers.Count; l++)
        {
            layers[l] = layers[l]
                .OrderBy(n => n.SubgraphId is not null && subgraphOrder.TryGetValue(n.SubgraphId, out int sIdx) ? sIdx : int.MaxValue)
                .ThenBy(n => declIndex[n.Id])
                .ToList();
            AssignOrderIndices(layers[l], orderInLayer);
        }

        // Step 3: Barycenter crossing minimization (4 alternating sweeps)
        for (int sweep = 0; sweep < 4; sweep++)
        {
            // Forward sweep (layers 1..max)
            for (int l = 1; l < layers.Count; l++)
            {
                SortLayerByBarycenter(layers[l], dagIn, orderInLayer, subgraphOrder, declIndex);
                AssignOrderIndices(layers[l], orderInLayer);
            }

            // Backward sweep (layers max-1..0)
            for (int l = layers.Count - 2; l >= 0; l--)
            {
                SortLayerByBarycenter(layers[l], dagOut, orderInLayer, subgraphOrder, declIndex);
                AssignOrderIndices(layers[l], orderInLayer);
            }
        }

        // Step 4: Size nodes based on label & shape
        var layoutNodes = new Dictionary<string, LayoutNode>(StringComparer.Ordinal);
        foreach (DiagramNode node in doc.Nodes)
        {
            (double w, double h) = MeasureFlowchartNode(node);
            var ln = new LayoutNode
            {
                Id = node.Id,
                Label = node.Label,
                Shape = node.Shape,
                SubgraphId = node.SubgraphId,
                Width = w,
                Height = h,
                Layer = layerOf[node.Id],
                OrderInLayer = orderInLayer[node.Id]
            };
            layoutNodes[node.Id] = ln;
        }

        // Step 5: Place nodes in LR or TD coordinate space
        bool isLr = doc.Direction == FlowDirection.LR;
        double majorGapBase = isLr ? 88.0 : 72.0;
        double minorGapBase = isLr ? 38.0 : 48.0;
        double minorSubgraphExtraGap = 32.0;

        // Compute minor-axis span per layer so layers can be symmetrically centered
        var layerMinorSpans = new double[layers.Count];
        var layerMajorSizes = new double[layers.Count];

        for (int l = 0; l < layers.Count; l++)
        {
            List<DiagramNode> layer = layers[l];
            if (layer.Count == 0) continue;

            double maxMajor = 0;
            double totalMinor = 0;
            for (int i = 0; i < layer.Count; i++)
            {
                LayoutNode ln = layoutNodes[layer[i].Id];
                maxMajor = Math.Max(maxMajor, isLr ? ln.Width : ln.Height);
                totalMinor += isLr ? ln.Height : ln.Width;

                if (i > 0)
                {
                    bool crossSubgraph = !string.Equals(layer[i - 1].SubgraphId, layer[i].SubgraphId, StringComparison.Ordinal);
                    totalMinor += minorGapBase + (crossSubgraph ? minorSubgraphExtraGap : 0);
                }
            }

            layerMajorSizes[l] = maxMajor;
            layerMinorSpans[l] = totalMinor;
        }

        double maxMinorSpan = layerMinorSpans.DefaultIfEmpty(0).Max();
        double majorCursor = OuterMargin;

        for (int l = 0; l < layers.Count; l++)
        {
            List<DiagramNode> layer = layers[l];
            if (layer.Count == 0) continue;

            // Extra major gap when crossing subgraph boundaries between adjacent layers
            if (l > 0)
            {
                bool hasSubgraphBoundary = HasSubgraphBoundary(layers[l - 1], layer);
                bool hasLabeledEdgeBetween = HasLabeledEdgeBetweenLayers(doc.Edges, layerOf, l - 1, l);
                majorCursor += majorGapBase + (hasSubgraphBoundary ? 28.0 : 0) + (hasLabeledEdgeBetween ? 18.0 : 0);
            }

            double minorCursor = OuterMargin + ((maxMinorSpan - layerMinorSpans[l]) / 2.0);
            for (int i = 0; i < layer.Count; i++)
            {
                LayoutNode ln = layoutNodes[layer[i].Id];
                if (i > 0)
                {
                    bool crossSubgraph = !string.Equals(layer[i - 1].SubgraphId, layer[i].SubgraphId, StringComparison.Ordinal);
                    minorCursor += minorGapBase + (crossSubgraph ? minorSubgraphExtraGap : 0);
                }

                if (isLr)
                {
                    // Center node horizontally within its layer column
                    ln.X = majorCursor + ((layerMajorSizes[l] - ln.Width) / 2.0);
                    ln.Y = minorCursor;
                    minorCursor += ln.Height;
                }
                else
                {
                    ln.X = minorCursor;
                    ln.Y = majorCursor + ((layerMajorSizes[l] - ln.Height) / 2.0);
                    minorCursor += ln.Width;
                }
            }

            majorCursor += layerMajorSizes[l];
        }

        // Preserve declaration order in result.Nodes
        foreach (DiagramNode node in doc.Nodes)
        {
            result.Nodes.Add(layoutNodes[node.Id]);
        }

        // Defensive non-overlap guarantee across all nodes
        ResolveAnyNodeOverlaps(result.Nodes, isLr);

        // Step 6: Compute Subgraph bounding boxes
        for (int s = 0; s < doc.Subgraphs.Count; s++)
        {
            DiagramSubgraph sg = doc.Subgraphs[s];
            var members = result.Nodes
                .Where(n => string.Equals(n.SubgraphId, sg.Id, StringComparison.Ordinal) ||
                            sg.NodeIds.Contains(n.Id, StringComparer.Ordinal))
                .ToList();

            if (members.Count == 0)
            {
                continue;
            }

            double minX = members.Min(m => m.X) - 22.0;
            double minY = members.Min(m => m.Y) - 40.0;
            double maxX = members.Max(m => m.Right) + 22.0;
            double maxY = members.Max(m => m.Bottom) + 22.0;
            double titleMinWidth = (sg.Title.Length * 7.6) + 44.0;
            if ((maxX - minX) < titleMinWidth)
            {
                double extra = titleMinWidth - (maxX - minX);
                maxX += extra;
            }

            result.SubgraphBoxes.Add(new LayoutSubgraphBox
            {
                Id = sg.Id,
                Title = sg.Title,
                X = minX,
                Y = minY,
                Width = maxX - minX,
                Height = maxY - minY,
                ColorIndex = s % 4
            });
        }

        // Step 7: Route Edges cleanly with border intersections, fan-out offsets, & cycle back-edges
        int backEdgeLane = 0;
        var outPortCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var inPortCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var outPortSeen = new Dictionary<string, int>(StringComparer.Ordinal);
        var inPortSeen = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (DiagramEdge edge in doc.Edges)
        {
            if (backEdgeIds.Contains(edge.Id)) continue;
            outPortCounts[edge.FromId] = outPortCounts.GetValueOrDefault(edge.FromId) + 1;
            inPortCounts[edge.ToId] = inPortCounts.GetValueOrDefault(edge.ToId) + 1;
        }

        foreach (DiagramEdge edge in doc.Edges)
        {
            if (!layoutNodes.TryGetValue(edge.FromId, out LayoutNode? from) ||
                !layoutNodes.TryGetValue(edge.ToId, out LayoutNode? to))
            {
                continue;
            }

            bool isBack = backEdgeIds.Contains(edge.Id);
            var layoutEdge = new LayoutEdge
            {
                Id = edge.Id,
                FromId = edge.FromId,
                ToId = edge.ToId,
                Label = edge.Label,
                Style = edge.Style,
                HasArrowHead = edge.HasArrowHead,
                IsBackEdge = isBack
            };

            if (string.Equals(from.Id, to.Id, StringComparison.Ordinal))
            {
                RouteSelfLoop(from, layoutEdge);
            }
            else if (isBack)
            {
                RouteBackEdge(from, to, result.Nodes, isLr, backEdgeLane++, layoutEdge);
            }
            else
            {
                int outIdx = outPortSeen.GetValueOrDefault(edge.FromId);
                outPortSeen[edge.FromId] = outIdx + 1;
                int inIdx = inPortSeen.GetValueOrDefault(edge.ToId);
                inPortSeen[edge.ToId] = inIdx + 1;

                int outTotal = Math.Max(1, outPortCounts.GetValueOrDefault(edge.FromId));
                int inTotal = Math.Max(1, inPortCounts.GetValueOrDefault(edge.ToId));

                RouteForwardEdge(from, to, result.Nodes, isLr, outIdx, outTotal, inIdx, inTotal, layoutEdge);
            }

            result.Edges.Add(layoutEdge);
        }

        // Step 8: Normalize coordinates to positive margin & compute exact canvas bounds
        NormalizeFlowchartBounds(result);
        return result;
    }

    private static void AssignOrderIndices(List<DiagramNode> layer, Dictionary<string, int> orderInLayer)
    {
        for (int i = 0; i < layer.Count; i++)
        {
            orderInLayer[layer[i].Id] = i;
        }
    }

    private static void SortLayerByBarycenter(
        List<DiagramNode> layer,
        Dictionary<string, List<string>> neighborsMap,
        Dictionary<string, int> orderInLayer,
        Dictionary<string, int> subgraphOrder,
        Dictionary<string, int> declIndex)
    {
        if (layer.Count <= 1)
        {
            return;
        }

        var rawBarycenter = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (DiagramNode node in layer)
        {
            List<string> neighbors = neighborsMap[node.Id];
            if (neighbors.Count > 0)
            {
                rawBarycenter[node.Id] = neighbors.Average(id => (double)orderInLayer[id]);
            }
            else
            {
                rawBarycenter[node.Id] = orderInLayer[node.Id];
            }
        }

        // Compute subgraph-blended barycenter so nodes inside the same subgraph stay clustered together
        var subgraphAvg = layer
            .Where(n => n.SubgraphId is not null)
            .GroupBy(n => n.SubgraphId!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Average(n => rawBarycenter[n.Id]), StringComparer.Ordinal);

        layer.Sort((a, b) =>
        {
            double scoreA = a.SubgraphId is not null ? (subgraphAvg[a.SubgraphId] * 0.65) + (rawBarycenter[a.Id] * 0.35) : rawBarycenter[a.Id];
            double scoreB = b.SubgraphId is not null ? (subgraphAvg[b.SubgraphId] * 0.65) + (rawBarycenter[b.Id] * 0.35) : rawBarycenter[b.Id];

            int cmp = scoreA.CompareTo(scoreB);
            if (cmp != 0) return cmp;

            int sgA = a.SubgraphId is not null && subgraphOrder.TryGetValue(a.SubgraphId, out int ia) ? ia : int.MaxValue;
            int sgB = b.SubgraphId is not null && subgraphOrder.TryGetValue(b.SubgraphId, out int ib) ? ib : int.MaxValue;
            cmp = sgA.CompareTo(sgB);
            if (cmp != 0) return cmp;

            return declIndex[a.Id].CompareTo(declIndex[b.Id]);
        });
    }

    private static (double Width, double Height) MeasureFlowchartNode(DiagramNode node)
    {
        string[] lines = (string.IsNullOrEmpty(node.Label) ? node.Id : node.Label).Split('\n');
        int maxChars = lines.Max(l => l.Length);
        int lineCount = lines.Length;

        return node.Shape switch
        {
            NodeShape.Diamond => (
                Math.Clamp((maxChars * 8.4) + 72.0, 140.0, 270.0),
                Math.Max(74.0, (lineCount * 20.0) + 46.0)
            ),
            NodeShape.Cylinder => (
                Math.Clamp((maxChars * 7.8) + 48.0, 134.0, 260.0),
                Math.Max(62.0, (lineCount * 19.0) + 38.0)
            ),
            NodeShape.Hexagon => (
                Math.Clamp((maxChars * 8.0) + 64.0, 138.0, 268.0),
                Math.Max(50.0, (lineCount * 19.0) + 26.0)
            ),
            NodeShape.Stadium => (
                Math.Clamp((maxChars * 7.8) + 52.0, 128.0, 268.0),
                Math.Max(44.0, (lineCount * 19.0) + 22.0)
            ),
            _ => (
                Math.Clamp((maxChars * 7.8) + 40.0, 122.0, 260.0),
                Math.Max(46.0, (lineCount * 19.0) + 24.0)
            )
        };
    }

    private static bool HasSubgraphBoundary(List<DiagramNode> prevLayer, List<DiagramNode> currLayer)
    {
        var prevSgs = prevLayer.Select(n => n.SubgraphId).Where(s => s is not null).ToHashSet(StringComparer.Ordinal);
        var currSgs = currLayer.Select(n => n.SubgraphId).Where(s => s is not null).ToHashSet(StringComparer.Ordinal);
        return !prevSgs.SetEquals(currSgs);
    }

    private static bool HasLabeledEdgeBetweenLayers(
        List<DiagramEdge> edges,
        Dictionary<string, int> layerOf,
        int layerA,
        int layerB)
    {
        foreach (DiagramEdge edge in edges)
        {
            if (string.IsNullOrWhiteSpace(edge.Label)) continue;
            if (layerOf.TryGetValue(edge.FromId, out int l1) &&
                layerOf.TryGetValue(edge.ToId, out int l2) &&
                l1 == layerA && l2 == layerB)
            {
                return true;
            }
        }
        return false;
    }

    private static void ResolveAnyNodeOverlaps(List<LayoutNode> nodes, bool isLr)
    {
        const double minPad = 14.0;
        for (int pass = 0; pass < 4; pass++)
        {
            bool moved = false;
            for (int i = 0; i < nodes.Count; i++)
            {
                for (int j = i + 1; j < nodes.Count; j++)
                {
                    LayoutNode a = nodes[i];
                    LayoutNode b = nodes[j];
                    if (BoxesOverlap(a.X, a.Y, a.Width, a.Height, b.X, b.Y, b.Width, b.Height, minPad))
                    {
                        if (isLr)
                        {
                            double shiftY = (a.Bottom + minPad) - b.Y;
                            if (shiftY > 0)
                            {
                                b.Y += shiftY;
                                moved = true;
                            }
                        }
                        else
                        {
                            double shiftX = (a.Right + minPad) - b.X;
                            if (shiftX > 0)
                            {
                                b.X += shiftX;
                                moved = true;
                            }
                        }
                    }
                }
            }

            if (!moved) break;
        }
    }

    private static void RouteForwardEdge(
        LayoutNode from,
        LayoutNode to,
        List<LayoutNode> allNodes,
        bool isLr,
        int outIdx,
        int outTotal,
        int inIdx,
        int inTotal,
        LayoutEdge edge)
    {
        double outOffset = ComputePortOffset(outIdx, outTotal, isLr ? from.Height : from.Width);
        double inOffset = ComputePortOffset(inIdx, inTotal, isLr ? to.Height : to.Width);

        LayoutPoint fromAnchor = isLr
            ? new LayoutPoint(from.CenterX, from.CenterY + outOffset)
            : new LayoutPoint(from.CenterX + outOffset, from.CenterY);

        LayoutPoint toAnchor = isLr
            ? new LayoutPoint(to.CenterX, to.CenterY + inOffset)
            : new LayoutPoint(to.CenterX + inOffset, to.CenterY);

        // Check if long edge crosses an intermediate node; if so, route around cleanly
        if (to.Layer - from.Layer > 1 && IntersectsAnyIntermediateNode(fromAnchor, toAnchor, from, to, allNodes))
        {
            var blocking = GetIntermediateBlockingNodes(from, to, allNodes, isLr);
            if (isLr)
            {
                double topClear = blocking.Min(n => n.Y) - 34.0;
                double botClear = blocking.Max(n => n.Bottom) + 34.0;
                double midY = (from.CenterY + to.CenterY) / 2.0;
                double routeY = Math.Abs(topClear - midY) <= Math.Abs(botClear - midY) ? topClear : botClear;

                LayoutPoint start = IntersectNodeBorder(from, new LayoutPoint(from.CenterX, from.CenterY), new LayoutPoint(from.Right + 30, routeY));
                LayoutPoint end = IntersectNodeBorder(to, new LayoutPoint(to.CenterX, to.CenterY), new LayoutPoint(to.X - 30, routeY));
                double x1 = from.Right + 24.0;
                double x2 = to.X - 24.0;

                edge.Points.Add(start);
                edge.Points.Add(new LayoutPoint(x1, routeY));
                edge.Points.Add(new LayoutPoint(x2, routeY));
                edge.Points.Add(end);
                edge.LabelPos = new LayoutPoint((x1 + x2) / 2.0, routeY - 12.0);
            }
            else
            {
                double leftClear = blocking.Min(n => n.X) - 42.0;
                double rightClear = blocking.Max(n => n.Right) + 42.0;
                double midX = (from.CenterX + to.CenterX) / 2.0;
                double routeX = Math.Abs(rightClear - midX) <= Math.Abs(leftClear - midX) ? rightClear : leftClear;

                LayoutPoint start = IntersectNodeBorder(from, new LayoutPoint(from.CenterX, from.CenterY), new LayoutPoint(routeX, from.Bottom + 30));
                LayoutPoint end = IntersectNodeBorder(to, new LayoutPoint(to.CenterX, to.CenterY), new LayoutPoint(routeX, to.Y - 30));
                double y1 = from.Bottom + 20.0;
                double y2 = to.Y - 20.0;

                edge.Points.Add(start);
                edge.Points.Add(new LayoutPoint(routeX, y1));
                edge.Points.Add(new LayoutPoint(routeX, y2));
                edge.Points.Add(end);
                edge.LabelPos = new LayoutPoint(routeX, (y1 + y2) / 2.0);
            }
            return;
        }

        // Standard clean border-to-border direct or gentle elbow segment
        LayoutPoint exitPt = IntersectNodeBorder(from, fromAnchor, toAnchor);
        LayoutPoint entryPt = IntersectNodeBorder(to, toAnchor, fromAnchor);

        edge.Points.Add(exitPt);
        edge.Points.Add(entryPt);
        edge.LabelPos = new LayoutPoint((exitPt.X + entryPt.X) / 2.0, (exitPt.Y + entryPt.Y) / 2.0);
    }

    private static void RouteBackEdge(
        LayoutNode from,
        LayoutNode to,
        List<LayoutNode> allNodes,
        bool isLr,
        int laneIndex,
        LayoutEdge edge)
    {
        double laneOffset = 38.0 + (laneIndex * 28.0);

        if (isLr)
        {
            double minX = Math.Min(from.X, to.X) - 10;
            double maxX = Math.Max(from.Right, to.Right) + 10;
            double maxBottom = allNodes
                .Where(n => n.Right >= minX && n.X <= maxX)
                .Max(n => n.Bottom);
            double routeY = maxBottom + laneOffset;

            LayoutPoint start = IntersectNodeBorder(from, new LayoutPoint(from.CenterX, from.CenterY), new LayoutPoint(from.CenterX, routeY));
            LayoutPoint end = IntersectNodeBorder(to, new LayoutPoint(to.CenterX, to.CenterY), new LayoutPoint(to.CenterX, routeY));

            edge.Points.Add(start);
            edge.Points.Add(new LayoutPoint(from.CenterX, routeY));
            edge.Points.Add(new LayoutPoint(to.CenterX, routeY));
            edge.Points.Add(end);
            edge.LabelPos = new LayoutPoint((from.CenterX + to.CenterX) / 2.0, routeY);
        }
        else
        {
            double minY = Math.Min(from.Y, to.Y) - 10;
            double maxY = Math.Max(from.Bottom, to.Bottom) + 10;
            double maxRight = allNodes
                .Where(n => n.Bottom >= minY && n.Y <= maxY)
                .Max(n => n.Right);
            double routeX = maxRight + laneOffset + 12.0;

            LayoutPoint start = IntersectNodeBorder(from, new LayoutPoint(from.CenterX, from.CenterY), new LayoutPoint(routeX, from.CenterY));
            LayoutPoint end = IntersectNodeBorder(to, new LayoutPoint(to.CenterX, to.CenterY), new LayoutPoint(routeX, to.CenterY));

            edge.Points.Add(start);
            edge.Points.Add(new LayoutPoint(routeX, from.CenterY));
            edge.Points.Add(new LayoutPoint(routeX, to.CenterY));
            edge.Points.Add(end);
            edge.LabelPos = new LayoutPoint(routeX, (from.CenterY + to.CenterY) / 2.0);
        }
    }

    private static void RouteSelfLoop(LayoutNode node, LayoutEdge edge)
    {
        double loopW = 42.0;
        double loopTopY = node.Y + Math.Min(12.0, node.Height * 0.25);
        double loopBotY = node.Bottom - Math.Min(12.0, node.Height * 0.25);
        LayoutPoint p0 = IntersectNodeBorder(node, new LayoutPoint(node.CenterX, loopTopY), new LayoutPoint(node.Right + loopW, loopTopY));
        LayoutPoint p3 = IntersectNodeBorder(node, new LayoutPoint(node.CenterX, loopBotY), new LayoutPoint(node.Right + loopW, loopBotY));

        edge.Points.Add(p0);
        edge.Points.Add(new LayoutPoint(node.Right + loopW, loopTopY));
        edge.Points.Add(new LayoutPoint(node.Right + loopW, loopBotY));
        edge.Points.Add(p3);
        edge.LabelPos = new LayoutPoint(node.Right + loopW + 12.0, node.CenterY);
    }

    private static double ComputePortOffset(int idx, int total, double sideLength)
    {
        if (total <= 1) return 0.0;
        double maxSpread = Math.Min(sideLength * 0.32, 24.0);
        double t = (idx / (double)(total - 1)) - 0.5;
        return t * 2.0 * maxSpread;
    }

    private static bool IntersectsAnyIntermediateNode(
        LayoutPoint p1,
        LayoutPoint p2,
        LayoutNode from,
        LayoutNode to,
        List<LayoutNode> allNodes)
    {
        foreach (LayoutNode n in allNodes)
        {
            if (ReferenceEquals(n, from) || ReferenceEquals(n, to)) continue;
            if (SegmentIntersectsRect(p1, p2, n.X - 8, n.Y - 8, n.Right + 8, n.Bottom + 8))
            {
                return true;
            }
        }
        return false;
    }

    private static List<LayoutNode> GetIntermediateBlockingNodes(
        LayoutNode from,
        LayoutNode to,
        List<LayoutNode> allNodes,
        bool isLr)
    {
        double minMajor = isLr ? from.Right : from.Bottom;
        double maxMajor = isLr ? to.X : to.Y;
        var list = allNodes
            .Where(n => !ReferenceEquals(n, from) && !ReferenceEquals(n, to) &&
                        (isLr ? (n.Right > minMajor && n.X < maxMajor) : (n.Bottom > minMajor && n.Y < maxMajor)))
            .ToList();
        return list.Count > 0 ? list : [from, to];
    }

    private static bool SegmentIntersectsRect(
        LayoutPoint p1,
        LayoutPoint p2,
        double rx1,
        double ry1,
        double rx2,
        double ry2)
    {
        // Liang-Barsky clipping test
        double dx = p2.X - p1.X;
        double dy = p2.Y - p1.Y;
        double t0 = 0.0;
        double t1 = 1.0;

        bool Clip(double p, double q)
        {
            if (Math.Abs(p) < 1e-9) return q >= 0;
            double r = q / p;
            if (p < 0)
            {
                if (r > t1) return false;
                if (r > t0) t0 = r;
            }
            else
            {
                if (r < t0) return false;
                if (r < t1) t1 = r;
            }
            return true;
        }

        return Clip(-dx, p1.X - rx1) &&
               Clip(dx, rx2 - p1.X) &&
               Clip(-dy, p1.Y - ry1) &&
               Clip(dy, ry2 - p1.Y);
    }

    /// <summary>
    /// Computes the exact intersection point where the ray from <paramref name="origin"/>
    /// toward <paramref name="target"/> exits <paramref name="node"/>'s shape boundary.
    /// </summary>
    public static LayoutPoint IntersectNodeBorder(LayoutNode node, LayoutPoint origin, LayoutPoint target)
    {
        double dx = target.X - origin.X;
        double dy = target.Y - origin.Y;
        if (Math.Abs(dx) < 1e-6 && Math.Abs(dy) < 1e-6)
        {
            return origin;
        }

        if (node.Shape == NodeShape.Diamond)
        {
            var poly = new LayoutPoint[]
            {
                new(node.CenterX, node.Y),
                new(node.Right, node.CenterY),
                new(node.CenterX, node.Bottom),
                new(node.X, node.CenterY)
            };
            return IntersectPolygonBorder(poly, origin, target);
        }

        if (node.Shape == NodeShape.Hexagon)
        {
            double indent = Math.Min(20.0, node.Width * 0.16);
            var poly = new LayoutPoint[]
            {
                new(node.X + indent, node.Y),
                new(node.Right - indent, node.Y),
                new(node.Right, node.CenterY),
                new(node.Right - indent, node.Bottom),
                new(node.X + indent, node.Bottom),
                new(node.X, node.CenterY)
            };
            return IntersectPolygonBorder(poly, origin, target);
        }

        // Axis-aligned bounding box intersection (Rectangle, Rounded, Stadium, Cylinder)
        double bestT = double.PositiveInfinity;
        if (Math.Abs(dx) > 1e-6)
        {
            double tLeft = (node.X - origin.X) / dx;
            double yLeft = origin.Y + (tLeft * dy);
            if (tLeft > 0 && yLeft >= node.Y - 0.5 && yLeft <= node.Bottom + 0.5 && tLeft < bestT)
            {
                bestT = tLeft;
            }

            double tRight = (node.Right - origin.X) / dx;
            double yRight = origin.Y + (tRight * dy);
            if (tRight > 0 && yRight >= node.Y - 0.5 && yRight <= node.Bottom + 0.5 && tRight < bestT)
            {
                bestT = tRight;
            }
        }

        if (Math.Abs(dy) > 1e-6)
        {
            double tTop = (node.Y - origin.Y) / dy;
            double xTop = origin.X + (tTop * dx);
            if (tTop > 0 && xTop >= node.X - 0.5 && xTop <= node.Right + 0.5 && tTop < bestT)
            {
                bestT = tTop;
            }

            double tBot = (node.Bottom - origin.Y) / dy;
            double xBot = origin.X + (tBot * dx);
            if (tBot > 0 && xBot >= node.X - 0.5 && xBot <= node.Right + 0.5 && tBot < bestT)
            {
                bestT = tBot;
            }
        }

        if (double.IsFinite(bestT))
        {
            return new LayoutPoint(origin.X + (bestT * dx), origin.Y + (bestT * dy));
        }

        return new LayoutPoint(node.CenterX, node.CenterY);
    }

    private static LayoutPoint IntersectPolygonBorder(LayoutPoint[] vertices, LayoutPoint origin, LayoutPoint target)
    {
        double rdx = target.X - origin.X;
        double rdy = target.Y - origin.Y;
        double bestT = double.PositiveInfinity;

        for (int i = 0; i < vertices.Length; i++)
        {
            LayoutPoint a = vertices[i];
            LayoutPoint b = vertices[(i + 1) % vertices.Length];
            double edx = b.X - a.X;
            double edy = b.Y - a.Y;

            double denom = (rdx * edy) - (rdy * edx);
            if (Math.Abs(denom) < 1e-9) continue;

            double qpx = a.X - origin.X;
            double qpy = a.Y - origin.Y;
            double t = ((qpx * edy) - (qpy * edx)) / denom;
            double u = ((qpx * rdy) - (qpy * rdx)) / denom;

            if (t > 0 && u >= -1e-4 && u <= 1.0 + 1e-4 && t < bestT)
            {
                bestT = t;
            }
        }

        if (double.IsFinite(bestT))
        {
            return new LayoutPoint(origin.X + (bestT * rdx), origin.Y + (bestT * rdy));
        }

        return origin;
    }

    private static void NormalizeFlowchartBounds(DiagramLayoutResult result)
    {
        double minX = double.PositiveInfinity;
        double minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity;
        double maxY = double.NegativeInfinity;

        void Expand(double x, double y)
        {
            if (x < minX) minX = x;
            if (y < minY) minY = y;
            if (x > maxX) maxX = x;
            if (y > maxY) maxY = y;
        }

        foreach (LayoutNode n in result.Nodes)
        {
            Expand(n.X, n.Y);
            Expand(n.Right, n.Bottom);
        }

        foreach (LayoutSubgraphBox sg in result.SubgraphBoxes)
        {
            Expand(sg.X, sg.Y);
            Expand(sg.X + sg.Width, sg.Y + sg.Height);
        }

        foreach (LayoutEdge e in result.Edges)
        {
            foreach (LayoutPoint p in e.Points)
            {
                Expand(p.X, p.Y);
            }

            if (!string.IsNullOrWhiteSpace(e.Label))
            {
                double halfW = Math.Max(30.0, (e.Label.Length * 3.8) + 14.0);
                Expand(e.LabelPos.X - halfW, e.LabelPos.Y - 14.0);
                Expand(e.LabelPos.X + halfW, e.LabelPos.Y + 14.0);
            }
        }

        if (!double.IsFinite(minX))
        {
            result.Width = 420;
            result.Height = 220;
            return;
        }

        double shiftX = OuterMargin - minX;
        double shiftY = OuterMargin - minY;

        if (Math.Abs(shiftX) > 0.01 || Math.Abs(shiftY) > 0.01)
        {
            foreach (LayoutNode n in result.Nodes)
            {
                n.X += shiftX;
                n.Y += shiftY;
            }

            foreach (LayoutSubgraphBox sg in result.SubgraphBoxes)
            {
                sg.X += shiftX;
                sg.Y += shiftY;
            }

            foreach (LayoutEdge e in result.Edges)
            {
                for (int i = 0; i < e.Points.Count; i++)
                {
                    e.Points[i] = new LayoutPoint(e.Points[i].X + shiftX, e.Points[i].Y + shiftY);
                }
                e.LabelPos = new LayoutPoint(e.LabelPos.X + shiftX, e.LabelPos.Y + shiftY);
            }
        }

        result.Width = Math.Ceiling(Math.Max(420.0, (maxX + shiftX) + OuterMargin));
        result.Height = Math.Ceiling(Math.Max(240.0, (maxY + shiftY) + OuterMargin));
    }

    // =========================================================================
    // 2. SEQUENCE DIAGRAM LAYOUT
    // =========================================================================

    private static DiagramLayoutResult LayoutSequence(DiagramDocument doc)
    {
        var result = new DiagramLayoutResult
        {
            Kind = DiagramKind.Sequence,
            Direction = FlowDirection.LR
        };

        if (doc.Participants.Count == 0)
        {
            result.Width = 420;
            result.Height = 220;
            return result;
        }

        const double topY = 36.0;
        const double boxHeight = 44.0;

        var partIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        var widths = new double[doc.Participants.Count];

        for (int i = 0; i < doc.Participants.Count; i++)
        {
            SequenceParticipant p = doc.Participants[i];
            partIndex[p.Id] = i;
            widths[i] = Math.Clamp((p.Label.Length * 8.2) + 42.0, 130.0, 224.0);
        }

        // Compute horizontal gaps between adjacent participants sized to direct message labels
        var gaps = new double[Math.Max(0, doc.Participants.Count - 1)];
        for (int i = 0; i < gaps.Length; i++)
        {
            gaps[i] = 74.0;
        }

        foreach (SequenceMessage msg in doc.Messages)
        {
            if (msg.IsNote || msg.IsSelfCall) continue;
            if (partIndex.TryGetValue(msg.FromId, out int a) && partIndex.TryGetValue(msg.ToId, out int b))
            {
                int lo = Math.Min(a, b);
                int hi = Math.Max(a, b);
                if (hi == lo + 1)
                {
                    double neededCenterDist = Math.Clamp((msg.Label.Length * 7.1) + 44.0, 150.0, 320.0);
                    double neededGap = neededCenterDist - ((widths[lo] + widths[hi]) / 2.0);
                    if (neededGap > gaps[lo])
                    {
                        gaps[lo] = neededGap;
                    }
                }
            }
        }

        // Place participant header boxes
        var lifelinesById = new Dictionary<string, LayoutSequenceLifeline>(StringComparer.Ordinal);
        double cursorX = OuterMargin;
        for (int i = 0; i < doc.Participants.Count; i++)
        {
            if (i > 0)
            {
                cursorX += gaps[i - 1];
            }

            SequenceParticipant p = doc.Participants[i];
            double w = widths[i];
            var lifeline = new LayoutSequenceLifeline
            {
                ParticipantId = p.Id,
                Label = p.Label,
                IsActor = p.IsActor,
                BoxX = cursorX,
                BoxY = topY,
                BoxWidth = w,
                BoxHeight = boxHeight,
                LifelineX = cursorX + (w / 2.0),
                LifelineTopY = topY + boxHeight,
                ColorIndex = i % 5
            };
            lifelinesById[p.Id] = lifeline;
            result.SequenceLifelines.Add(lifeline);
            cursorX += w;
        }

        double maxRight = cursorX;
        double rowY = topY + boxHeight + 44.0;

        foreach (SequenceMessage msg in doc.Messages)
        {
            if (!lifelinesById.TryGetValue(msg.FromId, out LayoutSequenceLifeline? fromLine))
            {
                continue;
            }

            if (msg.IsNote)
            {
                double xStart = fromLine.LifelineX;
                double xEnd = fromLine.LifelineX;
                if (!string.IsNullOrEmpty(msg.NoteOverEndId) &&
                    lifelinesById.TryGetValue(msg.NoteOverEndId, out LayoutSequenceLifeline? endLine))
                {
                    xStart = Math.Min(fromLine.LifelineX, endLine.LifelineX);
                    xEnd = Math.Max(fromLine.LifelineX, endLine.LifelineX);
                }

                double textW = Math.Max(164.0, (msg.Label.Length * 7.4) + 34.0);
                double spanW = Math.Max(textW, (xEnd - xStart) + 48.0);
                double centerX = (xStart + xEnd) / 2.0;
                double noteX = Math.Max(20.0, centerX - (spanW / 2.0));
                double noteH = 36.0;

                result.SequenceArrows.Add(new LayoutSequenceArrow
                {
                    FromId = msg.FromId,
                    ToId = msg.ToId,
                    Label = msg.Label,
                    IsNote = true,
                    Y = rowY,
                    NoteX = noteX,
                    NoteY = rowY - 12.0,
                    NoteWidth = spanW,
                    NoteHeight = noteH,
                    LabelPos = new LayoutPoint(noteX + (spanW / 2.0), rowY - 12.0 + (noteH / 2.0))
                });

                maxRight = Math.Max(maxRight, noteX + spanW);
                rowY += noteH + 24.0;
                continue;
            }

            if (!lifelinesById.TryGetValue(msg.ToId, out LayoutSequenceLifeline? toLine))
            {
                continue;
            }

            if (msg.IsSelfCall || string.Equals(msg.FromId, msg.ToId, StringComparison.Ordinal))
            {
                const double loopW = 58.0;
                const double loopH = 26.0;
                double x = fromLine.LifelineX;
                double labelEstW = (msg.Label.Length * 7.2) + 28.0;

                result.SequenceArrows.Add(new LayoutSequenceArrow
                {
                    FromId = msg.FromId,
                    ToId = msg.ToId,
                    Label = msg.Label,
                    Style = msg.Style,
                    IsSelfCall = true,
                    Y = rowY,
                    FromX = x,
                    ToX = x,
                    Points =
                    [
                        new LayoutPoint(x, rowY),
                        new LayoutPoint(x + loopW, rowY),
                        new LayoutPoint(x + loopW, rowY + loopH),
                        new LayoutPoint(x, rowY + loopH)
                    ],
                    LabelPos = new LayoutPoint(x + loopW + 10.0 + (labelEstW / 2.0), rowY + (loopH / 2.0))
                });

                maxRight = Math.Max(maxRight, x + loopW + labelEstW + 16.0);
                rowY += 66.0;
                continue;
            }

            double fx = fromLine.LifelineX;
            double tx = toLine.LifelineX;
            result.SequenceArrows.Add(new LayoutSequenceArrow
            {
                FromId = msg.FromId,
                ToId = msg.ToId,
                Label = msg.Label,
                Style = msg.Style,
                IsSelfCall = false,
                Y = rowY,
                FromX = fx,
                ToX = tx,
                Points =
                [
                    new LayoutPoint(fx, rowY),
                    new LayoutPoint(tx, rowY)
                ],
                LabelPos = new LayoutPoint((fx + tx) / 2.0, rowY - 15.0)
            });

            rowY += 54.0;
        }

        double lifelineBottom = rowY + 14.0;
        foreach (LayoutSequenceLifeline ll in result.SequenceLifelines)
        {
            ll.LifelineBottomY = lifelineBottom;
        }

        result.Width = Math.Ceiling(Math.Max(460.0, maxRight + OuterMargin));
        result.Height = Math.Ceiling(lifelineBottom + boxHeight + OuterMargin);
        return result;
    }

    // =========================================================================
    // 3. ER DIAGRAM LAYOUT
    // =========================================================================

    private static DiagramLayoutResult LayoutEntityRelationship(DiagramDocument doc)
    {
        var result = new DiagramLayoutResult
        {
            Kind = DiagramKind.EntityRelationship,
            Direction = FlowDirection.LR
        };

        if (doc.Entities.Count == 0)
        {
            result.Width = 420;
            result.Height = 220;
            return result;
        }

        // Order entities via BFS from the highest-degree entity so connected entities sit adjacent in the grid
        var adjacency = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (ErEntity e in doc.Entities)
        {
            adjacency[e.Name] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        foreach (ErRelationship rel in doc.Relationships)
        {
            if (adjacency.ContainsKey(rel.Left) && adjacency.ContainsKey(rel.Right))
            {
                adjacency[rel.Left].Add(rel.Right);
                adjacency[rel.Right].Add(rel.Left);
            }
        }

        var orderedEntities = new List<ErEntity>(doc.Entities.Count);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var byName = doc.Entities.ToDictionary(e => e.Name, StringComparer.OrdinalIgnoreCase);

        foreach (ErEntity seed in doc.Entities.OrderByDescending(e => adjacency[e.Name].Count))
        {
            if (!visited.Add(seed.Name)) continue;
            var q = new Queue<ErEntity>();
            q.Enqueue(seed);
            while (q.Count > 0)
            {
                ErEntity curr = q.Dequeue();
                orderedEntities.Add(curr);
                foreach (string nbName in adjacency[curr.Name])
                {
                    if (visited.Add(nbName) && byName.TryGetValue(nbName, out ErEntity? nb))
                    {
                        q.Enqueue(nb);
                    }
                }
            }
        }

        // Measure entity cards
        var boxes = new List<LayoutErBox>(orderedEntities.Count);
        for (int i = 0; i < orderedEntities.Count; i++)
        {
            ErEntity entity = orderedEntities[i];
            const double headerH = 38.0;
            const double rowH = 26.0;

            double maxRowW = (entity.Name.Length * 9.0) + 44.0;
            foreach (ErAttribute attr in entity.Attributes)
            {
                int badgeCount = (attr.IsPrimaryKey ? 1 : 0) + (attr.IsForeignKey ? 1 : 0) + (attr.IsUnique ? 1 : 0);
                double rowW = ((attr.Type.Length + attr.Name.Length + 2) * 7.6) + (badgeCount * 34.0) + 44.0;
                if (rowW > maxRowW) maxRowW = rowW;
            }

            double w = Math.Clamp(maxRowW, 214.0, 344.0);
            double h = headerH + (Math.Max(1, entity.Attributes.Count) * rowH) + 12.0;

            boxes.Add(new LayoutErBox
            {
                Name = entity.Name,
                Attributes = entity.Attributes.ToList(),
                Width = w,
                Height = h,
                HeaderHeight = headerH,
                RowHeight = rowH,
                ColorIndex = i % 5
            });
        }

        // Grid placement
        int n = boxes.Count;
        int cols = n <= 2 ? n : (n <= 6 ? 3 : (int)Math.Ceiling(Math.Sqrt(n)));
        int rows = (int)Math.Ceiling(n / (double)cols);

        const double hGap = 112.0;
        const double vGap = 86.0;

        var colWidths = new double[cols];
        var rowHeights = new double[rows];
        for (int i = 0; i < n; i++)
        {
            int r = i / cols;
            int c = i % cols;
            colWidths[c] = Math.Max(colWidths[c], boxes[i].Width);
            rowHeights[r] = Math.Max(rowHeights[r], boxes[i].Height);
        }

        double totalGridW = colWidths.Sum() + (Math.Max(0, cols - 1) * hGap);
        double cursorY = OuterMargin;

        for (int r = 0; r < rows; r++)
        {
            int rowStart = r * cols;
            int rowCount = Math.Min(cols, n - rowStart);
            double rowSpanW = 0;
            for (int c = 0; c < rowCount; c++)
            {
                rowSpanW += colWidths[c];
                if (c > 0) rowSpanW += hGap;
            }

            double cursorX = OuterMargin + ((totalGridW - rowSpanW) / 2.0);
            for (int c = 0; c < rowCount; c++)
            {
                LayoutErBox box = boxes[rowStart + c];
                box.X = cursorX + ((colWidths[c] - box.Width) / 2.0);
                box.Y = cursorY;
                cursorX += colWidths[c] + hGap;
            }

            cursorY += rowHeights[r] + vGap;
        }

        result.ErBoxes.AddRange(boxes);
        var boxByName = boxes.ToDictionary(b => b.Name, StringComparer.OrdinalIgnoreCase);

        // Route relationships with port staggering
        var sidePortCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var sidePortSeen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        string ChooseSideKey(LayoutErBox a, LayoutErBox b, out string sideA, out string sideB)
        {
            double dx = b.CenterX - a.CenterX;
            double dy = b.CenterY - a.CenterY;
            if (Math.Abs(dx) >= Math.Abs(dy))
            {
                sideA = dx >= 0 ? "R" : "L";
                sideB = dx >= 0 ? "L" : "R";
            }
            else
            {
                sideA = dy >= 0 ? "B" : "T";
                sideB = dy >= 0 ? "T" : "B";
            }
            return sideA;
        }

        foreach (ErRelationship rel in doc.Relationships)
        {
            if (!boxByName.TryGetValue(rel.Left, out LayoutErBox? a) ||
                !boxByName.TryGetValue(rel.Right, out LayoutErBox? b))
            {
                continue;
            }

            ChooseSideKey(a, b, out string sideA, out string sideB);
            string kA = $"{a.Name}:{sideA}";
            string kB = $"{b.Name}:{sideB}";
            sidePortCount[kA] = sidePortCount.GetValueOrDefault(kA) + 1;
            sidePortCount[kB] = sidePortCount.GetValueOrDefault(kB) + 1;
        }

        foreach (ErRelationship rel in doc.Relationships)
        {
            if (!boxByName.TryGetValue(rel.Left, out LayoutErBox? a) ||
                !boxByName.TryGetValue(rel.Right, out LayoutErBox? b))
            {
                continue;
            }

            var link = new LayoutErLink
            {
                Left = rel.Left,
                Right = rel.Right,
                Cardinality = rel.Cardinality,
                LeftSymbol = rel.LeftSymbol,
                RightSymbol = rel.RightSymbol,
                Label = rel.Label,
                IsIdentifying = rel.IsIdentifying
            };

            if (ReferenceEquals(a, b))
            {
                double loopW = 44.0;
                LayoutPoint p0 = new(a.Right, a.Y + 26.0);
                LayoutPoint p1 = new(a.Right + loopW, a.Y + 26.0);
                LayoutPoint p2 = new(a.Right + loopW, a.Bottom - 26.0);
                LayoutPoint p3 = new(a.Right, a.Bottom - 26.0);
                link.Points.AddRange([p0, p1, p2, p3]);
                link.LabelPos = new LayoutPoint(a.Right + loopW + 18.0, a.CenterY);
                link.LeftCardinalityPos = new LayoutPoint(a.Right + 18.0, a.Y + 14.0);
                link.RightCardinalityPos = new LayoutPoint(a.Right + 18.0, a.Bottom - 14.0);
                result.ErLinks.Add(link);
                continue;
            }

            ChooseSideKey(a, b, out string sideA, out string sideB);
            string kA = $"{a.Name}:{sideA}";
            string kB = $"{b.Name}:{sideB}";
            int idxA = sidePortSeen.GetValueOrDefault(kA);
            sidePortSeen[kA] = idxA + 1;
            int idxB = sidePortSeen.GetValueOrDefault(kB);
            sidePortSeen[kB] = idxB + 1;

            LayoutPoint start = GetErPort(a, sideA, idxA, Math.Max(1, sidePortCount.GetValueOrDefault(kA)));
            LayoutPoint end = GetErPort(b, sideB, idxB, Math.Max(1, sidePortCount.GetValueOrDefault(kB)));

            if (sideA is "L" or "R")
            {
                double midX = (start.X + end.X) / 2.0;
                if (Math.Abs(start.Y - end.Y) < 4.0)
                {
                    link.Points.AddRange([start, end]);
                    link.LabelPos = new LayoutPoint(midX, start.Y - 12.0);
                }
                else
                {
                    link.Points.AddRange([start, new LayoutPoint(midX, start.Y), new LayoutPoint(midX, end.Y), end]);
                    link.LabelPos = new LayoutPoint(midX, (start.Y + end.Y) / 2.0);
                }

                double dirA = sideA == "R" ? 1.0 : -1.0;
                double dirB = sideB == "R" ? 1.0 : -1.0;
                link.LeftCardinalityPos = new LayoutPoint(start.X + (dirA * 22.0), start.Y - 11.0);
                link.RightCardinalityPos = new LayoutPoint(end.X + (dirB * 22.0), end.Y - 11.0);
            }
            else
            {
                double midY = (start.Y + end.Y) / 2.0;
                if (Math.Abs(start.X - end.X) < 4.0)
                {
                    link.Points.AddRange([start, end]);
                    link.LabelPos = new LayoutPoint(start.X, midY);
                }
                else
                {
                    link.Points.AddRange([start, new LayoutPoint(start.X, midY), new LayoutPoint(end.X, midY), end]);
                    link.LabelPos = new LayoutPoint((start.X + end.X) / 2.0, midY);
                }

                double dirA = sideA == "B" ? 1.0 : -1.0;
                double dirB = sideB == "B" ? 1.0 : -1.0;
                link.LeftCardinalityPos = new LayoutPoint(start.X + 18.0, start.Y + (dirA * 18.0));
                link.RightCardinalityPos = new LayoutPoint(end.X + 18.0, end.Y + (dirB * 18.0));
            }

            result.ErLinks.Add(link);
        }

        double maxX = boxes.Max(b => b.Right);
        double maxY = boxes.Max(b => b.Bottom);
        foreach (LayoutErLink link in result.ErLinks)
        {
            foreach (LayoutPoint p in link.Points)
            {
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
            }
        }

        result.Width = Math.Ceiling(Math.Max(460.0, maxX + OuterMargin));
        result.Height = Math.Ceiling(Math.Max(280.0, maxY + OuterMargin));
        return result;
    }

    private static LayoutPoint GetErPort(LayoutErBox box, string side, int index, int total)
    {
        double spread = side is "L" or "R" ? Math.Min(box.Height * 0.45, 52.0) : Math.Min(box.Width * 0.45, 72.0);
        double offset = total <= 1 ? 0.0 : (((index / (double)(total - 1)) - 0.5) * 2.0 * spread);

        return side switch
        {
            "R" => new LayoutPoint(box.Right, box.CenterY + offset),
            "L" => new LayoutPoint(box.X, box.CenterY + offset),
            "B" => new LayoutPoint(box.CenterX + offset, box.Bottom),
            _ => new LayoutPoint(box.CenterX + offset, box.Y)
        };
    }

    private static bool BoxesOverlap(
        double x1, double y1, double w1, double h1,
        double x2, double y2, double w2, double h2,
        double padding)
    {
        return x1 < (x2 + w2 + padding) &&
               (x1 + w1 + padding) > x2 &&
               y1 < (y2 + h2 + padding) &&
               (y1 + h1 + padding) > y2;
    }
}
