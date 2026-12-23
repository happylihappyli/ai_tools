using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AIDe.Language;
using AIDe.Language.CSharp;
using AIDe.Model;
using Xunit;

namespace AIDe.Tests;

/// <summary>
/// v0.3 M2 修复测试：
///   - Unknown invocation 必须显式落到 sentinel 节点 _(unknown-call)，
///     而不是 silently drop（之前 v0.2 会全部 silent miss）
///   - Edge.Confidence 必须是 Unknown
///   - analyzer-level Metrics 必须含 "UnknownCalls"
///   - Program-level 输出：扫空项目必须显示 "no callers detected" 而不是
///     显示一堆 (in=0) 的 fake hubs
/// </summary>
public class UnknownCallSinkTests
{
    private static async Task<LanguageAnalysisResult> ScanTemp(string code)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "aide_unknown_" + System.Guid.NewGuid().ToString("N") + ".cs");
        await File.WriteAllTextAsync(tmp, code);
        try
        {
            var ctx = new LanguageAnalysisContext
            {
                Files = new[] { tmp },
                ProjectRoot = Path.GetTempPath(),
                ProjectNode = null
            };
            return await new CSharpAnalyzer().AnalyzeAsync(ctx);
        }
        finally { File.Delete(tmp); }
    }

    [Fact]
    public async Task Dynamic_Call_Is_Routed_To_UnknownSink()
    {
        // dynamic 调用 → Roslyn GetSymbolInfo 返回 null → 应落到 sentinel
        const string code = @"
namespace Ns;
public class Foo {
    public void Run() {
        dynamic d = null;
        d.SomeUnknownMethod(123);
    }
}";
        var res = await ScanTemp(code);
        var sink = res.Nodes.FirstOrDefault(n => n.Name == "_(unknown-call)");
        Assert.NotNull(sink);
        // 至少一条 Calls edge 指向 sink
        var unknownEdges = res.Edges
            .Where(e => e.Kind == EdgeKind.Calls && e.ToNodeId == sink!.Id)
            .ToList();
        Assert.True(unknownEdges.Count >= 1, $"Expected ≥1 edge to sentinel, got {unknownEdges.Count}");
        Assert.All(unknownEdges, e => Assert.Equal(Confidence.Unknown, e.Confidence));
    }

    [Fact]
    public async Task AnalyzerMetrics_Reports_UnknownCalls()
    {
        const string code = @"
namespace Ns;
public class Foo {
    public void Run() {
        dynamic d = null;
        d.Method1();
        d.Method2();
    }
}";
        var res = await ScanTemp(code);
        Assert.NotNull(res.Metrics);
        Assert.True(res.Metrics!.ContainsKey("UnknownCalls"), "Metrics should contain UnknownCalls");
        Assert.True(res.Metrics["UnknownCalls"] >= 2,
            $"Expected UnknownCalls ≥ 2 (Method1 + Method2), got {res.Metrics["UnknownCalls"]}");
    }

    [Fact]
    public async Task Known_Call_Does_Not_Generate_UnknownSink_Edge()
    {
        // 已知方法调用 → 不应触发 sentinel
        const string code = @"
namespace Ns;
public class A { public void DoWork() { } }
public class B {
    public void Run() { var a = new A(); a.DoWork(); }
}";
        var res = await ScanTemp(code);
        // 可能存在 sentinel 节点（之前 scan 残留），但不应有指向 sentinel 的 Calls edge
        var sinkEdges = res.Edges
            .Where(e => e.Kind == EdgeKind.Calls && e.Confidence == Confidence.Unknown)
            .ToList();
        Assert.Empty(sinkEdges);
    }
}
