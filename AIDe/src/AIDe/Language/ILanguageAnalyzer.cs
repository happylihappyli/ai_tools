using System.Threading;
using System.Threading.Tasks;

namespace AIDe.Language;

/// <summary>
/// 语言适配器：所有 Analyzer 必须实现这个接口才能被 AIDe 调度。
/// plan §4 锁定签名；具体 C++ / GDScript / C# Adapter 都按这个接口实现。
/// 实现方负责把"语言相关"事实装进 AnalysisResult，再汇总到统一 CodeGraph。
/// </summary>
public interface ILanguageAnalyzer
{
    /// <summary>此 analyzer 负责的语言标签。</summary>
    LanguageKind Language { get; }

    /// <summary>是否接受某个文件（按扩展名或内容）。</summary>
    bool CanAnalyze(string filePath);

    /// <summary>把分配给此 analyzer 的源文件分析成 nodes + edges（语言无关）。</summary>
    Task<LanguageAnalysisResult> AnalyzeAsync(
        LanguageAnalysisContext context,
        CancellationToken cancellationToken = default);
}
