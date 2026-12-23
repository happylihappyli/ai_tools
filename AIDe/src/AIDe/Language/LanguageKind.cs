namespace AIDe.Language;

/// <summary>
/// AIDe 支持的源代码语言枚举。
/// v0.2 第一版只实现 CSharp / Cpp / GDScript 三种；其它扩展后续追加。
/// 严格遵守 plan §5 / §三十 的"不要假设一个项目只能有一种语言"，允许多种同时存在。
/// </summary>
public enum LanguageKind
{
    /// <summary>未识别的语言（兜底）。AIDe 不会因为 Unknown 报错，而是显式跳过。</summary>
    Unknown,

    /// <summary>C# / .NET (.csproj / .cs)。</summary>
    CSharp,

    /// <summary>C / C++ (.cpp/.cc/.cxx/.h/.hpp 等)。</summary>
    Cpp,

    /// <summary>Godot GDScript (.gd)。</summary>
    GDScript
}
