using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Toolbox.Extension.DiagramStudio.Core;

/// <summary>
/// Clean, zero-dependency, resilient parser for Mermaid Flowcharts, Sequence Diagrams, and ER Diagrams.
/// Reports exact 1-based line diagnostics on invalid syntax without throwing.
/// </summary>
public static class MermaidParser
{
    private static readonly Regex FlowchartHeaderRegex = new(
        @"^(?:flowchart|graph)(?:\s+(LR|TD|TB|RL|BT))?\s*;?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SequenceParticipantRegex = new(
        @"^(participant|actor)\s+([A-Za-z0-9_\-\.]+)(?:\s+as\s+(.+))?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SequenceNoteRegex = new(
        @"^Note\s+(?:(over)\s+([A-Za-z0-9_\-\.]+)(?:\s*,\s*([A-Za-z0-9_\-\.]+))?|(left\s+of|right\s+of)\s+([A-Za-z0-9_\-\.]+))\s*:\s*(.*)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SequenceMessageRegex = new(
        @"^([A-Za-z0-9_\.]+(?:-[A-Za-z0-9_\.]+)*)\s*(-->>|->>|-->|->|--x|-x|--\)|-\))\s*([+-])?([A-Za-z0-9_\.]+(?:-[A-Za-z0-9_\.]+)*)\s*:\s*(.*)$",
        RegexOptions.Compiled);

    private static readonly Regex ErRelationRegex = new(
        @"^([A-Za-z0-9_\-]+)\s+(\|\||\|o|o\||\}o|o\{|\}\||\|\{)\s*(--|\.\.)\s*(\|\||\|o|o\||\}o|o\{|\}\||\|\{)\s+([A-Za-z0-9_\-]+)\s*:\s*(.+)$",
        RegexOptions.Compiled);

    private static readonly Regex ErEntityStartRegex = new(
        @"^([A-Za-z0-9_\-]+)\s*\{\s*(\})?$",
        RegexOptions.Compiled);

    private static readonly Regex ErAttributeRegex = new(
        @"^([^\s]+)\s+([^\s]+)(?:\s+(.*))?$",
        RegexOptions.Compiled);

    private static readonly Regex MarkdownFenceRegex = new(
        @"```mermaid\s*\r?\n([\s\S]*?)```",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// If <paramref name="content"/> is a Markdown document containing a fenced <c>```mermaid</c> block,
    /// extracts the first Mermaid block; otherwise returns the original content.
    /// </summary>
    public static string ExtractMermaidSource(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return string.Empty;
        }

        Match match = MarkdownFenceRegex.Match(content);
        if (match.Success)
        {
            return match.Groups[1].Value.Trim();
        }

        return content;
    }

    public static DiagramDocument Parse(string? source)
    {
        var doc = new DiagramDocument();
        if (string.IsNullOrWhiteSpace(source))
        {
            doc.Diagnostics.Add(new DiagramDiagnostic
            {
                LineNumber = 1,
                Message = "Diagram is empty. Start with 'flowchart LR', 'flowchart TD', 'sequenceDiagram', or 'erDiagram'.",
                IsError = true
            });
            return doc;
        }

        string[] rawLines = source.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        int headerLineIdx = -1;
        string headerLine = string.Empty;

        for (int i = 0; i < rawLines.Length; i++)
        {
            string cleaned = StripComment(rawLines[i]).Trim();
            if (string.IsNullOrEmpty(cleaned))
            {
                continue;
            }

            headerLineIdx = i;
            headerLine = cleaned;
            break;
        }

        if (headerLineIdx < 0)
        {
            doc.Diagnostics.Add(new DiagramDiagnostic
            {
                LineNumber = 1,
                Message = "Diagram contains only comments or whitespace.",
                IsError = true
            });
            return doc;
        }

        Match flowMatch = FlowchartHeaderRegex.Match(headerLine);
        if (flowMatch.Success)
        {
            doc.Kind = DiagramKind.Flowchart;
            string dirToken = flowMatch.Groups[1].Success
                ? flowMatch.Groups[1].Value.ToUpperInvariant()
                : "TD";
            doc.Direction = dirToken is "LR" or "RL" ? FlowDirection.LR : FlowDirection.TD;
            ParseFlowchart(doc, rawLines, headerLineIdx + 1);
            return doc;
        }

        if (string.Equals(headerLine.TrimEnd(';'), "sequenceDiagram", StringComparison.OrdinalIgnoreCase))
        {
            doc.Kind = DiagramKind.Sequence;
            ParseSequence(doc, rawLines, headerLineIdx + 1);
            return doc;
        }

        if (string.Equals(headerLine.TrimEnd(';'), "erDiagram", StringComparison.OrdinalIgnoreCase))
        {
            doc.Kind = DiagramKind.EntityRelationship;
            ParseEntityRelationship(doc, rawLines, headerLineIdx + 1);
            return doc;
        }

        doc.Diagnostics.Add(new DiagramDiagnostic
        {
            LineNumber = headerLineIdx + 1,
            Message = $"Unrecognized header '{headerLine}'. Expected 'flowchart LR/TD', 'graph LR/TD', 'sequenceDiagram', or 'erDiagram'.",
            IsError = true
        });
        return doc;
    }

    // ==================== FLOWCHART PARSER ====================

    private static void ParseFlowchart(DiagramDocument doc, string[] lines, int startIndex)
    {
        var nodesById = new Dictionary<string, DiagramNode>(StringComparer.Ordinal);
        var subgraphStack = new Stack<DiagramSubgraph>();
        int subgraphCounter = 0;
        int edgeCounter = 0;

        for (int i = startIndex; i < lines.Length; i++)
        {
            int lineNum = i + 1;
            string line = StripComment(lines[i]).Trim();
            if (string.IsNullOrEmpty(line))
            {
                continue;
            }

            line = line.TrimEnd(';').Trim();
            if (string.IsNullOrEmpty(line))
            {
                continue;
            }

            // Ignore Mermaid style/directive lines gracefully
            if (IsFlowchartDirective(line))
            {
                continue;
            }

            if (line.StartsWith("subgraph", StringComparison.OrdinalIgnoreCase) &&
                (line.Length == 8 || char.IsWhiteSpace(line[8])))
            {
                subgraphCounter++;
                DiagramSubgraph sg = ParseSubgraphHeader(line[8..].Trim(), subgraphCounter, lineNum);
                doc.Subgraphs.Add(sg);
                subgraphStack.Push(sg);
                continue;
            }

            if (string.Equals(line, "end", StringComparison.OrdinalIgnoreCase))
            {
                if (subgraphStack.Count == 0)
                {
                    doc.Diagnostics.Add(new DiagramDiagnostic
                    {
                        LineNumber = lineNum,
                        Message = "Unexpected 'end' without a matching 'subgraph'.",
                        IsError = true
                    });
                }
                else
                {
                    subgraphStack.Pop();
                }
                continue;
            }

            string? activeSubgraphId = subgraphStack.Count > 0 ? subgraphStack.Peek().Id : null;
            ParseFlowchartStatement(doc, nodesById, activeSubgraphId, subgraphStack.Count > 0 ? subgraphStack.Peek() : null, line, lineNum, ref edgeCounter);
        }

        if (subgraphStack.Count > 0)
        {
            DiagramSubgraph unclosed = subgraphStack.Peek();
            doc.Diagnostics.Add(new DiagramDiagnostic
            {
                LineNumber = unclosed.LineNumber,
                Message = $"Subgraph '{unclosed.Title}' is missing a closing 'end'.",
                IsError = true
            });
        }
    }

    private static bool IsFlowchartDirective(string line)
    {
        string lower = line.ToLowerInvariant();
        return lower.StartsWith("direction ", StringComparison.Ordinal) ||
               lower.StartsWith("style ", StringComparison.Ordinal) ||
               lower.StartsWith("classdef ", StringComparison.Ordinal) ||
               lower.StartsWith("class ", StringComparison.Ordinal) ||
               lower.StartsWith("linkstyle ", StringComparison.Ordinal) ||
               lower.StartsWith("click ", StringComparison.Ordinal) ||
               lower.StartsWith("acctitle", StringComparison.Ordinal) ||
               lower.StartsWith("accdescr", StringComparison.Ordinal) ||
               lower.StartsWith("title ", StringComparison.Ordinal);
    }

    private static DiagramSubgraph ParseSubgraphHeader(string rest, int index, int lineNum)
    {
        if (string.IsNullOrWhiteSpace(rest))
        {
            return new DiagramSubgraph
            {
                Id = $"subgraph_{index}",
                Title = $"Group {index}",
                LineNumber = lineNum
            };
        }

        // Format: subgraph id [Title]
        int bracketStart = rest.IndexOf('[');
        int bracketEnd = rest.LastIndexOf(']');
        if (bracketStart > 0 && bracketEnd > bracketStart)
        {
            string id = rest[..bracketStart].Trim();
            string title = Unquote(rest[(bracketStart + 1)..bracketEnd].Trim());
            return new DiagramSubgraph
            {
                Id = string.IsNullOrWhiteSpace(id) ? $"subgraph_{index}" : id,
                Title = string.IsNullOrWhiteSpace(title) ? id : title,
                LineNumber = lineNum
            };
        }

        string clean = Unquote(rest);
        string generatedId = new string(clean.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
        if (string.IsNullOrEmpty(generatedId))
        {
            generatedId = $"subgraph_{index}";
        }

        return new DiagramSubgraph
        {
            Id = generatedId,
            Title = clean,
            LineNumber = lineNum
        };
    }

    private static void ParseFlowchartStatement(
        DiagramDocument doc,
        Dictionary<string, DiagramNode> nodesById,
        string? activeSubgraphId,
        DiagramSubgraph? activeSubgraph,
        string line,
        int lineNum,
        ref int edgeCounter)
    {
        int pos = 0;

        if (!TryParseNodeGroup(line, ref pos, out List<ParsedNodeToken> currentGroup, out string? error))
        {
            doc.Diagnostics.Add(new DiagramDiagnostic
            {
                LineNumber = lineNum,
                Message = error ?? $"Could not parse flowchart statement '{line}'.",
                IsError = true
            });
            return;
        }

        List<DiagramNode> leftNodes = RegisterParsedNodes(doc, nodesById, activeSubgraphId, activeSubgraph, currentGroup, lineNum);

        SkipWhitespace(line, ref pos);
        while (pos < line.Length)
        {
            if (!TryParseEdgeOperator(line, ref pos, out EdgeStyle edgeStyle, out string? edgeLabel, out bool hasArrow, out string? edgeError))
            {
                doc.Diagnostics.Add(new DiagramDiagnostic
                {
                    LineNumber = lineNum,
                    Message = edgeError ?? $"Unexpected token near '{line[pos..]}'. Expected an arrow such as '-->', '-.->', or '==>'.",
                    IsError = true
                });
                return;
            }

            SkipWhitespace(line, ref pos);
            if (pos >= line.Length)
            {
                doc.Diagnostics.Add(new DiagramDiagnostic
                {
                    LineNumber = lineNum,
                    Message = "Expected a target node after edge connector.",
                    IsError = true
                });
                return;
            }

            if (!TryParseNodeGroup(line, ref pos, out List<ParsedNodeToken> rightGroup, out string? targetError))
            {
                doc.Diagnostics.Add(new DiagramDiagnostic
                {
                    LineNumber = lineNum,
                    Message = targetError ?? $"Invalid target node near '{line[pos..]}'.",
                    IsError = true
                });
                return;
            }

            List<DiagramNode> rightNodes = RegisterParsedNodes(doc, nodesById, activeSubgraphId, activeSubgraph, rightGroup, lineNum);

            foreach (DiagramNode fromNode in leftNodes)
            {
                foreach (DiagramNode toNode in rightNodes)
                {
                    edgeCounter++;
                    doc.Edges.Add(new DiagramEdge
                    {
                        Id = $"e{edgeCounter}",
                        FromId = fromNode.Id,
                        ToId = toNode.Id,
                        Label = string.IsNullOrWhiteSpace(edgeLabel) ? null : edgeLabel.Trim(),
                        Style = edgeStyle,
                        HasArrowHead = hasArrow,
                        LineNumber = lineNum
                    });
                }
            }

            leftNodes = rightNodes;
            SkipWhitespace(line, ref pos);
        }
    }

    private readonly record struct ParsedNodeToken(string Id, string? Label, NodeShape? Shape);

    private static List<DiagramNode> RegisterParsedNodes(
        DiagramDocument doc,
        Dictionary<string, DiagramNode> nodesById,
        string? activeSubgraphId,
        DiagramSubgraph? activeSubgraph,
        List<ParsedNodeToken> tokens,
        int lineNum)
    {
        var result = new List<DiagramNode>(tokens.Count);
        foreach (ParsedNodeToken token in tokens)
        {
            if (!nodesById.TryGetValue(token.Id, out DiagramNode? existing))
            {
                existing = new DiagramNode
                {
                    Id = token.Id,
                    Label = token.Label ?? token.Id,
                    Shape = token.Shape ?? NodeShape.Rectangle,
                    HasExplicitShape = token.Shape.HasValue,
                    SubgraphId = activeSubgraphId,
                    LineNumber = lineNum
                };
                nodesById[token.Id] = existing;
                doc.Nodes.Add(existing);
            }
            else
            {
                if (token.Shape.HasValue && (!existing.HasExplicitShape || !string.IsNullOrEmpty(token.Label)))
                {
                    existing.Shape = token.Shape.Value;
                    existing.HasExplicitShape = true;
                    if (!string.IsNullOrWhiteSpace(token.Label))
                    {
                        existing.Label = token.Label;
                    }
                }

                if (existing.SubgraphId is null && activeSubgraphId is not null)
                {
                    existing.SubgraphId = activeSubgraphId;
                }
            }

            if (activeSubgraph is not null &&
                string.Equals(existing.SubgraphId, activeSubgraph.Id, StringComparison.Ordinal) &&
                !activeSubgraph.NodeIds.Contains(existing.Id, StringComparer.Ordinal))
            {
                activeSubgraph.NodeIds.Add(existing.Id);
            }

            result.Add(existing);
        }

        return result;
    }

    private static bool TryParseNodeGroup(
        string text,
        ref int pos,
        out List<ParsedNodeToken> group,
        out string? error)
    {
        group = new List<ParsedNodeToken>();
        error = null;

        while (true)
        {
            SkipWhitespace(text, ref pos);
            if (!TryParseSingleNode(text, ref pos, out ParsedNodeToken token, out error))
            {
                return false;
            }

            group.Add(token);
            int saved = pos;
            SkipWhitespace(text, ref pos);
            if (pos < text.Length && text[pos] == '&')
            {
                pos++;
                continue;
            }

            pos = saved;
            return true;
        }
    }

    private static bool TryParseSingleNode(
        string text,
        ref int pos,
        out ParsedNodeToken token,
        out string? error)
    {
        token = default;
        error = null;

        SkipWhitespace(text, ref pos);
        if (pos >= text.Length)
        {
            error = "Expected a node identifier.";
            return false;
        }

        int idStart = pos;
        while (pos < text.Length)
        {
            char c = text[pos];
            if (char.IsLetterOrDigit(c) || c == '_' || c == '.')
            {
                pos++;
                continue;
            }

            // Allow single hyphen inside identifier only if followed by alphanumeric/underscore
            if (c == '-' && pos > idStart && pos + 1 < text.Length &&
                (char.IsLetterOrDigit(text[pos + 1]) || text[pos + 1] == '_'))
            {
                pos++;
                continue;
            }

            break;
        }

        if (pos == idStart)
        {
            error = $"Expected node identifier near '{text[pos..]}'.";
            return false;
        }

        string id = text[idStart..pos];
        if (pos >= text.Length)
        {
            token = new ParsedNodeToken(id, null, null);
            return true;
        }

        // Check multi-char shape delimiters BEFORE single-char delimiters!
        if (StartsWithAt(text, pos, "(["))
        {
            return TryReadShapeLabel(text, ref pos, id, "([", "])", NodeShape.Stadium, out token, out error);
        }

        if (StartsWithAt(text, pos, "[("))
        {
            return TryReadShapeLabel(text, ref pos, id, "[(", ")]", NodeShape.Cylinder, out token, out error);
        }

        if (StartsWithAt(text, pos, "{{"))
        {
            return TryReadShapeLabel(text, ref pos, id, "{{", "}}", NodeShape.Hexagon, out token, out error);
        }

        if (StartsWithAt(text, pos, "(("))
        {
            return TryReadShapeLabel(text, ref pos, id, "((", "))", NodeShape.Stadium, out token, out error);
        }

        if (text[pos] == '[')
        {
            return TryReadShapeLabel(text, ref pos, id, "[", "]", NodeShape.Rectangle, out token, out error);
        }

        if (text[pos] == '(')
        {
            return TryReadShapeLabel(text, ref pos, id, "(", ")", NodeShape.Rounded, out token, out error);
        }

        if (text[pos] == '{')
        {
            return TryReadShapeLabel(text, ref pos, id, "{", "}", NodeShape.Diamond, out token, out error);
        }

        token = new ParsedNodeToken(id, null, null);
        return true;
    }

    private static bool TryReadShapeLabel(
        string text,
        ref int pos,
        string id,
        string openDelim,
        string closeDelim,
        NodeShape shape,
        out ParsedNodeToken token,
        out string? error)
    {
        token = default;
        error = null;

        pos += openDelim.Length;
        int labelStart = pos;
        bool inQuotes = false;

        while (pos < text.Length)
        {
            char c = text[pos];
            if (c == '"' && (pos == labelStart || text[pos - 1] != '\\'))
            {
                inQuotes = !inQuotes;
                pos++;
                continue;
            }

            if (!inQuotes &&
                (StartsWithAt(text, pos, "-->") || StartsWithAt(text, pos, "-.->") || StartsWithAt(text, pos, "==>")))
            {
                error = $"Unclosed node shape '{openDelim}' for node '{id}' before edge connector. Expected '{closeDelim}'.";
                return false;
            }

            if (!inQuotes && StartsWithAt(text, pos, closeDelim))
            {
                string rawLabel = text[labelStart..pos].Trim();
                pos += closeDelim.Length;

                // Optional :::className suffix in Mermaid — ignore cleanly
                if (StartsWithAt(text, pos, ":::"))
                {
                    pos += 3;
                    while (pos < text.Length && (char.IsLetterOrDigit(text[pos]) || text[pos] is '_' or '-'))
                    {
                        pos++;
                    }
                }

                string cleanLabel = NormalizeLabel(Unquote(rawLabel));
                token = new ParsedNodeToken(id, string.IsNullOrEmpty(cleanLabel) ? id : cleanLabel, shape);
                return true;
            }

            pos++;
        }

        error = $"Unclosed node shape '{openDelim}' for node '{id}'. Expected '{closeDelim}'.";
        return false;
    }

    private static bool TryParseEdgeOperator(
        string text,
        ref int pos,
        out EdgeStyle style,
        out string? label,
        out bool hasArrow,
        out string? error)
    {
        style = EdgeStyle.Solid;
        label = null;
        hasArrow = true;
        error = null;

        SkipWhitespace(text, ref pos);
        if (pos >= text.Length)
        {
            error = "Expected edge operator.";
            return false;
        }

        // 1. Thick arrows: ==> or === or == label ==>
        if (StartsWithAt(text, pos, "==>"))
        {
            style = EdgeStyle.Thick;
            hasArrow = true;
            pos += 3;
            return TryParseOptionalPipeLabel(text, ref pos, out label, out error);
        }

        if (StartsWithAt(text, pos, "==="))
        {
            style = EdgeStyle.Thick;
            hasArrow = false;
            pos += 3;
            return TryParseOptionalPipeLabel(text, ref pos, out label, out error);
        }

        if (StartsWithAt(text, pos, "=="))
        {
            int endIdx = text.IndexOf("==>", pos + 2, StringComparison.Ordinal);
            if (endIdx > pos + 2)
            {
                style = EdgeStyle.Thick;
                hasArrow = true;
                label = NormalizeLabel(Unquote(text[(pos + 2)..endIdx].Trim()));
                pos = endIdx + 3;
                return true;
            }
        }

        // 2. Dashed arrows: -.-> or -.- or -. label .->
        if (StartsWithAt(text, pos, "-.->"))
        {
            style = EdgeStyle.Dashed;
            hasArrow = true;
            pos += 4;
            return TryParseOptionalPipeLabel(text, ref pos, out label, out error);
        }

        if (StartsWithAt(text, pos, "-.-"))
        {
            style = EdgeStyle.Dashed;
            hasArrow = false;
            pos += 3;
            return TryParseOptionalPipeLabel(text, ref pos, out label, out error);
        }

        if (StartsWithAt(text, pos, "-."))
        {
            int endIdx = text.IndexOf(".->", pos + 2, StringComparison.Ordinal);
            if (endIdx > pos + 2)
            {
                style = EdgeStyle.Dashed;
                hasArrow = true;
                label = NormalizeLabel(Unquote(text[(pos + 2)..endIdx].Trim()));
                pos = endIdx + 3;
                return true;
            }

            int dashEndIdx = text.IndexOf(".-", pos + 2, StringComparison.Ordinal);
            if (dashEndIdx > pos + 2)
            {
                style = EdgeStyle.Dashed;
                hasArrow = false;
                label = NormalizeLabel(Unquote(text[(pos + 2)..dashEndIdx].Trim()));
                pos = dashEndIdx + 2;
                return true;
            }
        }

        // 3. Solid arrows: --> or ---> or --- or -- label -->
        if (StartsWithAt(text, pos, "-->") || StartsWithAt(text, pos, "--->"))
        {
            style = EdgeStyle.Solid;
            hasArrow = true;
            while (pos < text.Length && text[pos] == '-') pos++;
            if (pos < text.Length && text[pos] == '>') pos++;
            return TryParseOptionalPipeLabel(text, ref pos, out label, out error);
        }

        if (StartsWithAt(text, pos, "---"))
        {
            style = EdgeStyle.Solid;
            hasArrow = false;
            while (pos < text.Length && text[pos] == '-') pos++;
            return TryParseOptionalPipeLabel(text, ref pos, out label, out error);
        }

        if (StartsWithAt(text, pos, "--"))
        {
            int arrowEnd = text.IndexOf("-->", pos + 2, StringComparison.Ordinal);
            if (arrowEnd > pos + 2)
            {
                style = EdgeStyle.Solid;
                hasArrow = true;
                label = NormalizeLabel(Unquote(text[(pos + 2)..arrowEnd].Trim()));
                pos = arrowEnd + 3;
                return true;
            }

            int lineEnd = text.IndexOf("---", pos + 2, StringComparison.Ordinal);
            if (lineEnd > pos + 2)
            {
                style = EdgeStyle.Solid;
                hasArrow = false;
                label = NormalizeLabel(Unquote(text[(pos + 2)..lineEnd].Trim()));
                pos = lineEnd + 3;
                return true;
            }
        }

        error = $"Expected edge connector near '{text[pos..]}'.";
        return false;
    }

    private static bool TryParseOptionalPipeLabel(
        string text,
        ref int pos,
        out string? label,
        out string? error)
    {
        label = null;
        error = null;

        int saved = pos;
        SkipWhitespace(text, ref pos);
        if (pos < text.Length && text[pos] == '|')
        {
            pos++;
            int closePipe = text.IndexOf('|', pos);
            if (closePipe < 0)
            {
                error = "Unclosed edge label '|'. Expected closing '|'.";
                return false;
            }

            label = NormalizeLabel(Unquote(text[pos..closePipe].Trim()));
            pos = closePipe + 1;
            return true;
        }

        pos = saved;
        return true;
    }

    // ==================== SEQUENCE DIAGRAM PARSER ====================

    private static void ParseSequence(DiagramDocument doc, string[] lines, int startIndex)
    {
        var participantsById = new Dictionary<string, SequenceParticipant>(StringComparer.Ordinal);

        SequenceParticipant EnsureParticipant(string id, int lineNum, string? label = null, bool isActor = false)
        {
            if (!participantsById.TryGetValue(id, out SequenceParticipant? p))
            {
                p = new SequenceParticipant
                {
                    Id = id,
                    Label = string.IsNullOrWhiteSpace(label) ? id : label.Trim(),
                    IsActor = isActor,
                    LineNumber = lineNum
                };
                participantsById[id] = p;
                doc.Participants.Add(p);
            }
            else if (!string.IsNullOrWhiteSpace(label))
            {
                p.Label = label.Trim();
                if (isActor) p.IsActor = true;
            }

            return p;
        }

        for (int i = startIndex; i < lines.Length; i++)
        {
            int lineNum = i + 1;
            string line = StripComment(lines[i]).Trim();
            if (string.IsNullOrEmpty(line))
            {
                continue;
            }

            if (IsSequenceControlDirective(line))
            {
                continue;
            }

            Match partMatch = SequenceParticipantRegex.Match(line);
            if (partMatch.Success)
            {
                bool isActor = string.Equals(partMatch.Groups[1].Value, "actor", StringComparison.OrdinalIgnoreCase);
                string id = partMatch.Groups[2].Value.Trim();
                string? label = partMatch.Groups[3].Success ? Unquote(partMatch.Groups[3].Value.Trim()) : null;
                EnsureParticipant(id, lineNum, label, isActor);
                continue;
            }

            Match noteMatch = SequenceNoteRegex.Match(line);
            if (noteMatch.Success)
            {
                bool isOver = noteMatch.Groups[1].Success;
                string firstId = isOver ? noteMatch.Groups[2].Value.Trim() : noteMatch.Groups[5].Value.Trim();
                string? secondId = isOver && noteMatch.Groups[3].Success ? noteMatch.Groups[3].Value.Trim() : null;
                string noteText = NormalizeLabel(noteMatch.Groups[6].Value.Trim());

                EnsureParticipant(firstId, lineNum);
                if (!string.IsNullOrEmpty(secondId))
                {
                    EnsureParticipant(secondId, lineNum);
                }

                doc.Messages.Add(new SequenceMessage
                {
                    FromId = firstId,
                    ToId = secondId ?? firstId,
                    NoteOverEndId = secondId,
                    Label = noteText,
                    IsNote = true,
                    LineNumber = lineNum
                });
                continue;
            }

            Match msgMatch = SequenceMessageRegex.Match(line);
            if (msgMatch.Success)
            {
                string fromId = msgMatch.Groups[1].Value.Trim();
                string arrow = msgMatch.Groups[2].Value;
                string toId = msgMatch.Groups[4].Value.Trim();
                string label = NormalizeLabel(msgMatch.Groups[5].Value.Trim());

                EnsureParticipant(fromId, lineNum);
                EnsureParticipant(toId, lineNum);

                bool isDashed = arrow.StartsWith("--", StringComparison.Ordinal);
                doc.Messages.Add(new SequenceMessage
                {
                    FromId = fromId,
                    ToId = toId,
                    Label = label,
                    Style = isDashed ? EdgeStyle.Dashed : EdgeStyle.Solid,
                    IsSelfCall = string.Equals(fromId, toId, StringComparison.Ordinal),
                    IsNote = false,
                    LineNumber = lineNum
                });
                continue;
            }

            doc.Diagnostics.Add(new DiagramDiagnostic
            {
                LineNumber = lineNum,
                Message = $"Invalid sequence statement '{line}'. Expected 'participant', 'Note over ...:', or 'A->>B: Message'.",
                IsError = true
            });
        }
    }

    private static bool IsSequenceControlDirective(string line)
    {
        string lower = line.ToLowerInvariant();
        return lower == "autonumber" ||
               lower == "end" ||
               lower.StartsWith("activate ", StringComparison.Ordinal) ||
               lower.StartsWith("deactivate ", StringComparison.Ordinal) ||
               lower.StartsWith("loop ", StringComparison.Ordinal) ||
               lower.StartsWith("alt ", StringComparison.Ordinal) ||
               lower.StartsWith("else", StringComparison.Ordinal) ||
               lower.StartsWith("opt ", StringComparison.Ordinal) ||
               lower.StartsWith("par ", StringComparison.Ordinal) ||
               lower.StartsWith("and ", StringComparison.Ordinal) ||
               lower.StartsWith("critical ", StringComparison.Ordinal) ||
               lower.StartsWith("option ", StringComparison.Ordinal) ||
               lower.StartsWith("break ", StringComparison.Ordinal) ||
               lower.StartsWith("rect ", StringComparison.Ordinal) ||
               lower.StartsWith("title ", StringComparison.Ordinal);
    }

    // ==================== ER DIAGRAM PARSER ====================

    private static void ParseEntityRelationship(DiagramDocument doc, string[] lines, int startIndex)
    {
        var entitiesByName = new Dictionary<string, ErEntity>(StringComparer.OrdinalIgnoreCase);
        ErEntity? activeEntity = null;
        int activeEntityStartLine = 0;

        ErEntity EnsureEntity(string name, int lineNum)
        {
            if (!entitiesByName.TryGetValue(name, out ErEntity? entity))
            {
                entity = new ErEntity
                {
                    Name = name,
                    LineNumber = lineNum
                };
                entitiesByName[name] = entity;
                doc.Entities.Add(entity);
            }
            return entity;
        }

        for (int i = startIndex; i < lines.Length; i++)
        {
            int lineNum = i + 1;
            string line = StripComment(lines[i]).Trim();
            if (string.IsNullOrEmpty(line))
            {
                continue;
            }

            if (activeEntity is not null)
            {
                if (line == "}")
                {
                    activeEntity = null;
                    continue;
                }

                // Handle trailing '}' on same line as attribute
                bool closesAfter = false;
                if (line.EndsWith('}'))
                {
                    closesAfter = true;
                    line = line[..^1].Trim();
                }

                if (!string.IsNullOrEmpty(line))
                {
                    Match attrMatch = ErAttributeRegex.Match(line);
                    if (attrMatch.Success)
                    {
                        var attr = new ErAttribute
                        {
                            Type = attrMatch.Groups[1].Value.Trim(),
                            Name = attrMatch.Groups[2].Value.Trim()
                        };

                        if (attrMatch.Groups[3].Success)
                        {
                            ParseErAttributeModifiers(attr, attrMatch.Groups[3].Value.Trim());
                        }

                        activeEntity.Attributes.Add(attr);
                    }
                    else
                    {
                        doc.Diagnostics.Add(new DiagramDiagnostic
                        {
                            LineNumber = lineNum,
                            Message = $"Invalid ER attribute '{line}' inside '{activeEntity.Name}'. Expected '<type> <name> [PK|FK|UK]'.",
                            IsError = true
                        });
                    }
                }

                if (closesAfter)
                {
                    activeEntity = null;
                }
                continue;
            }

            if (line.StartsWith("title ", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("direction ", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Match relMatch = ErRelationRegex.Match(line);
            if (relMatch.Success)
            {
                string left = relMatch.Groups[1].Value.Trim();
                string leftSym = relMatch.Groups[2].Value;
                string lineSym = relMatch.Groups[3].Value;
                string rightSym = relMatch.Groups[4].Value;
                string right = relMatch.Groups[5].Value.Trim();
                string label = Unquote(relMatch.Groups[6].Value.Trim());

                EnsureEntity(left, lineNum);
                EnsureEntity(right, lineNum);

                doc.Relationships.Add(new ErRelationship
                {
                    Left = left,
                    Right = right,
                    LeftSymbol = leftSym,
                    RightSymbol = rightSym,
                    Cardinality = $"{leftSym}{lineSym}{rightSym}",
                    Label = label,
                    IsIdentifying = lineSym == "--",
                    LineNumber = lineNum
                });
                continue;
            }

            Match entMatch = ErEntityStartRegex.Match(line);
            if (entMatch.Success)
            {
                string name = entMatch.Groups[1].Value.Trim();
                ErEntity entity = EnsureEntity(name, lineNum);
                if (!entMatch.Groups[2].Success)
                {
                    activeEntity = entity;
                    activeEntityStartLine = lineNum;
                }
                continue;
            }

            // Standalone entity name line
            if (IsSimpleIdentifier(line))
            {
                EnsureEntity(line, lineNum);
                continue;
            }

            doc.Diagnostics.Add(new DiagramDiagnostic
            {
                LineNumber = lineNum,
                Message = $"Invalid ER statement '{line}'. Expected 'ENTITY_A ||--o{{ ENTITY_B : label' or 'ENTITY {{ ... }}'.",
                IsError = true
            });
        }

        if (activeEntity is not null)
        {
            doc.Diagnostics.Add(new DiagramDiagnostic
            {
                LineNumber = activeEntityStartLine,
                Message = $"Entity block '{activeEntity.Name}' is missing a closing '}}'.",
                IsError = true
            });
        }
    }

    private static void ParseErAttributeModifiers(ErAttribute attr, string rest)
    {
        // Extract optional quoted comment
        int quoteStart = rest.IndexOf('"');
        if (quoteStart >= 0)
        {
            int quoteEnd = rest.LastIndexOf('"');
            if (quoteEnd > quoteStart)
            {
                attr.Comment = rest[(quoteStart + 1)..quoteEnd].Trim();
                rest = (rest[..quoteStart] + " " + rest[(quoteEnd + 1)..]).Trim();
            }
        }

        string[] tokens = rest.Split([' ', ',', '\t'], StringSplitOptions.RemoveEmptyEntries);
        foreach (string token in tokens)
        {
            switch (token.ToUpperInvariant())
            {
                case "PK":
                    attr.IsPrimaryKey = true;
                    break;
                case "FK":
                    attr.IsForeignKey = true;
                    break;
                case "UK":
                case "UNIQUE":
                    attr.IsUnique = true;
                    break;
            }
        }
    }

    // ==================== HELPERS ====================

    private static string StripComment(string line)
    {
        bool inQuotes = false;
        for (int i = 0; i < line.Length - 1; i++)
        {
            if (line[i] == '"' && (i == 0 || line[i - 1] != '\\'))
            {
                inQuotes = !inQuotes;
            }
            else if (!inQuotes && line[i] == '%' && line[i + 1] == '%')
            {
                return line[..i];
            }
        }
        return line;
    }

    private static string Unquote(string text)
    {
        if (text.Length >= 2 &&
            ((text[0] == '"' && text[^1] == '"') || (text[0] == '\'' && text[^1] == '\'')))
        {
            return text[1..^1].Replace("\\\"", "\"");
        }
        return text;
    }

    private static string NormalizeLabel(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        return text
            .Replace("<br/>", "\n", StringComparison.OrdinalIgnoreCase)
            .Replace("<br />", "\n", StringComparison.OrdinalIgnoreCase)
            .Replace("<br>", "\n", StringComparison.OrdinalIgnoreCase)
            .Replace("\\n", "\n", StringComparison.Ordinal);
    }

    private static bool StartsWithAt(string text, int index, string value)
    {
        if (index + value.Length > text.Length)
        {
            return false;
        }
        return string.Compare(text, index, value, 0, value.Length, StringComparison.Ordinal) == 0;
    }

    private static void SkipWhitespace(string text, ref int pos)
    {
        while (pos < text.Length && char.IsWhiteSpace(text[pos]))
        {
            pos++;
        }
    }

    private static bool IsSimpleIdentifier(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }
        foreach (char c in text)
        {
            if (!(char.IsLetterOrDigit(c) || c is '_' or '-'))
            {
                return false;
            }
        }
        return true;
    }
}
