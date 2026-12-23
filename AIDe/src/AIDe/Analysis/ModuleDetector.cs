using System;
using System.Collections.Generic;
using System.Linq;
using AIDe.Model;

namespace AIDe.Analysis;

/// <summary>
/// 模块检测：第一版贪心合并（基于 namespace + 目录 + 调用密度）。
/// 不做"一个文件 = 一个模块"也不做"一个 namespace = 一个模块"。
/// 必须输出"为什么属于同一模块"的 evidence。
/// </summary>
public sealed class ModuleDetector
{
    public List<DetectedModule> Detect(CodeGraph graph)
    {
        // 1. 初始模块：每个 Type（含 interface/struct/enum）一个"种子"
        var typeNodes = graph.Nodes
            .Where(n => n.Kind == NodeKind.Class
                || n.Kind == NodeKind.Interface
                || n.Kind == NodeKind.Struct
                || n.Kind == NodeKind.Enum)
            .ToList();

        var modules = typeNodes
            .Select(t => new DetectedModule
            {
                Id = IdFactory.Compute("Module", t.FullName, t.FilePath),
                Name = DeriveName(t),
                Source = "graph:seed",
                MemberIds = new List<string> { t.Id },
                Ns = DeriveNamespace(t),
                Dir = DeriveDirectory(t.FilePath),
                Evidence = new List<string>
                {
                    $"namespace-bucket={DeriveNamespace(t)}",
                    $"directory-bucket={DeriveDirectory(t.FilePath)}",
                    $"seed-from={t.FullName}"
                }
            })
            .ToList();

        // 2. 合并：相同 namespace + 相同目录的 module 互相同步
        var groups = modules
            .GroupBy(m => (Ns: m.Ns, Dir: m.Dir))
            .ToList();
        var result = new List<DetectedModule>();
        foreach (var g in groups)
        {
            if (g.Count() == 1)
            {
                result.Add(g.First());
                continue;
            }
            var merged = new DetectedModule
            {
                Id = IdFactory.Compute("Module", "merge", g.Key.Ns, g.Key.Dir),
                Name = g.First().Name.Split('.')[0],
                Source = "merge:ns+dir",
                MemberIds = g.SelectMany(m => m.MemberIds).Distinct().ToList(),
                Ns = g.Key.Ns,
                Dir = g.Key.Dir,
                Evidence = new List<string>
                {
                    $"namespace-bucket={g.Key.Ns}",
                    $"directory-bucket={g.Key.Dir}",
                    $"merged-by-shared-namespace-and-directory (members={g.Count()})"
                }
            };
            result.Add(merged);
        }

        // 3. 用调用密度再合并：内部边占比 > 0.6 且新增耦合小
        for (int i = 0; i < result.Count; i++)
        {
            for (int j = i + 1; j < result.Count; j++)
            {
                var a = result[i];
                var b = result[j];
                int internalEdges = CountInternalEdges(graph, a, b);
                int externalEdges = CountExternalEdges(graph, a);
                int total = internalEdges + externalEdges;
                double cohesion = total == 0 ? 0 : (double)internalEdges / total;
                if (cohesion > 0.6 && internalEdges > 5)
                {
                    a.MemberIds.AddRange(b.MemberIds);
                    a.Source = "merge:cohesion";
                    a.Evidence.Add($"merged-by-high-internal-density (cohesion={cohesion:F2})");
                    a.Evidence.Add($"absorbed-cohesion-candidate={b.Name}");
                    result.RemoveAt(j);
                    j--;
                    a.Cohesion = cohesion;
                }
            }
        }

        // 4. M3-1 防御性合并：单成员 module（典型 nested type noise）若与兄弟 module 同 namespace，
        //    强制并入兄弟。修复 v0.2 报告的 GraphControl.ViewMode / ValidationReport / Judgment /
        //    TestResult 等 noise module（这些是 nested class/struct/enum 单独成 module）。
        var singleMemberNoise = result
            .Where(m => m.MemberIds.Count == 1)
            .ToList();
        foreach (var noise in singleMemberNoise)
        {
            if (string.IsNullOrEmpty(noise.Ns)) continue;
            // 找一个有 ≥2 个 member 且 ns 相同的兄弟
            var sibling = result.FirstOrDefault(m =>
                m != noise
                && m.MemberIds.Count >= 2
                && string.Equals(m.Ns, noise.Ns, StringComparison.Ordinal));
            if (sibling != null)
            {
                sibling.MemberIds.AddRange(noise.MemberIds);
                sibling.Evidence.Add($"absorbed-single-member-noise={noise.Name}");
                result.Remove(noise);
            }
        }

        // 5. 计算最终 cohesion & coupling
        foreach (var m in result)
        {
            int internalE = CountInternalEdges(graph, m, m);
            int externalE = CountExternalEdges(graph, m);
            int total = internalE + externalE;
            m.Cohesion = total == 0 ? 0 : (double)internalE / total;
            m.CouplingOut = externalE;
            if (m.Evidence.Count == 0)
                m.Evidence.Add("no-internal-or-external-edges");
        }

        return result;
    }

    private static int CountInternalEdges(CodeGraph g, DetectedModule a, DetectedModule b)
    {
        int c = 0;
        var setA = new HashSet<string>(a.MemberIds, StringComparer.Ordinal);
        var setB = new HashSet<string>(b.MemberIds, StringComparer.Ordinal);
        foreach (var e in g.Edges)
        {
            if (e.ToNodeId == null) continue;
            bool inA = setA.Contains(e.FromNodeId);
            bool inB = setB.Contains(e.ToNodeId);
            if (inA && inB) c++;
        }
        return c;
    }

    private static int CountExternalEdges(CodeGraph g, DetectedModule m)
    {
        var setM = new HashSet<string>(m.MemberIds, StringComparer.Ordinal);
        int c = 0;
        foreach (var e in g.Edges)
        {
            if (e.ToNodeId == null) continue;
            if (setM.Contains(e.FromNodeId) && !setM.Contains(e.ToNodeId))
            {
                var toNode = g.FindNode(e.ToNodeId!);
                if (toNode?.Kind == NodeKind.Class || toNode?.Kind == NodeKind.Interface
                    || toNode?.Kind == NodeKind.Struct)
                {
                    if (!m.MemberIds.Contains(toNode.Id)) c++;
                }
            }
        }
        return c;
    }

    private static string DeriveNamespace(CodeNode typeNode)
    {
        var idx = typeNode.FullName.LastIndexOf('.');
        return idx < 0 ? "(global)" : typeNode.FullName.Substring(0, idx);
    }

    private static string DeriveDirectory(string filePath)
    {
        if (string.IsNullOrEmpty(filePath)) return "(none)";
        var dir = System.IO.Path.GetDirectoryName(filePath) ?? "";
        return string.IsNullOrEmpty(dir) ? "(none)" : dir;
    }

    private static string DeriveName(CodeNode typeNode)
    {
        var ns = DeriveNamespace(typeNode);
        var lastNs = ns == "(global)" ? "" : ns.Split('.').Last();
        return string.IsNullOrEmpty(lastNs) ? typeNode.Name : $"{lastNs}.{typeNode.Name}";
    }
}
