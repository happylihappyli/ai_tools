using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AIDe.Language;
using AIDe.Model;

namespace AIDe.Language.GDScript;

/// <summary>
/// GDScript Adapter（v0.2 第一版）。语法级、无 Godot 引擎。
/// plan §12 至少识别:
///   File / Class / Function / Variable / Constant / Signal
///   CALLS / READS / WRITES / DEPENDS_ON / EXTENDS / EMITS
///   decorators: extends / class_name / func / var / const / signal / @onready / @export
/// 注意：signal receiver 第一版拿不到，记 Unknown（plan §13 末段）。
/// </summary>
public sealed class GDScriptAnalyzer : ILanguageAnalyzer
{
    public LanguageKind Language => LanguageKind.GDScript;
    public bool CanAnalyze(string filePath) => LanguageDetector.DetectFile(filePath) == LanguageKind.GDScript;

    public Task<LanguageAnalysisResult> AnalyzeAsync(LanguageAnalysisContext context, CancellationToken cancellationToken = default)
    {
        var nodes = new List<CodeNode>();
        var rawEdges = new List<RawEdge>();
        var sourceFiles = new List<SourceFileText>();

        var projectRoot = context.ProjectRoot ?? "";
        var nodeIndex = new Dictionary<string, CodeNode>(StringComparer.Ordinal);
        var bySimpleName = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        CodeNode Add(CodeNode n)
        {
            if (nodeIndex.ContainsKey(n.Id)) return nodeIndex[n.Id];
            nodeIndex[n.Id] = n;
            nodes.Add(n);
            return n;
        }

        var projectNode = Add(new CodeNode
        {
            Id = IdFactory.Compute("GDScriptProject", projectRoot),
            Kind = NodeKind.Project,
            Name = string.IsNullOrEmpty(projectRoot) ? "project" : Path.GetFileName(projectRoot.TrimEnd(Path.DirectorySeparatorChar)),
            FullName = projectRoot,
            FilePath = projectRoot,
            StartLine = 1,
            EndLine = 1
        });

        foreach (var filePath in context.Files ?? Array.Empty<string>())
        {
            if (!File.Exists(filePath)) continue;
            string text;
            try { text = File.ReadAllText(filePath); }
            catch { continue; }
            sourceFiles.Add(new SourceFileText(filePath, text));

            var fileNode = Add(new CodeNode
            {
                Id = IdFactory.Compute("GDScriptFile", filePath),
                Kind = NodeKind.File,
                Name = Path.GetFileName(filePath),
                FullName = filePath,
                FilePath = filePath,
                StartLine = 1,
                EndLine = CountLines(text),
                ParentId = projectNode.Id
            });

            ParseGDScriptFile(filePath, text, fileNode, Add, bySimpleName, rawEdges);
        }

        // 第二遍：把"调用名 → 解析"换成 bySimpleName 表
        foreach (var filePath in context.Files ?? Array.Empty<string>())
        {
            if (!File.Exists(filePath)) continue;
            string text;
            try { text = File.ReadAllText(filePath); }
            catch { continue; }
            var fnode = nodeIndex.Values.FirstOrDefault(n => n.Kind == NodeKind.File && n.FullName == filePath);
            if (fnode == null) continue;
            ResolveCalls(filePath, text, fnode, nodeIndex, bySimpleName, rawEdges);
        }

        return Task.FromResult(new LanguageAnalysisResult
        {
            Language = LanguageKind.GDScript,
            Nodes = nodes,
            Edges = rawEdges,
            SourceFiles = sourceFiles
        });
    }

    private static void ParseGDScriptFile(string filePath, string text, CodeNode fileNode,
        Func<CodeNode, CodeNode> add, Dictionary<string, List<string>> bySimpleName, List<RawEdge> rawEdges)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var className = Path.GetFileNameWithoutExtension(filePath); // 默认

        // 顶层"类节点"——每个 .gd 都是一个 implicit class
        var scriptNode = add(new CodeNode
        {
            Id = IdFactory.Compute("GDScriptClass", filePath, className),
            Kind = NodeKind.Class,
            Name = className,
            FullName = className,
            FilePath = filePath,
            StartLine = 1,
            EndLine = lines.Length,
            ParentId = fileNode.Id
        });

        // bySimpleName 索引也加这个 class（局部状态，跟随本次 AnalyzeAsync）
        if (!bySimpleName.TryGetValue(className, out var list0))
        {
            list0 = new List<string>();
            bySimpleName[className] = list0;
        }
        if (!list0.Contains(scriptNode.Id)) list0.Add(scriptNode.Id);

        for (int ln = 0; ln < lines.Length; ln++)
        {
            var line = lines[ln].Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            if (line.StartsWith("class_name "))
            {
                var name = line.Substring("class_name ".Length).Trim().Split(' ')[0];
                // scriptNode 是 init-only，使用辅助位新建一个；这里仅作为 hint 写到 Metadata
                scriptNode.Metadata["ClassName"] = name;
                continue;
            }
            if (line.StartsWith("extends "))
            {
                var baseName = line.Substring("extends ".Length).Trim();
                // EXTENDS 边（plan §13）— 只记目标名字，不假装有 symbol
                var edgeId = IdFactory.Compute("Edge", "EXTENDS",
                    scriptNode.Id,
                    IdFactory.Compute("GDScriptExtends", baseName),
                    filePath, ln.ToString());
                rawEdges.Add(new RawEdge
                {
                    Kind = EdgeKind.Inherits,
                    FromNodeId = scriptNode.Id,
                    ToNodeId = IdFactory.Compute("GDScriptExtends", baseName),
                    Location = new SourceLocation(filePath, ln + 1, 0, ln + 1, 0),
                    Confidence = Confidence.Medium,
                    Evidence = "extends-decl"
                });
                continue;
            }
            if (line.StartsWith("func ") || line.StartsWith("static func ") || line.StartsWith("@onready func ") || line.StartsWith("@export func "))
            {
                var sig = ExtractFuncSignature(line);
                var fn = add(new CodeNode
                {
                    Id = IdFactory.Compute("GDScriptFunc", filePath, className + "." + sig.name, (ln + 1).ToString()),
                    Kind = NodeKind.Method,
                    Name = sig.name,
                    FullName = className + "." + sig.name,
                    FilePath = filePath,
                    StartLine = ln + 1,
                    EndLine = ln + 1,
                    ParentId = scriptNode.Id,
                    Signature = $"{sig.name}({sig.args})"
                });
                if (!bySimpleName.TryGetValue(sig.name, out var lf))
                {
                    lf = new List<string>();
                    bySimpleName[sig.name] = lf;
                }
                if (!lf.Contains(fn.Id)) lf.Add(fn.Id);
                continue;
            }
            if (line.StartsWith("var ") || line.StartsWith("@onready var ") || line.StartsWith("@export var "))
            {
                var name = ExtractNameAfter(line, "var ");
                if (string.IsNullOrEmpty(name)) continue;
                var v = add(new CodeNode
                {
                    Id = IdFactory.Compute("GDScriptVar", filePath, className + "." + name, (ln + 1).ToString()),
                    Kind = NodeKind.Field,
                    Name = name,
                    FullName = className + "." + name,
                    FilePath = filePath,
                    StartLine = ln + 1,
                    EndLine = ln + 1,
                    ParentId = scriptNode.Id
                });
                continue;
            }
            if (line.StartsWith("const "))
            {
                var name = ExtractNameAfter(line, "const ");
                if (string.IsNullOrEmpty(name)) continue;
                add(new CodeNode
                {
                    Id = IdFactory.Compute("GDScriptConst", filePath, className + "." + name, (ln + 1).ToString()),
                    Kind = NodeKind.Field,
                    Name = name,
                    FullName = className + "." + name,
                    FilePath = filePath,
                    StartLine = ln + 1,
                    EndLine = ln + 1,
                    ParentId = scriptNode.Id
                });
                continue;
            }
            if (line.StartsWith("signal "))
            {
                var name = ExtractNameAfter(line, "signal ");
                if (string.IsNullOrEmpty(name)) continue;
                var sn = add(new CodeNode
                {
                    Id = IdFactory.Compute("GDScriptSignal", filePath, className + "." + name, (ln + 1).ToString()),
                    Kind = NodeKind.Method, // 我们复用 Method 表示 signal（待 v0.3 拆）
                    Name = name,
                    FullName = className + "." + name,
                    FilePath = filePath,
                    StartLine = ln + 1,
                    EndLine = ln + 1,
                    ParentId = scriptNode.Id,
                    Signature = "signal " + name
                });
                sn.Metadata["KindDetail"] = "signal";
                continue;
            }
            if (line.EndsWith(")") || (line.Contains("(") && line.Contains(")")))
            {
                // EMITS：信号名出现在 func 内 emit/emit_signal — 不严格实现，记语句级 placeholder
                var emitMatch = EmitRegex.Match(line);
                if (emitMatch.Success)
                {
                    var sigName = emitMatch.Groups[1].Value;
                    var targetId = IdFactory.Compute("GDScriptSignalLookup", sigName);
                    rawEdges.Add(new RawEdge
                    {
                        Kind = EdgeKind.DependsOn,
                        FromNodeId = scriptNode.Id,
                        ToNodeId = targetId,
                        Location = new SourceLocation(filePath, ln + 1, 0, ln + 1, 0),
                        Confidence = Confidence.Low,
                        Evidence = "emit-usage"
                    });
                }
            }
        }
    }

    private static void ResolveCalls(string filePath, string text, CodeNode fileNode,
        Dictionary<string, CodeNode> nodeIndex, Dictionary<string, List<string>> bySimpleName,
        List<RawEdge> outEdges)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (int ln = 0; ln < lines.Length; ln++)
        {
            var line = lines[ln].Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            // 简化：只看"方法名(" — 跳过 var 类型 / const 类型等
            var matches = CallRegex.Matches(line);
            foreach (Match m in matches)
            {
                var fname = m.Groups[1].Value;
                if (string.IsNullOrEmpty(fname)) continue;
                if (fname == "if" || fname == "while" || fname == "for" || fname == "match" || fname == "def" || fname == "return" || fname == "elif") continue;
                var fromId = EnclosingFn(nodeIndex, filePath, ln + 1);
                if (fromId == null) continue;
                if (bySimpleName.TryGetValue(fname, out var cands) && cands.Count > 0)
                {
                    outEdges.Add(new RawEdge
                    {
                        Kind = EdgeKind.Calls,
                        FromNodeId = fromId,
                        ToNodeId = cands[0],
                        Location = new SourceLocation(filePath, ln + 1, 0, ln + 1, 0),
                        Confidence = Confidence.Low,
                        Evidence = "syntactic-name-match"
                    });
                }
            }
        }
    }

    private static string? EnclosingFn(Dictionary<string, CodeNode> index, string filePath, int line)
    {
        CodeNode? best = null;
        int bestStart = -1;
        foreach (var n in index.Values)
        {
            if (n.Kind != NodeKind.Method) continue;
            if (!string.Equals(n.FilePath, filePath, StringComparison.OrdinalIgnoreCase)) continue;
            if (n.StartLine <= line && (best == null || n.StartLine > bestStart))
            {
                best = n; bestStart = n.StartLine;
            }
        }
        return best?.Id;
    }

    private static (string name, string args) ExtractFuncSignature(string line)
    {
        // func name(args):
        var parts = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string name = "?";
        string args = "";
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i] == "func") { if (i + 1 < parts.Length) name = parts[i + 1]; break; }
        }
        var lpar = name.IndexOf('(');
        if (lpar >= 0)
        {
            args = name.Substring(lpar + 1);
            if (args.EndsWith(":")) args = args.Substring(0, args.Length - 1);
            if (args.EndsWith(")")) args = args.Substring(0, args.Length - 1);
            name = name.Substring(0, lpar);
        }
        return (name, args);
    }

    private static string ExtractNameAfter(string line, string prefix)
    {
        var rest = line.Substring(prefix.Length).Trim().Split(' ')[0];
        if (rest.EndsWith(":")) rest = rest.Substring(0, rest.Length - 1);
        return rest;
    }

    private static int CountLines(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        int n = 1;
        foreach (var c in text) if (c == '\n') n++;
        return n;
    }

    private static readonly Regex CallRegex = new(@"\b([A-Za-z_]\w*)\s*\(", RegexOptions.Compiled);
    private static readonly Regex EmitRegex = new(@"\bemit(?:_signal)?\s*\(\s*""([A-Za-z_]\w*)""\s*\)", RegexOptions.Compiled);
}
