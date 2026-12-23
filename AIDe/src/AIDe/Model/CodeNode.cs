using System;
using System.Collections.Generic;

namespace AIDe.Model;

/// <summary>
/// 代码图节点类型。
/// 第一版只支持 plan.md 第四节列出的 11 种 + 1 个 Project；留 Unknown 作兜底。
/// </summary>
public enum NodeKind
{
    Project,
    File,
    Namespace,
    Class,
    Interface,
    Struct,
    Enum,
    Method,
    Constructor,
    Property,
    Field,
    Parameter,
    Test,
    /// <summary>C++/GDScript 的自由函数（不在 class 内）。</summary>
    Function,
    Unknown
}

/// <summary>访问修饰符，仅用于 inspect/stats 显示，不参与边推断。</summary>
public enum AccessModifier
{
    Public,
    Internal,
    Protected,
    Private,
    Unknown
}

/// <summary>
/// AIDe 的最小分析单元。
/// 设计原则：
///   1) Id 必须稳定（同份代码连扫两次 Id 必须相同）—— 由 IdFactory 基于内容哈希给出
///   2) 必须能追到具体文件 + 行号
///   3) 不含 AI 推断语义；所有"含义"字段留到后续 Adapter 层
/// </summary>
public sealed class CodeNode
{
    /// <summary>稳定 ID。</summary>
    public required string Id { get; init; }

    public required NodeKind Kind { get; init; }
    public required string Name { get; init; }

    /// <summary>带命名空间的全名，例如 AIDe.Graph.CallGraphBuilder。</summary>
    public string FullName { get; init; } = string.Empty;

    public string FilePath { get; init; } = string.Empty;
    public int StartLine { get; init; }
    public int EndLine { get; init; }

    public string? ParentId { get; set; }

    /// <summary>签名（用于方法和构造函数）。例如 "Validate(Candidate):ValidationResult"。</summary>
    public string? Signature { get; init; }

    public AccessModifier Access { get; init; } = AccessModifier.Unknown;

    /// <summary>源片段哈希（用于增量分析预留）。v0.1 先记录，不做实际增量。</summary>
    public string? SourceHash { get; set; }

    /// <summary>节点额外元数据。Test 节点带 TestTarget；Parameter 节点带 ParameterType 等。</summary>
    public Dictionary<string, string> Metadata { get; init; } = new(StringComparer.Ordinal);

    public override string ToString() => $"{Kind}:{FullName}";
}
