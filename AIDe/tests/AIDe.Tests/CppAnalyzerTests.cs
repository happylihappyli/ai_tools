using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AIDe.Language;
using AIDe.Language.Cpp;
using AIDe.Model;
using Xunit;

namespace AIDe.Tests;

/// <summary>
/// CppAnalyzer 单测：v0.2 语法级 regex 实现，确认 class/function/CALLS 边都被识别，
/// 并且 CALLS 边显式标 Confidence.Low + evidence=syntactic-name-match（plan §22）。
/// </summary>
public class CppAnalyzerTests
{
    [Fact]
    public async Task Detects_Class_Function_And_LowConfidenceCall()
    {
        var root = TempDir();
        var path = Path.Combine(root, "demo.cpp");
        await File.WriteAllTextAsync(path, @"
namespace demo {
    class Greeter {
    public:
        void Hello();
        void Bye();
    };

    void Greeter::Hello() {
        Bye();
    }

    void Greeter::Bye() {
        printf(""bye"");
    }
}
");

        var result = await new CppAnalyzer().AnalyzeAsync(new LanguageAnalysisContext
        {
            Files = new[] { path },
            ProjectRoot = root
        });

        Assert.Equal(LanguageKind.Cpp, result.Language);
        Assert.Contains(result.Nodes, n => n.Kind == NodeKind.File && n.Name == "demo.cpp");
        Assert.Contains(result.Nodes, n => n.Kind == NodeKind.Namespace && n.Name == "demo");
        Assert.Contains(result.Nodes, n => n.Kind == NodeKind.Class && n.Name == "Greeter");
        Assert.Contains(result.Nodes, n => n.Kind == NodeKind.Method && n.Name == "Hello");

        // 至少有一条 CALLS 边，且必须 Low + syntactic-name-match
        var calls = result.Edges.Where(e => e.Kind == EdgeKind.Calls).ToList();
        Assert.NotEmpty(calls);
        Assert.All(calls, e =>
        {
            Assert.Equal(Confidence.Low, e.Confidence);
            Assert.Equal("syntactic-name-match", e.Evidence);
        });
    }

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "AIDeCpp_" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        return dir;
    }
}