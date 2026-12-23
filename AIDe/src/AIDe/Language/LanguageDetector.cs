using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AIDe.Language;

/// <summary>
/// 判断一个路径或一组文件属于哪种语言。
/// 多语言项目：每种语言独立成桶。
/// plan §6:
///   - .cs   → CSharp
///   - .cpp / .cc / .cxx / .h / .hpp / .hxx → Cpp
///   - .gd   → GDScript
///   - 项目级文件 (.csproj / .sln) 也作辅助判定
/// 注意：不要只看根目录名字（plan §6 末尾）。
/// </summary>
public static class LanguageDetector
{
    /// <summary>文件扩展名 → 语言 映射。</summary>
    private static readonly Dictionary<string, LanguageKind> ByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"]    = LanguageKind.CSharp,
        [".csproj"]= LanguageKind.CSharp,
        [".sln"]   = LanguageKind.CSharp,

        [".cpp"]   = LanguageKind.Cpp,
        [".cc"]    = LanguageKind.Cpp,
        [".cxx"]   = LanguageKind.Cpp,
        [".c"]     = LanguageKind.Cpp,
        [".h"]     = LanguageKind.Cpp,
        [".hh"]    = LanguageKind.Cpp,
        [".hpp"]   = LanguageKind.Cpp,
        [".hxx"]   = LanguageKind.Cpp,
        [".inl"]   = LanguageKind.Cpp,

        [".gd"]    = LanguageKind.GDScript,
    };

    // 上面已统一用 LanguageKind.Cpp

    /// <summary>单个文件的语言（含 Unknown）。</summary>
    public static LanguageKind DetectFile(string filePath)
    {
        if (string.IsNullOrEmpty(filePath)) return LanguageKind.Unknown;
        var ext = Path.GetExtension(filePath);
        if (string.IsNullOrEmpty(ext)) return LanguageKind.Unknown;
        return ByExtension.TryGetValue(ext, out var k) ? k : LanguageKind.Unknown;
    }

    /// <summary>扫描一个目录，返回按语言分组的所有源文件（含子目录）。
    /// v0.3 M4-4: 排除 bin / obj / .git / .aide / .vs / node_modules 等噪音目录，
    /// 与 CentralScanner.IsExcluded 口径一致。</summary>
    private static readonly HashSet<string> ExcludedDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", ".git", ".aide", ".vs", "node_modules",
        "q3", "q4", "q5", "q6", "docs", "问题", "问题2"
    };

    public static Dictionary<LanguageKind, List<string>> Discover(string root)
    {
        var dict = new Dictionary<LanguageKind, List<string>>();
        if (string.IsNullOrEmpty(root)) return dict;
        if (!Directory.Exists(root)) return dict;

        // 如传入 .csproj / .sln，定位文件本身所在目录
        if (File.Exists(root)) root = Path.GetDirectoryName(root) ?? "";

        foreach (var file in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories))
        {
            // M4-4: 跳过被排除目录里的文件
            var rel = file.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, '/');
            var firstSeg = rel.Split(Path.DirectorySeparatorChar, '/').FirstOrDefault() ?? "";
            if (ExcludedDirs.Contains(firstSeg)) continue;

            var k = DetectFile(file);
            if (k == LanguageKind.Unknown) continue;
            if (!dict.TryGetValue(k, out var list))
            {
                list = new List<string>();
                dict[k] = list;
            }
            list.Add(file);
        }
        return dict;
    }

    /// <summary>给出路径，推断主语言（用于兼容旧版 <code>aide scan x.csproj</code>）。</summary>
    public static LanguageKind PrimaryOrUnknown(string path)
    {
        if (string.IsNullOrEmpty(path)) return LanguageKind.Unknown;

        // 文件本体
        if (File.Exists(path))
        {
            // .csproj 显式 CSharp
            var ext = Path.GetExtension(path);
            if (ext.Equals(".csproj", StringComparison.OrdinalIgnoreCase)) return LanguageKind.CSharp;
            if (ext.Equals(".sln", StringComparison.OrdinalIgnoreCase)) return LanguageKind.CSharp;
            return DetectFile(path);
        }

        // 目录：取出现次数最多的语言
        if (Directory.Exists(path))
        {
            var groups = Discover(path);
            if (groups.Count == 0) return LanguageKind.Unknown;
            // 优先 .csproj（CSharp 启动项目）；否则按数量
            try
            {
                var csprojHere = Directory.EnumerateFiles(path, "*.csproj", SearchOption.TopDirectoryOnly).Any();
                if (csprojHere) return LanguageKind.CSharp;
            }
            catch
            {
                // 忽略枚举失败，继续往下走数量排序
            }
            return groups.OrderByDescending(g => g.Value.Count).First().Key;
        }
        return LanguageKind.Unknown;
    }
}
