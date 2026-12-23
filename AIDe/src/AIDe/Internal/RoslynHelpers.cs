using Microsoft.CodeAnalysis;

namespace AIDe.Internal;

/// <summary>
/// Roslyn 拿行号的统一入口（plan.md 要求所有事实都能追溯到行号）。
/// 这里都是内联 1-based 转换，不依赖任何同名扩展避免命名冲突。
/// </summary>
internal static class RoslynHelpers
{
    public static int StartLine(SyntaxNode node)
        => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    public static int EndLine(SyntaxNode node)
        => node.GetLocation().GetLineSpan().EndLinePosition.Line + 1;
}
