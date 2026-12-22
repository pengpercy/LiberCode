using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ManagedMermaidFlowchartTests
{
    [Fact]
    public void ProjectsALabeledBranchingGraphIntoStableLayers()
    {
        var graph = Assert.IsType<ManagedMermaidFlowchart>(ManagedMermaidFlowchart.Parse("""
            graph TB
            Start["Start <now>"] --> Decision{Ready?}
            Decision -->|yes| Ready(Continue)
            Decision -->|no| Retry[Review] --> End[Done];
            Ready --> End
            """));
        Assert.Equal(MermaidFlowDirection.TopBottom, graph.Direction);
        Assert.Equal(new int[] { 0, 1, 2, 2, 3 }, graph.Nodes.Select(node => node.Layer));
        Assert.Equal("Start <now>", graph.Nodes[0].Label);
        Assert.Equal(MermaidNodeShape.Diamond, graph.Nodes[1].Shape);
        Assert.Equal(MermaidNodeShape.Rounded, graph.Nodes[2].Shape);
        Assert.Contains(graph.Edges, edge => edge.From == "Decision" && edge.To == "Retry" && edge.Label == "no");
    }

    [Theory]
    [InlineData("flowchart LR\nA --> B\nB --> A")]
    [InlineData("sequenceDiagram\nAlice->>Bob: hello")]
    [InlineData("flowchart LR\nA --> B\nclick A \"https://fixture.invalid/\"")]
    [InlineData("%%{init:{securityLevel:'loose'}}%%\nflowchart LR\nA-->B")]
    [InlineData("flowchart LR\nA --> B\nsubgraph secret")]
    public void UnsupportedOrActiveMarkupDoesNotRender(string literal) =>
        Assert.Null(ManagedMermaidFlowchart.Parse(literal));

    [Theory]
    [InlineData("A@{ shape: rect }")]
    [InlineData("A@  { shape: rect }")]
    [InlineData("A[\"<img>\"]")]
    [InlineData("A[\"<IMG alt='label' />\"]")]
    [InlineData("A[\"</svg>\"]")]
    public void StandaloneResourceMarkupAndNodeMetadataUseLiteralDisclosure(string expression)
    {
        var literal = $"flowchart LR\n{expression}";
        Assert.True(ManagedMermaidFlowchart.RequiresLiteralDisclosure(literal));
        Assert.Null(ManagedMermaidFlowchart.Parse(literal));
    }

    [Theory]
    [InlineData("n < 10")]
    [InlineData("n<=10")]
    [InlineData("Start <now>")]
    [InlineData("Ask @ label")]
    public void PlainComparisonsAndTextRemainLiteralDiagramLabels(string label)
    {
        var literal = $"flowchart LR\nA[\"{label}\"]";
        Assert.False(ManagedMermaidFlowchart.RequiresLiteralDisclosure(literal));
        var graph = Assert.IsType<ManagedMermaidFlowchart>(ManagedMermaidFlowchart.Parse(literal));
        Assert.Equal(label, Assert.Single(graph.Nodes).Label);
    }

}
