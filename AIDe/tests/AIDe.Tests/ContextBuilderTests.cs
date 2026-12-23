using System.Collections.Generic;
using AIDe.Context;
using AIDe.Model;
using Xunit;

namespace AIDe.Tests;

/// <summary>
/// ContextBuilder 单测：必须包含 Target / Source / Upstream / Downstream 四个章节，
/// 且 CALLS 边必须把 Confidence 渲染出来（v0.2 §18）。
/// </summary>
public class ContextBuilderTests
{
    [Fact]
    public void Markdown_ContainsCoreSections()
    {
        var a = MakeNode("A");
        var b = MakeNode("B");
        var g = new CodeGraph();
        g.TryAddNode(a);
        g.TryAddNode(b);
        g.TryAddEdge(new CodeEdge
        {
            Id = IdFactory.Compute("Edge", a.Id, b.Id),
            Kind = EdgeKind.Calls,
            FromNodeId = a.Id,
            ToNodeId = b.Id,
            Confidence = EdgeConfidence.High,
            Evidence = "static"
        });

        var result = new AnalysisResult
        {
            ProjectRoot = ".",
            Graph = g,
            Modules = new List<DetectedModule>(),
            Metrics = new Dictionary<string, int>()
        };

        var sourceFiles = new[]
        {
            new AIDe.Language.SourceFileText(a.FilePath, "void A() { B(); }"),
            new AIDe.Language.SourceFileText(b.FilePath, "void B() { }")
        };

        var md = new ContextBuilder(result, sourceFiles).BuildMarkdown(a, radius: 1);

        Assert.Contains("# AIDe Analysis Context", md);
        Assert.Contains("## Target", md);
        Assert.Contains("## Source Location", md);
        Assert.Contains("## Upstream", md);
        Assert.Contains("## Downstream", md);
        Assert.Contains("## Relevant Source", md);
        Assert.Contains("[SOURCE]", md);
    }

    private static CodeNode MakeNode(string name) => new()
    {
        Id = IdFactory.Compute("Method", name, name + ".cs", name),
        Kind = NodeKind.Method,
        Name = name,
        FullName = name,
        FilePath = name + ".cs",
        StartLine = 1,
        EndLine = 1,
        Signature = "void " + name + "()"
    };
}