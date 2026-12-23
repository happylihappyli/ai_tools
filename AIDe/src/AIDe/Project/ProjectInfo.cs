using System.Collections.Generic;
using System.Text.Json.Serialization;
using AIDe.Language;

namespace AIDe.Project;

/// <summary>
/// 项目级元数据：根 + 每种语言的文件计数 + 总文件数。
/// plan §8 要求：
///   {
///     "root": "...",
///     "languages": ["CSharp"],
///     "files": 83
///   }
/// 混合语言项目用 languages 数组自然支持。
/// </summary>
public sealed class ProjectInfo
{
    [JsonPropertyName("root")]
    public string Root { get; set; } = "";

    [JsonPropertyName("languages")]
    public List<LanguageKind> Languages { get; set; } = new();

    /// <summary>每种语言对应的源文件数量。</summary>
    [JsonPropertyName("filesPerLanguage")]
    public Dictionary<string, int> FilesPerLanguage { get; set; } = new();

    [JsonPropertyName("files")]
    public int TotalFiles { get; set; }
}
