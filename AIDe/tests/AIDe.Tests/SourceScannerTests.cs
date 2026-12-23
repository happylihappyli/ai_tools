using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AIDe.Language;
using AIDe.Language.CSharp;
using AIDe.Model;
using Xunit;

namespace AIDe.Tests;

/// <summary>
/// v0.2 CSharpAnalyzer 的等价回归测试。
/// v0.1 是 SourceScanner.Scan(Compilation)，v0.2 已统一成 ILanguageAnalyzer.AnalyzeAsync(LanguageAnalysisContext)。
/// 这里用临时目录 + .cs 文件，直接断言节点/边都被正确识别。
/// </summary>
public class SourceScannerTests
{
    [Fact]
    public async Task Scan_DiscoversClassMethodPropertyField()
    {
        var root = TempDir();
        var path = Path.Combine(root, "Greeter.cs");
        await File.WriteAllTextAsync(path, @"
namespace SampleNs
{
    public class Greeter
    {
        public string Prefix { get; set; }
        private int _count;

        public string Hello(string name)
        {
            return Prefix + "" "" + name;
        }
    }
}
");

        var analyzer = new CSharpAnalyzer();
        var ctx = new LanguageAnalysisContext
        {
            Files = new[] { path },
            ProjectRoot = root
        };
        var result = await analyzer.AnalyzeAsync(ctx);

        Assert.Equal(LanguageKind.CSharp, result.Language);
        Assert.Contains(result.Nodes, n => n.Kind == NodeKind.File && n.Name == "Greeter.cs");
        Assert.Contains(result.Nodes, n => n.Kind == NodeKind.Namespace && n.Name == "SampleNs");
        Assert.Contains(result.Nodes, n => n.Kind == NodeKind.Class && n.Name == "Greeter");
        Assert.Contains(result.Nodes, n => n.Kind == NodeKind.Property && n.Name == "Prefix");
        Assert.Contains(result.Nodes, n => n.Kind == NodeKind.Field && n.Name == "_count");
        Assert.Contains(result.Nodes, n => n.Kind == NodeKind.Method && n.Name == "Hello");
    }

    [Fact]
    public async Task Scan_StableId_AfterRepeatedScan()
    {
        var root = TempDir();
        var path = Path.Combine(root, "X.cs");
        await File.WriteAllTextAsync(path, "namespace X { public class Y { public int M() => 1; } }");

        var analyzer = new CSharpAnalyzer();
        var ctx = new LanguageAnalysisContext
        {
            Files = new[] { path },
            ProjectRoot = root
        };

        var a = await analyzer.AnalyzeAsync(ctx);
        var b = await analyzer.AnalyzeAsync(ctx);

        var idA = a.Nodes.First(n => n.Name == "M").Id;
        var idB = b.Nodes.First(n => n.Name == "M").Id;
        Assert.Equal(idA, idB);
    }

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "AIDeTests_" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        return dir;
    }
}