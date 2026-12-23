using System.Linq;
using AIDe.Model;
using Xunit;

namespace AIDe.Tests;

/// <summary>
/// CodeGraph 单测：节点去重、边去重、EdgesFrom / EdgesTo 双向访问。
/// </summary>
public class GraphTests
{
    [Fact]
    public void AddNode_DedupesById()
    {
        var g = new CodeGraph();
        var n = new CodeNode { Id = "X", Kind = NodeKind.Class, Name = "X" };
        Assert.True(g.TryAddNode(n));
        Assert.False(g.TryAddNode(n)); // 二次插入同 Id 应该 false
        Assert.Single(g.Nodes);
    }

    [Fact]
    public void EdgesFrom_And_EdgesTo_Distinct()
    {
        var a = new CodeNode { Id = "A", Kind = NodeKind.Method, Name = "A" };
        var b = new CodeNode { Id = "B", Kind = NodeKind.Method, Name = "B" };
        var c = new CodeNode { Id = "C", Kind = NodeKind.Method, Name = "C" };
        var g = new CodeGraph();
        foreach (var n in new[] { a, b, c }) g.TryAddNode(n);
        g.TryAddEdge(MkEdge("A", "B"));
        g.TryAddEdge(MkEdge("C", "B"));

        // B 的 upstream = A + C
        var toB = g.EdgesTo(b.Id).ToList();
        Assert.Equal(2, toB.Count);
        // B 自己没发出 CALLS 边
        Assert.Empty(g.EdgesFrom(b.Id));
    }

    [Fact]
    public void AddEdge_Dedupes()
    {
        var g = new CodeGraph();
        g.TryAddNode(new CodeNode { Id = "A", Kind = NodeKind.Method, Name = "A" });
        g.TryAddNode(new CodeNode { Id = "B", Kind = NodeKind.Method, Name = "B" });

        Assert.True(g.TryAddEdge(MkEdge("A", "B")));
        Assert.False(g.TryAddEdge(MkEdge("A", "B")));
        Assert.Single(g.Edges);
    }

    private static CodeEdge MkEdge(string from, string to) => new()
    {
        Id = IdFactory.Compute("Edge", from, to),
        Kind = EdgeKind.Calls,
        FromNodeId = from,
        ToNodeId = to
    };
}