using System.Linq;
using AIDe.Analysis;
using AIDe.Model;
using Xunit;

namespace AIDe.Tests;

/// <summary>
/// ImpactAnalyzer 单测：UPSTREAM / DOWNSTREAM 方向必须正确，半径截断。
/// </summary>
public class ImpactAnalyzerTests
{
    [Fact]
    public void Impact_Upstream_And_Downstream_Separated()
    {
        // A → B → C ：target=B
        var a = MakeNode("A", "ns.A");
        var b = MakeNode("B", "ns.B");
        var c = MakeNode("C", "ns.C");

        var g = new CodeGraph();
        g.TryAddNode(a);
        g.TryAddNode(b);
        g.TryAddNode(c);
        g.TryAddEdge(MkEdge(a.Id, b.Id));
        g.TryAddEdge(MkEdge(b.Id, c.Id));

        var imp = new ImpactAnalyzer().Analyze(g, b, radius: 2);

        Assert.NotNull(imp.Target);
        Assert.Equal(b.Id, imp.Target!.Id);

        // Upstream 应包含 A
        Assert.Contains(imp.UpstreamPaths, p => p.Contains(a.Id));
        // Downstream 应包含 C
        Assert.Contains(imp.DownstreamPaths, p => p.Contains(c.Id));
        // Upstream 不应包含 C（错向）
        Assert.DoesNotContain(imp.UpstreamPaths, p => p.Contains(c.Id));
    }

    [Fact]
    public void Impact_Radius_Truncates()
    {
        // 链 A → B → C → D；radius=1 from B → 只看到 A（upstream）和 C（downstream）
        var a = MakeNode("A");
        var b = MakeNode("B");
        var c = MakeNode("C");
        var d = MakeNode("D");
        var g = new CodeGraph();
        foreach (var n in new[] { a, b, c, d }) g.TryAddNode(n);
        g.TryAddEdge(MkEdge(a.Id, b.Id));
        g.TryAddEdge(MkEdge(b.Id, c.Id));
        g.TryAddEdge(MkEdge(c.Id, d.Id));

        var imp = new ImpactAnalyzer().Analyze(g, b, radius: 1);
        Assert.Contains(imp.UpstreamPaths, p => p.Contains(a.Id));
        Assert.DoesNotContain(imp.UpstreamPaths, p => p.Contains(d.Id));
        Assert.Contains(imp.DownstreamPaths, p => p.Contains(c.Id));
        Assert.DoesNotContain(imp.DownstreamPaths, p => p.Contains(d.Id));
    }

    private static CodeNode MakeNode(string name, string full = null!) => new()
    {
        Id = IdFactory.Compute("Method", name, name + ".cs", name),
        Kind = NodeKind.Method,
        Name = name,
        FullName = full ?? name,
        FilePath = name + ".cs"
    };

    private static CodeEdge MkEdge(string from, string to) => new()
    {
        Id = IdFactory.Compute("Edge", from, to),
        Kind = EdgeKind.Calls,
        FromNodeId = from,
        ToNodeId = to
    };
}