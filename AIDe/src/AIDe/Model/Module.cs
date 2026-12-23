using System.Collections.Generic;

namespace AIDe.Model;

/// <summary>
/// 自动检测出来的模块。
/// 注意：模块是 "Detected"，不是 "AbsoluteTruth"（plan.md 第十三节）。
/// members / evidence 都开放给后续人工编辑。
/// </summary>
public sealed class DetectedModule
{
    public required string Id { get; init; }
    public required string Name { get; set; }

    /// <summary>成员节点 Id（Type / Method 级别）。</summary>
    public List<string> MemberIds { get; init; } = new();

    /// <summary>来源：图聚类 / 命名空间 / 目录等。多源时合并为一条字符串。</summary>
    public string Source { get; set; } = "auto";

    /// <summary>凝聚度 = 模块内部边 / 模块全部边。范围 0..1。</summary>
    public double Cohesion { get; set; }

    /// <summary>耦合度 = 跨模块出边数。原始计数。</summary>
    public int CouplingOut { get; set; }

    /// <summary>为什么这些节点属于同一模块。可读、可追溯。</summary>
    public List<string> Evidence { get; init; } = new();

    /// <summary>v0.3 M4-6: 模块所属 namespace（不依赖 evidence 解析）。</summary>
    public string Ns { get; set; } = "";

    /// <summary>v0.3 M4-6: 模块所属 directory（不依赖 evidence 解析）。</summary>
    public string Dir { get; set; } = "";
}

/// <summary>一份完整分析结果：图 + 模块 + 节点/边视图。</summary>
public sealed class AnalysisResult
{
    public required CodeGraph Graph { get; init; }
    public List<DetectedModule> Modules { get; init; } = new();

    /// <summary>基本统计：File/Class/Interface/Method/Test 等计数。</summary>
    public Dictionary<string, int> Metrics { get; init; } = new();

    /// <summary>被分析项目的根路径（绝对）。</summary>
    public string ProjectRoot { get; init; } = string.Empty;
}
