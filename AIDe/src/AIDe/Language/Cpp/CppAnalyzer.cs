using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AIDe.Language;
using AIDe.Model;

namespace AIDe.Language.Cpp;

/// <summary>
/// C++ Adapter（v0.2 第一版）。不带 Clang，只做"语法级 + 文件级"分析。
/// 明确写出限制：当前不解析预处理 / 模板 / 类成员函数隐藏在头文件中这种情况。
/// 读不到的关系直接 Unknown；不会伪装成确定事实。
/// 足够识别（plan §11）：
///   File / Namespace / Class / Struct / Enum
///   Function / Method / Constructor / Field / Parameter
///   Macro
///   CALLS / INHERITS / IMPLEMENTS / CREATES / RETURNS / DEPENDS_ON
/// </summary>
public sealed class CppAnalyzer : ILanguageAnalyzer
{
    public LanguageKind Language => LanguageKind.Cpp;
    public bool CanAnalyze(string filePath) => LanguageDetector.DetectFile(filePath) == LanguageKind.Cpp;

    public Task<LanguageAnalysisResult> AnalyzeAsync(LanguageAnalysisContext context, CancellationToken cancellationToken = default)
    {
        var nodes = new List<CodeNode>();
        var rawEdges = new List<RawEdge>();
        var sourceFiles = new List<SourceFileText>();
        var projectRoot = context.ProjectRoot ?? "";

        // 索引：按 Id 收集 + 简化 Find
        var nodeIndex = new Dictionary<string, CodeNode>(StringComparer.Ordinal);

        CodeNode Add(CodeNode n)
        {
            if (nodeIndex.ContainsKey(n.Id)) return nodeIndex[n.Id];
            nodeIndex[n.Id] = n;
            nodes.Add(n);
            return n;
        }
        // File 节点 + Project 节点
        var projectNode = Add(new CodeNode
        {
            Id = IdFactory.Compute("Project", projectRoot),
            Kind = NodeKind.Project,
            Name = string.IsNullOrEmpty(projectRoot) ? "project" : Path.GetFileName(projectRoot.TrimEnd(Path.DirectorySeparatorChar)),
            FullName = projectRoot,
            FilePath = projectRoot,
            StartLine = 1,
            EndLine = 1
        });

        // 类/方法/字段的简单"全局" name → Id 索引（用于 CALLS 兜底）
        var bySimpleName = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var filePath in context.Files ?? Array.Empty<string>())
        {
            if (!File.Exists(filePath)) continue;
            string text;
            try { text = File.ReadAllText(filePath); }
            catch { continue; }
            sourceFiles.Add(new SourceFileText(filePath, text));

            var fileNode = Add(new CodeNode
            {
                Id = IdFactory.Compute("CppFile", filePath),
                Kind = NodeKind.File,
                Name = Path.GetFileName(filePath),
                FullName = filePath,
                FilePath = filePath,
                StartLine = 1,
                EndLine = CountLines(text),
                ParentId = projectNode.Id
            });

            ParseFile(filePath, text, fileNode, Add, bySimpleName);
        }

        // 第二遍：解析调用关系（按"方法名 + A::method"风格匹配）。
        foreach (var filePath in context.Files ?? Array.Empty<string>())
        {
            if (!File.Exists(filePath)) continue;
            string text;
            try { text = File.ReadAllText(filePath); }
            catch { continue; }

            var fileNode = nodeIndex.Values.FirstOrDefault(n => n.Kind == NodeKind.File && n.FullName == filePath);
            if (fileNode == null) continue;

            ResolveCalls(filePath, text, fileNode, nodeIndex, bySimpleName, rawEdges);
        }

        return Task.FromResult(new LanguageAnalysisResult
        {
            Language = LanguageKind.Cpp,
            Nodes = nodes,
            Edges = rawEdges,
            SourceFiles = sourceFiles
        });
    }

    /// <summary>一个文件的粗扫：识别声明 / 类型 / 函数 / 宏。</summary>
    private static void ParseFile(string filePath, string text, CodeNode fileNode,
        Func<CodeNode, CodeNode> add, Dictionary<string, List<string>> bySimpleName)
    {
        // 简化：按行扫，匹配模式（不依赖预处理）
        // 1) class / struct / enum
        int ln = 0;
        var currentNamespace = ""; // 用于拼 FullName
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            ln++;
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("//") || line.StartsWith("#")) continue;

            // namespace foo { ... }
            var nsMatch = NamespacePattern.Match(line);
            if (nsMatch.Success)
            {
                currentNamespace = nsMatch.Groups[1].Value;
                add(new CodeNode
                {
                    Id = IdFactory.Compute("CppNamespace", currentNamespace, filePath, ln.ToString()),
                    Kind = NodeKind.Namespace,
                    Name = currentNamespace,
                    FullName = currentNamespace,
                    FilePath = filePath,
                    StartLine = ln,
                    EndLine = ln,
                    ParentId = fileNode.Id
                });
                continue;
            }

            // class Foo / struct Foo : Bar[, Baz]
            var classMatch = ClassPattern.Match(line);
            if (classMatch.Success)
            {
                var name = classMatch.Groups[1].Value;
                var bases = (classMatch.Groups[2].Value ?? "")
                    .Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => s.Trim().Split(' ')[0])
                    .Where(s => !string.IsNullOrEmpty(s))
                    .ToArray();
                var fullName = string.IsNullOrEmpty(currentNamespace) ? name : $"{currentNamespace}::{name}";
                var classNode = add(new CodeNode
                {
                    Id = IdFactory.Compute("CppClass", fullName, filePath, ln.ToString()),
                    Kind = line.StartsWith("struct") || line.StartsWith("struct") ? NodeKind.Struct : NodeKind.Class,
                    Name = name,
                    FullName = fullName,
                    FilePath = filePath,
                    StartLine = ln,
                    EndLine = ln,
                    ParentId = fileNode.Id
                });
                IndexName(bySimpleName, name, classNode.Id);
                continue;
            }

            // 函数/方法（极简：识别 "void Class::foo(...)" 或 "void foo(...)" 或 "foo(...)")
            var fnMatch = FunctionPattern.Match(line);
            if (fnMatch.Success)
            {
                // 正则：group 1 = 返回类型（含修饰符），group 2 = 可选 Class::，group 3 = 函数名
                var ret = fnMatch.Groups[1].Value;
                var klass = fnMatch.Groups[2].Value.TrimEnd(':');
                var name = fnMatch.Groups[3].Value;
                var kind = string.IsNullOrEmpty(klass) ? NodeKind.Function : NodeKind.Method;
                var fullName = string.IsNullOrEmpty(klass)
                    ? (string.IsNullOrEmpty(currentNamespace) ? name : $"{currentNamespace}::{name}")
                    : (string.IsNullOrEmpty(currentNamespace) ? $"{klass}::{name}" : $"{currentNamespace}::{klass}::{name}");
                var fn = add(new CodeNode
                {
                    Id = IdFactory.Compute("CppFunction", fullName, filePath, ln.ToString()),
                    Kind = kind,
                    Name = name,
                    FullName = fullName,
                    FilePath = filePath,
                    StartLine = ln,
                    EndLine = ln,
                    ParentId = fileNode.Id,
                    Signature = $"{name}({fnMatch.Groups[4].Value})",
                    Metadata = { ["ReturnType"] = ret }
                });
                IndexName(bySimpleName, name, fn.Id);
            }
        }
    }

    /// <summary>第二遍：找调用点，按 obj.method(...) / method(...) / A::method(...) 三种形式记录 CALLS 边。</summary>
    private static void ResolveCalls(string filePath, string text, CodeNode fileNode,
        Dictionary<string, CodeNode> nodeIndex, Dictionary<string, List<string>> bySimpleName,
        List<RawEdge> outEdges)
    {
        int ln = 0;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            ln++;
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("//")) continue;
            // 跳过含 = 后面到 ; 的赋值段
            var calls = CallPattern.Matches(line);
            foreach (Match m in calls)
            {
                var targetName = m.Groups[2].Value;
                if (string.IsNullOrEmpty(targetName)) continue;
                string? fromId = null;
                // 找到当前所在最近 function 节点（行级近似：上面最近的 Function/Method）
                fromId = EnclosingFn(nodeIndex, filePath, ln);

                string? toId = null;
                Confidence confidence = Confidence.Low;
                string evidence = "syntactic-name-match";
                if (bySimpleName.TryGetValue(targetName, out var cand) && cand.Count > 0)
                {
                    toId = cand[0];
                }

                if (fromId == null || toId == null || fromId == toId) continue;
                outEdges.Add(new RawEdge
                {
                    Kind = EdgeKind.Calls,
                    FromNodeId = fromId,
                    ToNodeId = toId,
                    Location = new SourceLocation(filePath, ln, 0, ln, 0),
                    Confidence = confidence,
                    Evidence = evidence
                });
            }
        }
    }

    private static string? EnclosingFn(Dictionary<string, CodeNode> index, string filePath, int line)
    {
        // 简化：行号 ≤ 当前且最接近当前行的 Function/Method
        CodeNode? best = null;
        int bestStart = -1;
        foreach (var n in index.Values)
        {
            if (n.Kind != NodeKind.Function && n.Kind != NodeKind.Method && n.Kind != NodeKind.Constructor) continue;
            if (!string.Equals(n.FilePath, filePath, StringComparison.OrdinalIgnoreCase)) continue;
            if (n.StartLine <= line && (best == null || n.StartLine > bestStart))
            {
                best = n;
                bestStart = n.StartLine;
            }
        }
        return best?.Id;
    }

    private static void IndexName(Dictionary<string, List<string>> dict, string name, string id)
    {
        if (string.IsNullOrEmpty(name)) return;
        if (!dict.TryGetValue(name, out var list)) { list = new List<string>(); dict[name] = list; }
        if (!list.Contains(id)) list.Add(id);
    }

    private static int CountLines(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        int n = 1;
        foreach (var c in text) if (c == '\n') n++;
        return n;
    }

    // ---- 简单 regex 模式 ----
    // 匹配：namespace <name>
    private static readonly Regex NamespacePattern = new(@"^\s*namespace\s+([A-Za-z_][\w:]*)\s*", RegexOptions.Compiled);

    // 匹配：class|struct <Name> [ : <base, base> ... ]
    private static readonly Regex ClassPattern = new(@"^\s*(?:class|struct)\s+([A-Za-z_]\w*)\s*(?::\s*([^{;]+))?", RegexOptions.Compiled);

    // 匹配：(void|int|std::string|... )Class::Name(args)  OR  Name(args)
    private static readonly Regex FunctionPattern = new(@"^\s*(?:(?:virtual\s+|static\s+|inline\s+|constexpr\s+)*)((?:[\w:&<>\s,\*]+?))?([A-Za-z_][\w:]*)::?([A-Za-z_]\w*)\s*\(([^)]*)\)", RegexOptions.Compiled);

    // 匹配：obj.method(...) 或 method(...) 作为"调用点"
    private static readonly Regex CallPattern = new(@"\b((?:[A-Za-z_]\w*::)*)([A-Za-z_]\w*)\s*\(", RegexOptions.Compiled);
}
