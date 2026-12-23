using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AIDe.Language;
using AIDe.Language.GDScript;
using AIDe.Model;
using Xunit;

namespace AIDe.Tests;

/// <summary>
/// GDScriptAnalyzer 单测：extends → Inherits；func → Method；call → Calls (Low)。
/// </summary>
public class GDScriptAnalyzerTests
{
    [Fact]
    public async Task Detects_Extends_And_Method()
    {
        var root = TempDir();
        var path = Path.Combine(root, "Player.gd");
        await File.WriteAllTextAsync(path, @"
extends Node2D
class_name Player

var _hp = 3

func _ready() -> void:
    _on_hit()

func _on_hit() -> void:
    _hp = _hp - 1
    if _hp <= 0:
        queue_free()
");

        var result = await new GDScriptAnalyzer().AnalyzeAsync(new LanguageAnalysisContext
        {
            Files = new[] { path },
            ProjectRoot = root
        });

        Assert.Equal(LanguageKind.GDScript, result.Language);
        Assert.Contains(result.Nodes, n => n.Kind == NodeKind.File && n.Name == "Player.gd");
        Assert.Contains(result.Nodes, n => n.Kind == NodeKind.Method && n.Name == "_ready");
        Assert.Contains(result.Nodes, n => n.Kind == NodeKind.Method && n.Name == "_on_hit");

        // 至少一条 INHERITS 边（extends Node2D）
        Assert.Contains(result.Edges, e => e.Kind == EdgeKind.Inherits);
        // 至少一条 CALLS 边（print / queue_free）
        Assert.Contains(result.Edges, e => e.Kind == EdgeKind.Calls);
    }

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "AIDeGD_" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        return dir;
    }
}