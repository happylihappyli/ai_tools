using System;

namespace AIDe.Model;

/// <summary>
/// AIDe 第一版支持的边类型。严格按 plan.md 第五节列表。
/// "如果无法确定关系就不要猜，宁可 Unknown 也不生成错误关系"。
/// </summary>
public enum EdgeKind
{
    Calls,
    Reads,
    Writes,
    Creates,
    Returns,
    DependsOn,
    Inherits,
    Implements,
    Unknown
}

/// <summary>
/// AIDe 三层确定性标签（plan §21-22 / v0.2 §22）。
/// High:   拿到完整符号 / 类型完全等同
/// Medium: 部分解析（继承 / 接口 / 单声明源）
/// Low:    兜底匹配（按名同名匹配）
/// Unknown: 完全无法确认
/// </summary>
public enum EdgeConfidence
{
    High,
    Medium,
    Low,
    Unknown
}

/// <summary>
/// 有向边。所有 From/To 都用 CodeNode.Id 引用；缺一段时保持 null 而不是抛异常。
/// </summary>
public sealed class CodeEdge
{
    /// <summary>稳定 ID。基于 (Kind, From, To, location, confidence, evidence) 哈希生成。</summary>
    public required string Id { get; init; }

    public required string FromNodeId { get; init; }
    public string? ToNodeId { get; set; }
    public required EdgeKind Kind { get; init; }

    /// <summary>边诞生所在的源码位置。</summary>
    public SourceLocation Location { get; set; } = SourceLocation.Unknown();

    /// <summary>确定性（v0.2 §22 强制使用）。</summary>
    public EdgeConfidence Confidence { get; set; } = EdgeConfidence.Unknown;

    /// <summary>证据来源标签（如 "symbol-resolved" / "name-match" / "extends-decl" / "syntactic-name-match"）。</summary>
    public string Evidence { get; set; } = "unknown";

    /// <summary>边来自哪个语言（用于上下文显示 / 调试）。</summary>
    public string? Language { get; set; }

    public override string ToString() => $"{FromNodeId} -[{Kind}]({Confidence}/{Evidence})-> {ToNodeId ?? "?"}";
}
