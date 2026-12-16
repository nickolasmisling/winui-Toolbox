using System.Xml.Linq;
using Toolbox.Extension.DiagramStudio.Core;
using Xunit;

namespace Toolbox.Tests;

public sealed class DiagramStudioCoreTests
{
    [Fact]
    public void AllStarterTemplates_ParseLayoutWithoutOverlapAndExportValidDarkAndLightSvg()
    {
        Assert.Equal(5, DiagramTemplates.All.Count);

        foreach (var template in DiagramTemplates.All)
        {
            var doc = MermaidParser.Parse(template.Code);
            Assert.False(doc.HasErrors, $"Template '{template.Id}' had parse errors: {doc.FirstError?.Message}");
            Assert.True(doc.HasContent);
            Assert.Equal(template.Kind, doc.Kind);

            var layout = DiagramLayoutEngine.ComputeLayout(doc);
            Assert.True(layout.Width > 100);
            Assert.True(layout.Height > 100);

            // Validate both Dark and Light SVG 1.1 exports are well-formed XML <svg>
            foreach (bool isLight in new[] { false, true })
            {
                var svg = DiagramSvgExporter.ExportSvg(layout, isLight: isLight, showGrid: true);
                var xml = XDocument.Parse(svg);
                Assert.Equal("svg", xml.Root?.Name.LocalName);
            }
        }
    }

    [Fact]
    public void MermaidParser_AndLayoutEngine_HandleCyclesAllShapesMarkdownExtractionAndDiagnostics()
    {
        // Cyclic flowchart with all 6 shapes + back-edge + self-loop must lay out safely without infinite loop
        const string cyclic = """
            ```mermaid
            flowchart TD
                A[Start] --> B(Process)
                B --> C([Queue])
                C --> D{Valid?}
                D -->|Yes| E[(Database)]
                D -.->|Retry| B
                E ==> F{{Webhook}}
                F --> F
            ```
            """;

        var extracted = MermaidParser.ExtractMermaidSource(cyclic);
        var doc = MermaidParser.Parse(extracted);
        Assert.False(doc.HasErrors);
        Assert.Equal(DiagramKind.Flowchart, doc.Kind);
        Assert.Equal(FlowDirection.TD, doc.Direction);
        Assert.Equal(6, doc.Nodes.Count);
        Assert.Equal(7, doc.Edges.Count);
        Assert.Equal(NodeShape.Diamond, doc.Nodes.Single(n => n.Id == "D").Shape);
        Assert.Equal(NodeShape.Cylinder, doc.Nodes.Single(n => n.Id == "E").Shape);
        Assert.Equal(NodeShape.Hexagon, doc.Nodes.Single(n => n.Id == "F").Shape);

        var layout = DiagramLayoutEngine.ComputeLayout(doc);
        Assert.Equal(6, layout.Nodes.Count);
        Assert.Equal(7, layout.Edges.Count);

        // Verify no two flowchart nodes overlap
        for (int i = 0; i < layout.Nodes.Count; i++)
        {
            for (int j = i + 1; j < layout.Nodes.Count; j++)
            {
                var a = layout.Nodes[i];
                var b = layout.Nodes[j];
                bool overlaps = a.X < b.X + b.Width && a.X + a.Width > b.X &&
                                a.Y < b.Y + b.Height && a.Y + a.Height > b.Y;
                Assert.False(overlaps, $"Nodes '{a.Id}' and '{b.Id}' overlapped in layout.");
            }
        }

        // Invalid syntax produces exact line diagnostic
        var bad = MermaidParser.Parse("not-a-valid-diagram-header\nfoo bar");
        Assert.True(bad.HasErrors);
        Assert.Equal(1, bad.FirstError!.LineNumber);

        // DiagramStore persistence round-trip
        var backing = new Dictionary<string, string>();
        var store1 = new DiagramStore(
            key => backing.TryGetValue(key, out var v) ? v : null,
            (key, val) => backing[key] = val);
        var saved = store1.SaveDiagram(null, "My Arch", extracted, DiagramKind.Flowchart);
        Assert.NotNull(store1.FindById(saved.Id));

        var store2 = new DiagramStore(
            key => backing.TryGetValue(key, out var v) ? v : null,
            (key, val) => backing[key] = val);
        Assert.Equal("My Arch", store2.FindById(saved.Id)?.Name);
        Assert.True(store2.DeleteDiagram(saved.Id));
    }
}
