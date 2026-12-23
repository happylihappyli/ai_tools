using System.Collections.Generic;
using AIDe.Model;

namespace AIDe.Language;

/// <summary>
/// AIDe 三层"确定性"标签（plan §21）。
/// FACT:        静态分析能直接证明的事实
/// INFERENCE:   静态分析 + 启发式推断（confidence &lt; High）
/// UNKNOWN:     当前无法确认；不伪造
/// </summary>
public enum Confidence
{
    High,
    Medium,
    Low,
    Unknown
}

/// <summary>
/// 语言无关的边：所有 ILanguageAnalyzer 都用它返回结果。
/// 关键：来源 / 证据 metadata 必须记录，否则下游无法区分 Fact vs 推断。
/// </summary>
public sealed class RawEdge
{
    public required EdgeKind Kind { get; init; }
    public required string FromNodeId { get; init; }
    public required string ToNodeId { get; init; }
    public Confidence Confidence { get; init; } = Confidence.High;
    public string Evidence { get; init; } = "static";
    public SourceLocation Location { get; init; } = SourceLocation.Unknown();
}

/// <summary>
/// 单语言分析结果：节点 + 边 + 源文本索引 + 语言标签。
/// 由 ILanguageAnalyzer 直接填充并返回。
/// </summary>
public sealed class LanguageAnalysisResult
{
    public required LanguageKind Language { get; init; }
    public required IEnumerable<CodeNode> Nodes { get; init; }
    public required IEnumerable<RawEdge> Edges { get; init; }
    /// <summary>本 analyzer 读到的源文本，供 ContextBuilder 后续取片段。</summary>
    public IEnumerable<SourceFileText> SourceFiles { get; init; } = System.Array.Empty<SourceFileText>();
    /// <summary>v0.3 M2-4: analyzer-level metrics 增量（例如 CSharpAnalyzer 的 UnknownCalls）。
    /// 由 CentralScanner 合并到全局 metrics。</summary>
    public Dictionary<string, int>? Metrics { get; init; }
}

/// <summary>单文件源文本（文件路径 + 全文）。</summary>
public sealed record SourceFileText(string FilePath, string Text);

/// <summary>
/// 分析上下文：传入 ILanguageAnalyzer 的输入。
/// ProjectInfo 已经由 LanguageDetector + ProjectScanner 准备好。
/// </summary>
public sealed class LanguageAnalysisContext
{
    /// <summary>本 analyzer 负责的文件列表（已经按语言过滤过）。</summary>
    public required IReadOnlyList<string> Files { get; init; }

    /// <summary>整个项目的根。</summary>
    public string ProjectRoot { get; init; } = string.Empty;

    /// <summary>项目根节点（共享，必要时 clone）。</summary>
    public CodeNode? ProjectNode { get; init; }
}
