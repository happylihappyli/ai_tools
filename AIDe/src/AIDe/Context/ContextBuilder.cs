using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AIDe.Analysis;
using AIDe.Language;
using AIDe.Model;

namespace AIDe.Context;

/// <summary>
/// Context Builder (v0.2)：语言无关，使用统一的 CodeGraph + 来自任何 LanguageAnalysisResult 的源文本。
/// 严格的优先级（plan §17）：
///   target method/class → enclosing type → direct callers/callees → related types → tests → radius
/// 配套证据标签 [STATIC][SOURCE][TEST]，让 AI 区分 Fact vs 推断（plan §18 / §21）。
/// 注意：v0.2 的边带 Confidence；Context 里把 Low/Unknown 显式标出，AI 可以重点对照。
/// </summary>
public sealed class ContextBuilder
{
    private readonly AnalysisResult _result;
    private readonly IReadOnlyList<SourceFileText> _sourceFiles;

    public ContextBuilder(AnalysisResult result, IReadOnlyList<SourceFileText> sourceFiles)
    {
        _result = result;
        _sourceFiles = sourceFiles;
    }

    public string BuildMarkdown(CodeNode target, int radius)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# AIDe Analysis Context");
        sb.AppendLine();
        sb.AppendLine("## Target");
        sb.AppendLine();
        sb.AppendLine($"`{target.Kind}` `{target.Name}`");
        sb.AppendLine();
        sb.AppendLine($"FullName: `{target.FullName}`");
        sb.AppendLine();

        sb.AppendLine("## Source Location");
        sb.AppendLine();
        if (!string.IsNullOrEmpty(target.FilePath) && target.StartLine > 0)
            sb.AppendLine($"`{target.FilePath}` L{target.StartLine}-{target.EndLine}");
        else
            sb.AppendLine("Unknown");
        sb.AppendLine();

        sb.AppendLine("## Responsibility (Static Evidence Only)");
        sb.AppendLine();
        sb.AppendLine("- Kind: " + target.Kind);
        sb.AppendLine("- File: " + (string.IsNullOrEmpty(target.FilePath) ? "Unknown" : target.FilePath));
        if (target.StartLine > 0)
            sb.AppendLine($"- Range: L{target.StartLine}..L{target.EndLine}");
        if (!string.IsNullOrEmpty(target.Signature))
            sb.AppendLine("- Signature: `" + target.Signature + "`");
        sb.AppendLine();

        sb.AppendLine("## Inputs");
        sb.AppendLine();
        AppendInputs(sb, target);
        sb.AppendLine();

        sb.AppendLine("## Outputs");
        sb.AppendLine();
        AppendOutputs(sb, target);
        sb.AppendLine();

        var imp = new ImpactAnalyzer().Analyze(_result.Graph, target, radius);
        sb.AppendLine("## Upstream");
        sb.AppendLine();
        AppendImpact(sb, imp.UpstreamPaths, "Upstream (callers)");
        sb.AppendLine();

        sb.AppendLine("## Downstream");
        sb.AppendLine();
        AppendImpact(sb, imp.DownstreamPaths, "Downstream (callees)");
        sb.AppendLine();

        AppendEdgeSection(sb, target, EdgeKind.Reads, "Reads");
        AppendEdgeSection(sb, target, EdgeKind.Writes, "Writes");
        AppendEdgeSection(sb, target, EdgeKind.Calls, "Calls");
        AppendIncomingEdgeSection(sb, target, EdgeKind.Calls, "CalledBy");

        sb.AppendLine("## Related Tests");
        sb.AppendLine();
        AppendRelatedTests(sb, target);
        sb.AppendLine();

        var module = _result.Modules.FirstOrDefault(m => m.MemberIds.Contains(target.Id));
        sb.AppendLine("## Module");
        sb.AppendLine();
        sb.AppendLine(module != null
            ? $"Detected: `{module.Name}` (cohesion={module.Cohesion:F2}, coupling={module.CouplingOut})"
            : "Unknown");
        sb.AppendLine();

        sb.AppendLine("## Impact Radius");
        sb.AppendLine();
        sb.AppendLine(radius.ToString());
        sb.AppendLine();

        sb.AppendLine("## Relevant Source");
        sb.AppendLine();
        AppendRelevantSource(sb, target);
        sb.AppendLine();

        return sb.ToString();
    }

    private void AppendInputs(StringBuilder sb, CodeNode target)
    {
        if (target.Kind != NodeKind.Method && target.Kind != NodeKind.Constructor)
        {
            sb.AppendLine("(Not applicable for this node kind)");
            return;
        }
        var pars = _result.Graph.Nodes.Where(n => n.ParentId == target.Id && n.Kind == NodeKind.Parameter).ToList();
        if (pars.Count == 0)
        {
            sb.AppendLine("- (No parameters detected)");
            return;
        }
        foreach (var p in pars)
        {
            var ty = p.Metadata.TryGetValue("ParameterType", out var t) ? t : "Unknown";
            sb.AppendLine($"- `{ty}` `{p.Name}`");
        }
    }

    private void AppendOutputs(StringBuilder sb, CodeNode target)
    {
        if (target.Kind != NodeKind.Method && target.Kind != NodeKind.Constructor)
        {
            sb.AppendLine("(Not applicable for this node kind)");
            return;
        }
        if (target.Metadata != null && target.Metadata.TryGetValue("ReturnType", out var rt))
        {
            sb.AppendLine("- Return type: `" + rt + "`");
            return;
        }
        if (target.Signature != null && target.Signature.Contains(" : "))
        {
            var sig = target.Signature;
            var idx = sig.LastIndexOf(" : ", StringComparison.Ordinal);
            sb.AppendLine("- Return type: `" + sig.Substring(idx + 3) + "`");
            return;
        }
        sb.AppendLine("- Unknown");
    }

    private static void AppendImpact(StringBuilder sb, List<List<string>> paths, string title)
    {
        if (paths.Count == 0)
        {
            sb.AppendLine("(No recorded relationships)");
            return;
        }
        foreach (var path in paths.Take(50))
        {
            var labels = path.Select(id => id.Substring(0, Math.Min(7, id.Length))).ToList();
            sb.AppendLine("- " + string.Join(" → ", labels));
        }
    }

    private void AppendEdgeSection(StringBuilder sb, CodeNode target, EdgeKind kind, string title)
    {
        sb.AppendLine($"## {title}");
        sb.AppendLine();
        var edges = _result.Graph.EdgesFrom(target.Id).Where(e => e.Kind == kind).ToList();
        if (edges.Count == 0)
        {
            sb.AppendLine("(No recorded relationships)");
        }
        else
        {
            foreach (var e in edges)
            {
                if (e.ToNodeId == null) continue;
                var to = _result.Graph.FindNode(e.ToNodeId);
                if (to == null) continue;
                sb.AppendLine($"[STATIC] {kind.ToString().ToUpperInvariant()}: `{target.Name}` → `{to.Name}` (conf={e.Confidence}, evidence={e.Evidence})");
            }
        }
        sb.AppendLine();
    }

    private void AppendIncomingEdgeSection(StringBuilder sb, CodeNode target, EdgeKind kind, string title)
    {
        sb.AppendLine($"## {title}");
        sb.AppendLine();
        var edges = _result.Graph.EdgesTo(target.Id).Where(e => e.Kind == kind).ToList();
        if (edges.Count == 0)
        {
            sb.AppendLine("(No recorded relationships)");
        }
        else
        {
            foreach (var e in edges)
            {
                var from = _result.Graph.FindNode(e.FromNodeId);
                if (from == null) continue;
                sb.AppendLine($"[STATIC] {kind.ToString().ToUpperInvariant()}: `{from.Name}` → `{target.Name}` (conf={e.Confidence}, evidence={e.Evidence})");
            }
        }
        sb.AppendLine();
    }

    private void AppendRelatedTests(StringBuilder sb, CodeNode target)
    {
        var related = _result.Graph.Nodes
            .Where(n => n.Kind == NodeKind.Test)
            .Where(n =>
            {
                if (n.Metadata.TryGetValue("TestTarget", out var t))
                    return string.Equals(t, target.Name, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(t, target.FullName, StringComparison.Ordinal);
                return false;
            })
            .Take(20)
            .ToList();
        if (related.Count == 0)
        {
            sb.AppendLine("(Unknown)");
            return;
        }
        foreach (var t in related)
            sb.AppendLine($"[TEST] `{t.FullName}` @ `{t.FilePath}` L{t.StartLine}-{t.EndLine}");
    }

    private void AppendRelevantSource(StringBuilder sb, CodeNode target)
    {
        var snippet = ExtractSnippet(target);
        if (!string.IsNullOrEmpty(snippet))
        {
            sb.AppendLine($"[SOURCE] {target.FilePath}:L{target.StartLine}-L{target.EndLine} (lang={target.FilePath})");
            sb.AppendLine("```");
            sb.AppendLine(snippet);
            sb.AppendLine("```");
            sb.AppendLine();
        }
        else
        {
            sb.AppendLine("(No source slice available)");
        }
    }

    private string? ExtractSnippet(CodeNode node)
    {
        if (string.IsNullOrEmpty(node.FilePath) || node.StartLine <= 0) return null;
        var fileText = _sourceFiles.FirstOrDefault(t => string.Equals(t.FilePath, node.FilePath, StringComparison.OrdinalIgnoreCase))?.Text;
        if (fileText == null) return null;
        var lines = fileText.Replace("\r\n", "\n").Split('\n');
        if (node.StartLine > lines.Length) return null;
        int from = Math.Max(1, node.StartLine);
        int to = Math.Min(lines.Length, node.EndLine == 0 ? lines.Length : node.EndLine);
        if (to < from) to = from;
        var slice = lines[(from - 1)..to];
        return string.Join("\n", slice);
    }
}
