using System;
using System.Security.Cryptography;
using System.Text;

namespace AIDe.Model;

/// <summary>
/// 稳定 ID 生成器。
/// 关键：相同输入 -> 相同输出。
/// 用途：Node.Id、Edge.Id，方便重扫幂等（plan.md 第二十一节 J 测试）。
/// </summary>
public static class IdFactory
{
    /// <summary>用 kind + 唯一身份字段算 SHA1 hex。</summary>
    public static string Compute(string kind, params string[] parts)
    {
        var sb = new StringBuilder();
        sb.Append(kind);
        sb.Append('|');
        if (parts != null)
        {
            foreach (var p in parts)
            {
                sb.Append(p ?? string.Empty);
                sb.Append('|');
            }
        }

        using var sha = SHA1.Create();
        var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
        var hex = new StringBuilder(bytes.Length * 2);
        foreach (var b in bytes) hex.Append(b.ToString("x2"));
        return hex.ToString();
    }

    /// <summary>位置生成稳定 hash：同一行范围的边即使重扫也应得到同一个 ID。</summary>
    public static string ForLocation(SourceLocation loc)
        => Compute("loc", loc.FilePath, loc.StartLine.ToString(), loc.StartColumn.ToString(),
            loc.EndLine.ToString(), loc.EndColumn.ToString());
}
