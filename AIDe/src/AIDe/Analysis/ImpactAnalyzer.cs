using System.Collections.Generic;
using System.Linq;
using AIDe.Model;

namespace AIDe.Analysis;

/// <summary>
/// 影响范围分析。
/// 关键区分：
///   - UPSTREAM：影响 "谁依赖 target" —— 一切可达的 callers
///   - DOWNSTREAM：target 影响 "谁" —— 一切可达的 callees
/// 路径必须保留，不能只给一个混合列表。
/// </summary>
public sealed class ImpactAnalyzer
{
    public sealed record ImpactResult(
        CodeNode? Target,
        int Radius,
        List<List<string>> UpstreamPaths,
        List<List<string>> DownstreamPaths);

    public ImpactResult Analyze(CodeGraph graph, CodeNode target, int radius)
    {
        if (radius <= 0) radius = 1;

        var up = new List<List<string>>();
        var down = new List<List<string>>();

        var adj = BuildCallAdj(graph);

        var visitedUp = new HashSet<string>(System.StringComparer.Ordinal);
        var visitedDown = new HashSet<string>(System.StringComparer.Ordinal);

        // UPSTREAM：反向走（caller -> target 方向）
        Dfs(target.Id, Reverse(adj), radius, 0, new List<string> { target.Id }, visitedUp, up);
        // DOWNSTREAM：正向走（target -> callee 方向）
        Dfs(target.Id, adj, radius, 0, new List<string> { target.Id }, visitedDown, down);

        return new ImpactResult(target, radius, up, down);
    }

    private static Dictionary<string, List<string>> BuildCallAdj(CodeGraph g)
    {
        var d = new Dictionary<string, List<string>>(System.StringComparer.Ordinal);
        foreach (var e in g.Edges)
        {
            if (e.Kind != EdgeKind.Calls) continue;
            if (e.ToNodeId == null) continue;
            if (!d.TryGetValue(e.FromNodeId, out var lst))
            {
                lst = new List<string>();
                d[e.FromNodeId] = lst;
            }
            lst.Add(e.ToNodeId);
        }
        return d;
    }

    private static Dictionary<string, List<string>> Reverse(Dictionary<string, List<string>> adj)
    {
        var r = new Dictionary<string, List<string>>(System.StringComparer.Ordinal);
        foreach (var kv in adj)
            foreach (var t in kv.Value)
            {
                if (!r.TryGetValue(t, out var lst))
                {
                    lst = new List<string>();
                    r[t] = lst;
                }
                lst.Add(kv.Key);
            }
        return r;
    }

    private static void Dfs(string from, Dictionary<string, List<string>> adj, int radius, int depth,
        List<string> path, HashSet<string> visited, List<List<string>> pathsOut)
    {
        visited.Add(from);
        if (depth >= radius)
        {
            pathsOut.Add(new List<string>(path));
            return;
        }
        if (!adj.TryGetValue(from, out var next) || next.Count == 0)
        {
            pathsOut.Add(new List<string>(path));
            return;
        }
        foreach (var n in next.Distinct(System.StringComparer.Ordinal))
        {
            path.Add(n);
            Dfs(n, adj, radius, depth + 1, path, visited, pathsOut);
            path.RemoveAt(path.Count - 1);
        }
    }
}
