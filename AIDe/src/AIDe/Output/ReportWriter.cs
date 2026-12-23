using System.Collections.Generic;
using System.Linq;
using AIDe.Model;

namespace AIDe.Output;

/// <summary>
/// 人类可读的 architecture.md（plan.md 第八节）。
/// 不放主观评价，只放客观统计。
/// </summary>
public static class ReportWriter
{
    public static string Architecture(AnalysisResult result)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("# AIDe Architecture");
        sb.AppendLine();
        sb.AppendLine("Static facts only. No subjective evaluation.");
        sb.AppendLine();

        sb.AppendLine("## Counts");
        sb.AppendLine();
        foreach (var (k, v) in result.Metrics.OrderBy(k => k.Key))
            sb.AppendLine($"- {k}: {v}");
        sb.AppendLine();

        var hubs = result.Graph.Nodes
            .Where(n => n.Kind == NodeKind.Method || n.Kind == NodeKind.Constructor)
            .Select(n => new
            {
                Node = n,
                CallsIn = result.Graph.EdgesTo(n.Id).Count(e => e.Kind == EdgeKind.Calls),
                CallsOut = result.Graph.EdgesFrom(n.Id).Count(e => e.Kind == EdgeKind.Calls)
            })
            .OrderByDescending(x => x.CallsIn + x.CallsOut)
            .Take(10)
            .ToList();
        sb.AppendLine("## Top Dependency Hubs");
        sb.AppendLine();
        int rank = 1;
        foreach (var h in hubs)
            sb.AppendLine($"{rank++}. `{h.Node.FullName}` (in={h.CallsIn}, out={h.CallsOut})");
        sb.AppendLine();

        sb.AppendLine("## Modules");
        sb.AppendLine();
        sb.AppendLine("Detected via graph+namespace+directory + cohesion.");
        sb.AppendLine();
        foreach (var m in result.Modules.OrderByDescending(x => x.MemberIds.Count).Take(40))
        {
            sb.AppendLine($"### Module `{m.Name}`");
            sb.AppendLine($"- cohesion={m.Cohesion:F2} coupling={m.CouplingOut} members={m.MemberIds.Count}");
            foreach (var ev in m.Evidence.Take(5))
                sb.AppendLine($"  - {ev}");
        }
        sb.AppendLine();

        return sb.ToString();
    }
}
