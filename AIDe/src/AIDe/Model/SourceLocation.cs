using System;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace AIDe.Model;

/// <summary>
/// 源码位置。表示一个文件 + 行号范围。
/// 用于在生成的 Markdown 里告诉 AI "事实来源" 的精确位置。
/// 所有行号是 1-based；0 表示未知。
/// </summary>
public sealed record SourceLocation(
    string FilePath,
    int StartLine,
    int StartColumn,
    int EndLine,
    int EndColumn)
{
    /// <summary>构造一个 Unknown 位置；用于 Roslyn 拿不到 Location 的情况。</summary>
    public static SourceLocation Unknown(string? filePath = null) =>
        new(filePath ?? string.Empty, 0, 0, 0, 0);

    public bool IsKnown => !string.IsNullOrEmpty(FilePath) && StartLine > 0;

    /// <summary>从 Roslyn SyntaxTree 的 TextSpan 推出 1-based 行号位置。</summary>
    public static SourceLocation FromTree(SyntaxTree tree, TextSpan span)
    {
        var loc = tree.GetLineSpan(span);
        var start = loc.StartLinePosition;
        var end = loc.EndLinePosition;
        return new SourceLocation(
            tree.FilePath,
            start.Line + 1,
            start.Character + 1,
            end.Line + 1,
            end.Character + 1);
    }

    public override string ToString()
        => IsKnown
            ? $"{FilePath}:{StartLine},{StartColumn}-{EndLine},{EndColumn}"
            : "Unknown";
}
