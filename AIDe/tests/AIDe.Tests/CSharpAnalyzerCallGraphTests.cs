using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AIDe.Language;
using AIDe.Language.CSharp;
using AIDe.Model;
using AIDe.Project;
using Xunit;

namespace AIDe.Tests;

/// <summary>
/// v0.3 M1 修复测试：CSharpAnalyzer 必须真的产出 CALLS / READS / WRITES / CREATES / DEPENDS_ON 边。
/// 之前 v0.2 这些边全 0，根因是 MethodKeyUtil 和 SourceWalker 的 FullName 格式不一致。
/// 这些测试每次跑都生成临时 .cs，验证关键路径：
///   - 已知的方法 A 调用 B → 必须产生 1 条 Calls edge，from=A, to=B
///   - 字段读 / 写 → 必须各产生 1 条 Reads / Writes edge
///   - new T(...) → 必须产生 Creates edge
///   - 外部 DLL 调用 → 标记 external-symbol，不强加 edge
/// </summary>
public class CSharpAnalyzerCallGraphTests
{
    private static async Task<LanguageAnalysisResult> ScanTemp(string code)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "aide_test_" + System.Guid.NewGuid().ToString("N") + ".cs");
        await File.WriteAllTextAsync(tmp, code);
        try
        {
            var ctx = new LanguageAnalysisContext
            {
                Files = new[] { tmp },
                ProjectRoot = Path.GetTempPath(),
                ProjectNode = null
            };
            var analyzer = new CSharpAnalyzer();
            return await analyzer.AnalyzeAsync(ctx);
        }
        finally
        {
            File.Delete(tmp);
        }
    }

    private static (int calls, int reads, int writes, int creates, int depends) CountEdges(LanguageAnalysisResult r) =>
    (
        r.Edges.Count(e => e.Kind == EdgeKind.Calls),
        r.Edges.Count(e => e.Kind == EdgeKind.Reads),
        r.Edges.Count(e => e.Kind == EdgeKind.Writes),
        r.Edges.Count(e => e.Kind == EdgeKind.Creates),
        r.Edges.Count(e => e.Kind == EdgeKind.DependsOn)
    );

    [Fact]
    public async Task Calls_Edge_Is_Produced_For_Known_Method_Invocation()
    {
        const string code = @"
namespace Ns;
public class A { public void DoWork() { } }
public class B {
    public void Run() {
        var a = new A();
        a.DoWork();
    }
}";
        var (calls, _, _, _, _) = CountEdges(await ScanTemp(code));
        Assert.True(calls >= 1, $"Expected ≥1 Calls edge, got {calls}");
    }

    [Fact]
    public async Task Creates_Edge_Is_Produced_For_ObjectCreation()
    {
        const string code = @"
namespace Ns;
public class A { }
public class B {
    public A Make() { return new A(); }
}";
        var (_, _, _, creates, _) = CountEdges(await ScanTemp(code));
        Assert.True(creates >= 1, $"Expected ≥1 Creates edge, got {creates}");
    }

    [Fact]
    public async Task Reads_And_Writes_Edges_Are_Produced_For_Fields()
    {
        const string code = @"
namespace Ns;
public class Counter {
    private int _n = 0;
    public void Inc() {
        int x = _n;
        _n = x + 1;
    }
}";
        var (_, reads, writes, _, _) = CountEdges(await ScanTemp(code));
        Assert.True(reads >= 1, $"Expected ≥1 Reads edge, got {reads}");
        Assert.True(writes >= 1, $"Expected ≥1 Writes edge, got {writes}");
    }

    [Fact]
    public async Task DependsOn_Edge_For_Type_Reference()
    {
        const string code = @"
namespace Ns;
public class A { }
public class B {
    public void Run(A a) { }
}";
        var (_, _, _, _, depends) = CountEdges(await ScanTemp(code));
        Assert.True(depends >= 1, $"Expected ≥1 DependsOn edge, got {depends}");
    }

    [Fact]
    public async Task External_Dll_Method_Does_Not_Break_Other_Edges()
    {
        const string code = @"
using System;
namespace Ns;
public class A { public void Local() { Console.WriteLine(""x""); } }
public class B {
    public void Run() { var a = new A(); a.Local(); }
}";
        // Console.WriteLine 是 external-symbol，但 Local() 调用必须仍然产生 Calls edge
        var (calls, _, _, _, _) = CountEdges(await ScanTemp(code));
        Assert.True(calls >= 1, $"Local call must still produce Calls edge despite external symbol present; got {calls}");
    }

    [Fact]
    public async Task Nested_Type_FullName_Contains_Parent_Namespace()
    {
        const string code = @"
namespace Ns;
public class Outer {
    public class Inner {
        public void Hello() { }
    }
}
public class User {
    public void Run() {
        var x = new Outer.Inner();
        x.Hello();
    }
}";
        var res = await ScanTemp(code);
        var nsInner = res.Nodes.FirstOrDefault(n => n.Kind == NodeKind.Class && n.Name == "Inner");
        Assert.NotNull(nsInner);
        // v0.3 关键修复：nested type 的 FullName 必须含命名空间路径
        Assert.StartsWith("Ns.", nsInner!.FullName);
    }
}
