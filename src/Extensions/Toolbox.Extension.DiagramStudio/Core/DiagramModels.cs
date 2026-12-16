using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace Toolbox.Extension.DiagramStudio.Core;

public enum DiagramKind
{
    Flowchart = 0,
    Sequence = 1,
    EntityRelationship = 2
}

public enum FlowDirection
{
    LR = 0,
    TD = 1
}

public enum NodeShape
{
    Rectangle = 0,
    Rounded = 1,
    Stadium = 2,
    Diamond = 3,
    Cylinder = 4,
    Hexagon = 5
}

public enum EdgeStyle
{
    Solid = 0,
    Dashed = 1,
    Thick = 2
}

public sealed class DiagramNode
{
    public string Id { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    public NodeShape Shape { get; set; } = NodeShape.Rectangle;

    public string? SubgraphId { get; set; }

    public int LineNumber { get; set; }

    public bool HasExplicitShape { get; set; }
}

public sealed class DiagramEdge
{
    public string Id { get; set; } = string.Empty;

    public string FromId { get; set; } = string.Empty;

    public string ToId { get; set; } = string.Empty;

    public string? Label { get; set; }

    public EdgeStyle Style { get; set; } = EdgeStyle.Solid;

    public bool HasArrowHead { get; set; } = true;

    public int LineNumber { get; set; }
}

public sealed class DiagramSubgraph
{
    public string Id { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public List<string> NodeIds { get; set; } = new();

    public int LineNumber { get; set; }
}

public sealed class SequenceParticipant
{
    public string Id { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    public bool IsActor { get; set; }

    public int LineNumber { get; set; }
}

public sealed class SequenceMessage
{
    public string FromId { get; set; } = string.Empty;

    public string ToId { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    public EdgeStyle Style { get; set; } = EdgeStyle.Solid;

    public bool IsSelfCall { get; set; }

    public bool IsNote { get; set; }

    public string? NoteOverEndId { get; set; }

    public int LineNumber { get; set; }
}

public sealed class ErAttribute
{
    public string Type { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public bool IsPrimaryKey { get; set; }

    public bool IsForeignKey { get; set; }

    public bool IsUnique { get; set; }

    public string? Comment { get; set; }
}

public sealed class ErEntity
{
    public string Name { get; set; } = string.Empty;

    public List<ErAttribute> Attributes { get; set; } = new();

    public int LineNumber { get; set; }
}

public sealed class ErRelationship
{
    public string Left { get; set; } = string.Empty;

    public string Right { get; set; } = string.Empty;

    public string Cardinality { get; set; } = string.Empty;

    public string LeftSymbol { get; set; } = string.Empty;

    public string RightSymbol { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    public bool IsIdentifying { get; set; } = true;

    public int LineNumber { get; set; }
}

public sealed class DiagramDiagnostic
{
    public int LineNumber { get; set; }

    public string Message { get; set; } = string.Empty;

    public bool IsError { get; set; } = true;
}

public sealed class DiagramDocument
{
    public DiagramKind Kind { get; set; } = DiagramKind.Flowchart;

    public FlowDirection Direction { get; set; } = FlowDirection.LR;

    public List<DiagramNode> Nodes { get; set; } = new();

    public List<DiagramEdge> Edges { get; set; } = new();

    public List<DiagramSubgraph> Subgraphs { get; set; } = new();

    public List<SequenceParticipant> Participants { get; set; } = new();

    public List<SequenceMessage> Messages { get; set; } = new();

    public List<ErEntity> Entities { get; set; } = new();

    public List<ErRelationship> Relationships { get; set; } = new();

    public List<DiagramDiagnostic> Diagnostics { get; set; } = new();

    public bool HasErrors => Diagnostics.Any(d => d.IsError);

    public DiagramDiagnostic? FirstError => Diagnostics.FirstOrDefault(d => d.IsError);

    public bool HasContent => Kind switch
    {
        DiagramKind.Flowchart => Nodes.Count > 0,
        DiagramKind.Sequence => Participants.Count > 0 || Messages.Count > 0,
        DiagramKind.EntityRelationship => Entities.Count > 0 || Relationships.Count > 0,
        _ => false
    };

    public string KindBadge => Kind switch
    {
        DiagramKind.Flowchart => "FLOW",
        DiagramKind.Sequence => "SEQ",
        DiagramKind.EntityRelationship => "ER",
        _ => "FLOW"
    };

    public string KindDisplayName => Kind switch
    {
        DiagramKind.Flowchart => $"Flowchart {Direction}",
        DiagramKind.Sequence => "Sequence",
        DiagramKind.EntityRelationship => "ER Diagram",
        _ => "Diagram"
    };

    public string MetricsSummary => Kind switch
    {
        DiagramKind.Flowchart => $"{KindDisplayName} · {Nodes.Count} {(Nodes.Count == 1 ? "node" : "nodes")} · {Edges.Count} {(Edges.Count == 1 ? "edge" : "edges")}",
        DiagramKind.Sequence => $"{KindDisplayName} · {Participants.Count} {(Participants.Count == 1 ? "participant" : "participants")} · {Messages.Count} {(Messages.Count == 1 ? "step" : "steps")}",
        DiagramKind.EntityRelationship => $"{KindDisplayName} · {Entities.Count} {(Entities.Count == 1 ? "entity" : "entities")} · {Relationships.Count} {(Relationships.Count == 1 ? "link" : "links")}",
        _ => "Diagram"
    };

    public string StatusBarSummary => Kind switch
    {
        DiagramKind.Flowchart => $"Diagram: Flowchart · {Nodes.Count} nodes · {Edges.Count} edges",
        DiagramKind.Sequence => $"Diagram: Sequence · {Participants.Count} participants · {Messages.Count} messages",
        DiagramKind.EntityRelationship => $"Diagram: ER · {Entities.Count} entities · {Relationships.Count} links",
        _ => "Diagram: Ready"
    };
}

public readonly record struct LayoutPoint(double X, double Y);

public sealed class LayoutNode
{
    public string Id { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    public NodeShape Shape { get; set; } = NodeShape.Rectangle;

    public string? SubgraphId { get; set; }

    public double X { get; set; }

    public double Y { get; set; }

    public double Width { get; set; }

    public double Height { get; set; }

    public int Layer { get; set; }

    public int OrderInLayer { get; set; }

    public double CenterX => X + (Width / 2.0);

    public double CenterY => Y + (Height / 2.0);

    public double Right => X + Width;

    public double Bottom => Y + Height;
}

public sealed class LayoutEdge
{
    public string Id { get; set; } = string.Empty;

    public string FromId { get; set; } = string.Empty;

    public string ToId { get; set; } = string.Empty;

    public string? Label { get; set; }

    public EdgeStyle Style { get; set; } = EdgeStyle.Solid;

    public bool HasArrowHead { get; set; } = true;

    public bool IsBackEdge { get; set; }

    public List<LayoutPoint> Points { get; set; } = new();

    public LayoutPoint LabelPos { get; set; }
}

public sealed class LayoutSubgraphBox
{
    public string Id { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public double X { get; set; }

    public double Y { get; set; }

    public double Width { get; set; }

    public double Height { get; set; }

    public int ColorIndex { get; set; }
}

public sealed class LayoutSequenceLifeline
{
    public string ParticipantId { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    public bool IsActor { get; set; }

    public double BoxX { get; set; }

    public double BoxY { get; set; }

    public double BoxWidth { get; set; }

    public double BoxHeight { get; set; }

    public double LifelineX { get; set; }

    public double LifelineTopY { get; set; }

    public double LifelineBottomY { get; set; }

    public int ColorIndex { get; set; }
}

public sealed class LayoutSequenceArrow
{
    public string FromId { get; set; } = string.Empty;

    public string ToId { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    public EdgeStyle Style { get; set; } = EdgeStyle.Solid;

    public bool IsSelfCall { get; set; }

    public bool IsNote { get; set; }

    public double Y { get; set; }

    public double FromX { get; set; }

    public double ToX { get; set; }

    public List<LayoutPoint> Points { get; set; } = new();

    public LayoutPoint LabelPos { get; set; }

    public double NoteX { get; set; }

    public double NoteY { get; set; }

    public double NoteWidth { get; set; }

    public double NoteHeight { get; set; }
}

public sealed class LayoutErBox
{
    public string Name { get; set; } = string.Empty;

    public List<ErAttribute> Attributes { get; set; } = new();

    public double X { get; set; }

    public double Y { get; set; }

    public double Width { get; set; }

    public double Height { get; set; }

    public double HeaderHeight { get; set; } = 36;

    public double RowHeight { get; set; } = 26;

    public int ColorIndex { get; set; }

    public double CenterX => X + (Width / 2.0);

    public double CenterY => Y + (Height / 2.0);

    public double Right => X + Width;

    public double Bottom => Y + Height;
}

public sealed class LayoutErLink
{
    public string Left { get; set; } = string.Empty;

    public string Right { get; set; } = string.Empty;

    public string Cardinality { get; set; } = string.Empty;

    public string LeftSymbol { get; set; } = string.Empty;

    public string RightSymbol { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    public bool IsIdentifying { get; set; } = true;

    public List<LayoutPoint> Points { get; set; } = new();

    public LayoutPoint LabelPos { get; set; }

    public LayoutPoint LeftCardinalityPos { get; set; }

    public LayoutPoint RightCardinalityPos { get; set; }
}

public sealed class DiagramLayoutResult
{
    public DiagramKind Kind { get; set; } = DiagramKind.Flowchart;

    public FlowDirection Direction { get; set; } = FlowDirection.LR;

    public double Width { get; set; } = 400;

    public double Height { get; set; } = 240;

    public List<LayoutNode> Nodes { get; set; } = new();

    public List<LayoutEdge> Edges { get; set; } = new();

    public List<LayoutSubgraphBox> SubgraphBoxes { get; set; } = new();

    public List<LayoutSequenceLifeline> SequenceLifelines { get; set; } = new();

    public List<LayoutSequenceArrow> SequenceArrows { get; set; } = new();

    public List<LayoutErBox> ErBoxes { get; set; } = new();

    public List<LayoutErLink> ErLinks { get; set; } = new();
}

public sealed class DiagramTemplate
{
    public string Id { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;

    public DiagramKind Kind { get; init; }

    public string Code { get; init; } = string.Empty;

    public string KindBadge => Kind switch
    {
        DiagramKind.Flowchart => "FLOW",
        DiagramKind.Sequence => "SEQ",
        DiagramKind.EntityRelationship => "ER",
        _ => "FLOW"
    };
}

public sealed class DiagramSnippet
{
    public string Id { get; init; } = string.Empty;

    public string Label { get; init; } = string.Empty;

    public string Badge { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;

    public string Code { get; init; } = string.Empty;
}

public sealed class SavedDiagramItem
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("code")]
    public string Code { get; set; } = string.Empty;

    [JsonPropertyName("kind")]
    public DiagramKind Kind { get; set; } = DiagramKind.Flowchart;

    [JsonPropertyName("updatedUtc")]
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public SavedDiagramItem Clone() => new()
    {
        Id = Id,
        Name = Name,
        Code = Code,
        Kind = Kind,
        UpdatedUtc = UpdatedUtc
    };
}
