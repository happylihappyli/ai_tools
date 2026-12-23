using System.IO;
using System.Linq;
using AIDe.Model;
using AIDe.Output;
using Xunit;

namespace AIDe.Tests;

/// <summary>
/// v0.3 M5: 验证 OutputFilter 正确解析 --no-X 标志并过滤边，
/// 同时保证 metrics.json 不受影响（baseline 永远真实）。
/// </summary>
public class OutputFilterTests
{
    [Fact]
    public void FromCliArgs_Parses_All_No_Flags()
    {
        var f = OutputFilter.FromCliArgs(new[] { "scan", "--no-call", "--no-read", "--no-deps" }, 1);
        Assert.NotNull(f.ExcludedEdgeKinds);
        Assert.Contains(EdgeKind.Calls, f.ExcludedEdgeKinds!);
        Assert.Contains(EdgeKind.Reads, f.ExcludedEdgeKinds!);
        Assert.Contains(EdgeKind.DependsOn, f.ExcludedEdgeKinds!);
        Assert.DoesNotContain(EdgeKind.Writes, f.ExcludedEdgeKinds!);
    }

    [Fact]
    public void FromCliArgs_NoFlags_Returns_Default()
    {
        var f = OutputFilter.FromCliArgs(new[] { "scan", "/some/path" }, 1);
        Assert.Null(f.ExcludedEdgeKinds);
        Assert.Same(OutputFilter.Default, f);
    }

    [Fact]
    public void FilterGraph_Removes_Excluded_Edges_Keeps_Nodes()
    {
        // 构造一个 4 method + 2 file 的小图
        var g = new CodeGraph();
        var a = MakeMethod("a"); var b = MakeMethod("b"); var c = MakeMethod("c");
        foreach (var n in new[] { a, b, c }) g.TryAddNode(n);
        g.TryAddEdge(MkEdge(a.Id, b.Id, EdgeKind.Calls));
        g.TryAddEdge(MkEdge(b.Id, c.Id, EdgeKind.Calls));
        g.TryAddEdge(MkEdge(a.Id, c.Id, EdgeKind.Reads));
        g.TryAddEdge(MkEdge(b.Id, c.Id, EdgeKind.DependsOn));

        var f = new OutputFilter { ExcludedEdgeKinds = new() { EdgeKind.Reads, EdgeKind.DependsOn } };
        var filtered = f.FilterGraph(g);

        Assert.NotNull(filtered);
        Assert.Equal(3, filtered!.Nodes.Count);  // 节点保留
        Assert.Equal(2, filtered.Edges.Count);   // 只剩 2 Calls
        Assert.All(filtered.Edges, e => Assert.Equal(EdgeKind.Calls, e.Kind));

        // 原图不受影响
        Assert.Equal(4, g.Edges.Count);
    }

    [Fact]
    public void FilterGraph_NoExcluded_Returns_Null()
    {
        var g = new CodeGraph();
        g.TryAddNode(MakeMethod("a"));
        var f = OutputFilter.Default;
        var filtered = f.FilterGraph(g);
        Assert.Null(filtered); // 不过滤 → 不 clone
    }

    [Fact]
    public void JsonWriter_Filtered_Has_Smaller_Edges_Json_But_Same_Metrics()
    {
        // 临时目录
        var tmp = Path.Combine(Path.GetTempPath(), "aide_m5_" + System.Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            // 5 个不同的 b/b2/b3/b4/b5，避免 Calls 边去重
            var g = new CodeGraph();
            var a = MakeMethod("A.Foo");
            var bs = new[] { "A.B1", "A.B2", "A.B3", "A.B4", "A.B5" }.Select(MakeMethod).ToList();
            foreach (var n in new[] { a }.Concat(bs)) g.TryAddNode(n);
            foreach (var b in bs)
                g.TryAddEdge(MkEdgeWithLocation(a.Id, b.Id, EdgeKind.Calls, "f.cs", 1));
            foreach (var b in bs)
                for (int i = 0; i < 20; i++)
                    g.TryAddEdge(MkEdgeWithLocation(a.Id, b.Id, EdgeKind.Reads, "f.cs", 10 + i));

            var result = new AnalysisResult
            {
                Graph = g,
                Modules = new(),
                Metrics = new() { ["Edges.Call"] = 5, ["Edges.Read"] = 100 },
                ProjectRoot = tmp
            };

            // 1) 默认（不过滤）→ edges.json 应该含 5 Calls + 100 Reads = 105
            var filter = OutputFilter.Default;
            JsonWriter.WriteAll(tmp, result, filter);

            var metricsFull = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(tmp, "metrics.json")));
            Assert.Equal(5, metricsFull.RootElement.GetProperty("Edges.Call").GetInt32());
            Assert.Equal(100, metricsFull.RootElement.GetProperty("Edges.Read").GetInt32());

            var edgesFull = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(tmp, "edges.json")));
            Assert.Equal(105, edgesFull.RootElement.GetArrayLength());

            // 2) 加 --no-read → edges.json 应该只剩 5 条 Calls，metrics.json 不变
            var f2 = new OutputFilter { ExcludedEdgeKinds = new() { EdgeKind.Reads } };
            JsonWriter.WriteAll(tmp, result, f2);

            var metricsTrimmed = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(tmp, "metrics.json")));
            Assert.Equal(5, metricsTrimmed.RootElement.GetProperty("Edges.Call").GetInt32());
            Assert.Equal(100, metricsTrimmed.RootElement.GetProperty("Edges.Read").GetInt32());  // 不变！

            var edgesTrimmed = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(tmp, "edges.json")));
            Assert.Equal(5, edgesTrimmed.RootElement.GetArrayLength());
        }
        finally { Directory.Delete(tmp, recursive: true); }
    }

    private static CodeNode MakeMethod(string name) => new()
    {
        Id = IdFactory.Compute("Method", name, name + ".cs"),
        Kind = NodeKind.Method,
        Name = name,
        FullName = name,
        FilePath = name + ".cs"
    };

    private static CodeEdge MkEdge(string from, string to, EdgeKind kind) => new()
    {
        Id = IdFactory.Compute("Edge", from, to, kind.ToString()),
        Kind = kind,
        FromNodeId = from,
        ToNodeId = to
    };

    private static CodeEdge MkEdgeWithLocation(string from, string to, EdgeKind kind, string file, int line) => new()
    {
        Id = IdFactory.Compute("Edge", kind.ToString(), from, to, file, line.ToString(), "1"),
        Kind = kind,
        FromNodeId = from,
        ToNodeId = to,
        Location = new SourceLocation(file, line, 1, line, 1)
    };
}
