using System;
using System.Collections.Generic;

namespace AIDe.Language;

/// <summary>
/// Analyzer 注册表：扫描时按文件路径分派给对应的语言 analyzer。
/// 默认注册 CSharp / Cpp / GDScript 三个 adapter；外部可以额外注册。
/// </summary>
public sealed class LanguageAnalyzerRegistry
{
    private readonly Dictionary<LanguageKind, ILanguageAnalyzer> _byLanguage = new();

    public void Register(ILanguageAnalyzer analyzer)
    {
        if (analyzer == null) throw new ArgumentNullException(nameof(analyzer));
        _byLanguage[analyzer.Language] = analyzer;
    }

    public ILanguageAnalyzer? Get(LanguageKind lang)
        => _byLanguage.TryGetValue(lang, out var a) ? a : null;

    public IEnumerable<ILanguageAnalyzer> All => _byLanguage.Values;

    /// <summary>
    /// 按文件路径选 analyzer；找不到对应语言时返回 null。
    /// </summary>
    public ILanguageAnalyzer? Pick(string filePath)
    {
        var lang = LanguageDetector.DetectFile(filePath);
        if (lang == LanguageKind.Unknown) return null;
        return Get(lang);
    }

    /// <summary>构造默认注册表（注册所有内置 analyzer）。</summary>
    public static LanguageAnalyzerRegistry CreateDefault()
    {
        var r = new LanguageAnalyzerRegistry();
        r.Register(new CSharp.CSharpAnalyzer());
        r.Register(new Cpp.CppAnalyzer());
        r.Register(new GDScript.GDScriptAnalyzer());
        return r;
    }
}
