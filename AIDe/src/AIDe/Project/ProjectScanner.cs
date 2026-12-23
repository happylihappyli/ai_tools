using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AIDe.Analysis;
using AIDe.Language;
using AIDe.Model;
using AIDe.Project;

namespace AIDe.Project;

/// <summary>
/// 顶层统一 Scanner（v0.2）：
///   1) 解析输入 path → ProjectInfo（按目录/文件/扩展名 split）
///   2) 按语言分发到对应 ILanguageAnalyzer
///   3) 合并所有 analyzer 的结果到一张 CodeGraph
///
/// 此处不再依赖具体语言的语法，所有 AIDe Graph/Module/Impact/Context 接收最终 CodeGraph。
/// </summary>
public sealed class CentralScanner
{
    private readonly LanguageAnalyzerRegistry _registry;

    public CentralScanner(LanguageAnalyzerRegistry? registry = null)
    {
        _registry = registry ?? LanguageAnalyzerRegistry.CreateDefault();
    }

    public sealed record ScanOutput(
        AnalysisResult Analysis,
        ProjectInfo Info,
        List<SourceFileText> SourceFiles);

    /// <summary>
    /// 主入口：扫一个路径（目录 | .csproj | .sln | 单个 .cpp/.gd/.cs 任意源文件）。
    /// </summary>
    public async Task<ScanOutput> ScanAsync(string inputPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(inputPath))
            throw new ArgumentException("path is required.", nameof(inputPath));

        // 1) ProjectInfo
        var info = BuildProjectInfo(inputPath);
        var root = info.Root;

        // 2) 按语言分桶
        var perLanguage = LanguageDetector.Discover(root);

        // 兼容 v0.1：单个 .csproj / .sln 当作 C# 入口
        if (info.Languages.Count == 0)
        {
            // fallback：treat as single file
            var singleLang = LanguageDetector.PrimaryOrUnknown(inputPath);
            if (singleLang != LanguageKind.Unknown)
            {
                info.Languages.Add(singleLang);
                perLanguage[singleLang] = new List<string> { Path.GetFullPath(inputPath) };
                info.FilesPerLanguage[singleLang.ToString()] = 1;
                info.TotalFiles = 1;
                root = Path.GetDirectoryName(inputPath) ?? "";
                info.Root = root;
            }
            else
            {
                throw new InvalidOperationException("No analyzable source files found in: " + inputPath);
            }
        }

        // 3) 调用各 analyzer 并合并
        var graph = new CodeGraph { ProjectRoot = root };
        var allSources = new List<SourceFileText>();
        // M2-4: 收集 analyzer-level metrics（不覆盖 graph-level 同名 key）
        var analyzerMetrics = new Dictionary<string, int>(System.StringComparer.OrdinalIgnoreCase);

        foreach (var kv in perLanguage)
        {
            var lang = kv.Key;
            var files = kv.Value;
            var analyzer = _registry.Get(lang);
            if (analyzer == null) continue;

            // 排除某些辅助目录（如 obj / bin）
            files = files.Where(f => !IsExcluded(f, root)).ToList();
            if (files.Count == 0) continue;

            var ctx = new LanguageAnalysisContext
            {
                Files = files,
                ProjectRoot = root,
                ProjectNode = null
            };
            var langResult = await analyzer.AnalyzeAsync(ctx, ct).ConfigureAwait(false);

            // 收集 Node + Edge（含 confidence / language）
            foreach (var n in langResult.Nodes)
                graph.TryAddNode(n);
            foreach (var e in langResult.Edges)
            {
                if (string.IsNullOrEmpty(e.FromNodeId) || string.IsNullOrEmpty(e.ToNodeId)) continue;
                if (graph.FindNode(e.FromNodeId) == null) continue;
                AddRawEdgeAsCodeEdge(graph, e, lang.ToString());
            }

            allSources.AddRange(langResult.SourceFiles);

            // M2-4: 收集 analyzer-level metrics 增量
            if (langResult.Metrics != null)
            {
                foreach (var mkv in langResult.Metrics)
                {
                    if (!analyzerMetrics.ContainsKey(mkv.Key))
                        analyzerMetrics[mkv.Key] = mkv.Value;
                }
            }
        }

        // 4) Metrics + Modules
        var metrics = Metrics.Count(graph);
        // M2-4: 合并 analyzer 增量 metrics（不覆盖 graph-level）
        foreach (var mkv in analyzerMetrics)
            if (!metrics.ContainsKey(mkv.Key))
                metrics[mkv.Key] = mkv.Value;

        var modules = new ModuleDetector().Detect(graph);

        var result = new AnalysisResult
        {
            Graph = graph,
            Modules = modules,
            Metrics = metrics,
            ProjectRoot = root
        };

        return new ScanOutput(result, info, allSources);
    }

    private static void AddRawEdgeAsCodeEdge(CodeGraph graph, RawEdge e, string language)
    {
        // RawEdge → CodeEdge
        var id = IdFactory.Compute("Edge", e.Kind.ToString(), e.FromNodeId, e.ToNodeId,
            e.Location.FilePath, e.Location.StartLine.ToString(), e.Location.StartColumn.ToString(),
            e.Confidence.ToString(), e.Evidence);
        graph.TryAddEdge(new CodeEdge
        {
            Id = id,
            FromNodeId = e.FromNodeId,
            ToNodeId = e.ToNodeId,
            Kind = e.Kind,
            Location = e.Location,
            Confidence = Map(e.Confidence),
            Evidence = e.Evidence,
            Language = language
        });
    }

    private static EdgeConfidence Map(Confidence c) => c switch
    {
        Confidence.High => EdgeConfidence.High,
        Confidence.Medium => EdgeConfidence.Medium,
        Confidence.Low => EdgeConfidence.Low,
        _ => EdgeConfidence.Unknown
    };

    private static ProjectInfo BuildProjectInfo(string inputPath)
    {
        var info = new ProjectInfo();
        if (File.Exists(inputPath))
        {
            info.Root = Path.GetDirectoryName(Path.GetFullPath(inputPath)) ?? inputPath;
            var lang = LanguageDetector.PrimaryOrUnknown(inputPath);
            info.Languages.Add(lang);
            info.FilesPerLanguage[lang.ToString()] = 1;
            info.TotalFiles = 1;
        }
        else
        {
            info.Root = Path.GetFullPath(inputPath);
            var groups = LanguageDetector.Discover(inputPath);
            info.Languages.AddRange(groups.Keys);
            foreach (var kv in groups)
                info.FilesPerLanguage[kv.Key.ToString()] = kv.Value.Count;
            info.TotalFiles = groups.Values.Sum(v => v.Count);
        }
        return info;
    }

    private static bool IsExcluded(string filePath, string root)
    {
        if (string.IsNullOrEmpty(filePath) || string.IsNullOrEmpty(root)) return true;
        var rel = filePath.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            ? filePath.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar)
            : filePath;
        var first = rel.Split(Path.DirectorySeparatorChar).FirstOrDefault() ?? "";
        return first.Equals("obj", StringComparison.OrdinalIgnoreCase)
            || first.Equals("bin", StringComparison.OrdinalIgnoreCase)
            || first.Equals(".git", StringComparison.OrdinalIgnoreCase)
            || first.Equals(".aide", StringComparison.OrdinalIgnoreCase)
            || first.Equals(".vs", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>通用 metrics 工具。</summary>
public static class Metrics
{
    public static Dictionary<string, int> Count(CodeGraph g)
    {
        var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        d["Files"] = g.Nodes.Count(n => n.Kind == NodeKind.File);
        d["Classes"] = g.Nodes.Count(n => n.Kind == NodeKind.Class);
        d["Interfaces"] = g.Nodes.Count(n => n.Kind == NodeKind.Interface);
        d["Structs"] = g.Nodes.Count(n => n.Kind == NodeKind.Struct);
        d["Enums"] = g.Nodes.Count(n => n.Kind == NodeKind.Enum);
        d["Methods"] = g.Nodes.Count(n => n.Kind == NodeKind.Method);
        d["Constructors"] = g.Nodes.Count(n => n.Kind == NodeKind.Constructor);
        d["Functions"] = g.Nodes.Count(n => n.Kind == NodeKind.Function);
        d["Properties"] = g.Nodes.Count(n => n.Kind == NodeKind.Property);
        d["Fields"] = g.Nodes.Count(n => n.Kind == NodeKind.Field);
        d["Parameters"] = g.Nodes.Count(n => n.Kind == NodeKind.Parameter);
        d["Tests"] = g.Nodes.Count(n => n.Kind == NodeKind.Test);
        d["Nodes"] = g.Nodes.Count;
        d["Edges"] = g.Edges.Count;
        d["Edges.Call"] = g.Edges.Count(e => e.Kind == EdgeKind.Calls);
        d["Edges.Read"] = g.Edges.Count(e => e.Kind == EdgeKind.Reads);
        d["Edges.Write"] = g.Edges.Count(e => e.Kind == EdgeKind.Writes);
        d["Edges.Create"] = g.Edges.Count(e => e.Kind == EdgeKind.Creates);
        d["Edges.DependsOn"] = g.Edges.Count(e => e.Kind == EdgeKind.DependsOn);
        d["Edges.Inherit"] = g.Edges.Count(e => e.Kind == EdgeKind.Inherits);
        d["Edges.Implement"] = g.Edges.Count(e => e.Kind == EdgeKind.Implements);
        d["Edges.LowConfidence"] = g.Edges.Count(e => e.Confidence == EdgeConfidence.Low);
        d["Edges.Unknown"] = g.Edges.Count(e => e.Confidence == EdgeConfidence.Unknown);
        // UnknownCalls 由 CSharpAnalyzer 直接 emit 到 analyzerMetrics（不覆盖 graph-level）
        return d;
    }
}
