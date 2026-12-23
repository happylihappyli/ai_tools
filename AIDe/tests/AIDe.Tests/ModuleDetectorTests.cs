using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AIDe.Analysis;
using AIDe.Language;
using AIDe.Language.CSharp;
using AIDe.Model;
using AIDe.Project;
using Xunit;

namespace AIDe.Tests;

/// <summary>
/// v0.3 M3 测试：ModuleDetector 必须把 nested type 归入父 module，
/// 不能让 1 个 member 的 nested type 单独成 module（v0.2 的 bug）。
/// 同时验证 RunTest / RunLevel / V\d+_ 等约定被识别为 Test。
/// </summary>
public class ModuleDetectorTests
{
    private static async Task<AnalysisResult> Scan(string code)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "aide_mod_" + System.Guid.NewGuid().ToString("N") + ".cs");
        await File.WriteAllTextAsync(tmp, code);
        try
        {
            var ctx = new LanguageAnalysisContext
            {
                Files = new[] { tmp },
                ProjectRoot = Path.GetTempPath(),
                ProjectNode = null
            };
            var langResult = await new CSharpAnalyzer().AnalyzeAsync(ctx);
            var graph = new CodeGraph { ProjectRoot = Path.GetTempPath() };
            foreach (var n in langResult.Nodes) graph.TryAddNode(n);
            foreach (var e in langResult.Edges)
            {
                if (string.IsNullOrEmpty(e.FromNodeId) || string.IsNullOrEmpty(e.ToNodeId)) continue;
                if (graph.FindNode(e.FromNodeId) == null) continue;
                graph.TryAddEdge(new CodeEdge
                {
                    Id = IdFactory.Compute("Edge", e.Kind.ToString(), e.FromNodeId, e.ToNodeId),
                    FromNodeId = e.FromNodeId,
                    ToNodeId = e.ToNodeId,
                    Kind = e.Kind
                });
            }
            var modules = new ModuleDetector().Detect(graph);
            return new AnalysisResult { Graph = graph, Modules = modules, Metrics = AIDe.Project.Metrics.Count(graph) };
        }
        finally { File.Delete(tmp); }
    }

    [Fact]
    public async Task Nested_Types_Are_Absorbed_Into_Parent_Module()
    {
        // Outer.Inner 和 Outer.SubEnum 是 nested 类型，namespace 都是 Ns
        const string code = @"
namespace Ns;
public class Outer {
    public class Inner { public void Hello() { } }
    public enum SubEnum { A, B, C }
}
public class TopLevel {
    public void Run() { var i = new Outer.Inner(); i.Hello(); }
}";
        var result = await Scan(code);
        // 期望：1 个 module（Outer + TopLevel + nested types 都归入 Ns namespace）
        Assert.Single(result.Modules);
        var m = result.Modules[0];
        Assert.True(m.MemberIds.Count >= 4, $"Expected ≥4 members (Outer, Inner, SubEnum, TopLevel), got {m.MemberIds.Count}");
    }

    [Fact]
    public async Task SingleMember_Noise_Module_Is_Absorbed()
    {
        // 两个文件：一个 large class + 一个 nested-standalone 命中的小 class
        const string code = @"
namespace Ns;
public class Big {
    public void Run() { var x = new Small(); x.Hello(); }
}
public class Small {
    public void Hello() { }
}";
        var result = await Scan(code);
        Assert.Single(result.Modules);
    }

    [Fact]
    public async Task RunTest_Convention_Is_Recognized_As_Test()
    {
        const string code = @"
namespace Ns;
public class Foo {
    public void RunTest28() { }
    public void RunTestLevel29() { }
    public void V622_RunGraphOnlyTest() { }
    public void RunLevel31Internal() { }
    public void RunTestFoo() { }    // ^RunTest 命中
    // 负面用例：
    public void NotATest() { }    // Test$ 单词边界失败（前有 A）
    public void ProcessData() { } // 完全不匹配
}";
        var res = await Scan(code);
        var tests = res.Graph.Nodes.Where(n => n.Kind == NodeKind.Test).Select(n => n.Name).ToList();
        Assert.Contains("RunTest28", tests);
        Assert.Contains("RunTestLevel29", tests);
        Assert.Contains("V622_RunGraphOnlyTest", tests);
        Assert.Contains("RunLevel31Internal", tests);
        Assert.Contains("RunTestFoo", tests);
        Assert.DoesNotContain("NotATest", tests);
        Assert.DoesNotContain("ProcessData", tests);
    }

    [Fact]
    public async Task MatchesConvention_Detects_All_Standard_Patterns()
    {
        // 通过 CSharpAnalyzer 间接验证 MatchesConvention：被识别为 Test 才说明 pattern 命中
        const string code = @"
namespace Ns;
public class Foo {
    public void SelfTest_X() { }
    public void Selftest_Y() { }
    public void Test_Foo() { }
    public void Tests() { }
    public void TestMyMethod() { }
    public void V622_RunGraphOnlyTest() { }
    public void V1000_Foo() { }
    public void RunTestLevel28() { }
    public void RunLevel31Internal() { }
    public void TestRun_Foo() { }
    // 负面：业务方法不应被识别为 Test
    public void Hello() { }
    public void ProcessData() { }
    public void Validate() { }
    public void NotATest() { }  // 单词边界：前面是 A → Test$ 不匹配
}";
        var res = await Scan(code);
        var testNames = res.Graph.Nodes.Where(n => n.Kind == NodeKind.Test).Select(n => n.Name).ToHashSet();
        Assert.Contains("SelfTest_X", testNames);
        Assert.Contains("Selftest_Y", testNames);
        Assert.Contains("Test_Foo", testNames);
        Assert.Contains("Tests", testNames);
        Assert.Contains("TestMyMethod", testNames);
        Assert.Contains("V622_RunGraphOnlyTest", testNames);
        Assert.Contains("V1000_Foo", testNames);
        Assert.Contains("RunTestLevel28", testNames);
        Assert.Contains("RunLevel31Internal", testNames);
        Assert.Contains("TestRun_Foo", testNames);
        Assert.DoesNotContain("Hello", testNames);
        Assert.DoesNotContain("ProcessData", testNames);
        Assert.DoesNotContain("Validate", testNames);
        Assert.DoesNotContain("NotATest", testNames);
    }
}
