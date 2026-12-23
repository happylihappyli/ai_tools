using System;
using System.Collections.Generic;
using System.Linq;
using AIDe.Model;

namespace AIDe.Output;

/// <summary>
/// v0.3 M5：JSON 输出粒度控制。
/// 让用户能暂时省略低价值边（Reads / Writes / DependsOn / Creates 等），
/// 显著减小 .aide/*.json 的体积。
///
/// 关键约定：
///   - metrics.json 始终记录真实数字（不被 CLI 标志影响），保证 baseline verify 不会失真
///   - 只有 graph.json / nodes.json / edges.json 受 --no-X 影响
///   - 默认全部保留；用户加 --no-X 才过滤
/// </summary>
public sealed class OutputFilter
{
    /// <summary>被排除的边类型。null 表示全部保留。</summary>
    public HashSet<EdgeKind>? ExcludedEdgeKinds { get; init; }

    /// <summary>默认不过滤。</summary>
    public static readonly OutputFilter Default = new();

    /// <summary>从 CLI 解析：读 a 数组里的 --no-X 标志。</summary>
    public static OutputFilter FromCliArgs(string[] args, int startIndex)
    {
        var excluded = new HashSet<EdgeKind>();
        for (int i = startIndex; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--no-call": excluded.Add(EdgeKind.Calls); break;
                case "--no-read": excluded.Add(EdgeKind.Reads); break;
                case "--no-write": excluded.Add(EdgeKind.Writes); break;
                case "--no-create": excluded.Add(EdgeKind.Creates); break;
                case "--no-deps": excluded.Add(EdgeKind.DependsOn); break;
                case "--no-inherit": excluded.Add(EdgeKind.Inherits); break;
                case "--no-implement": excluded.Add(EdgeKind.Implements); break;
                case "--no-unknown": excluded.Add(EdgeKind.Unknown); break;
            }
        }
        return excluded.Count == 0
            ? Default
            : new OutputFilter { ExcludedEdgeKinds = excluded };
    }

    /// <summary>过滤一份 CodeGraph，返回新的 CodeGraph（不修改原图）。
    /// 用于中央 write 之前对图做浅复制 + 边过滤。</summary>
    public CodeGraph? FilterGraph(CodeGraph src)
    {
        if (ExcludedEdgeKinds == null) return null; // 不过滤
        var dst = new CodeGraph
        {
            ProjectRoot = src.ProjectRoot,
            ScanTimeUtc = src.ScanTimeUtc,
            AideVersion = src.AideVersion
        };
        foreach (var n in src.Nodes) dst.TryAddNode(n);
        foreach (var e in src.Edges)
        {
            if (ExcludedEdgeKinds.Contains(e.Kind)) continue;
            dst.TryAddEdge(e);
        }
        return dst;
    }

    /// <summary>便捷：返回过滤后的边集合（不修改原图）。</summary>
    public IReadOnlyList<CodeEdge> FilterEdges(IEnumerable<CodeEdge> src)
    {
        if (ExcludedEdgeKinds == null) return src.ToList();
        return src.Where(e => !ExcludedEdgeKinds.Contains(e.Kind)).ToList();
    }
}
