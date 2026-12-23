using System.IO;
using System.Linq;
using AIDe.Language;
using Xunit;

namespace AIDe.Tests;

/// <summary>
/// LanguageDetector 单测，验证扩展名映射 / 目录扫描 / 主语言推断逻辑。
/// </summary>
public class LanguageDetectorTests
{
    [Theory]
    [InlineData("foo.cs", LanguageKind.CSharp)]
    [InlineData("foo.CS", LanguageKind.CSharp)]
    [InlineData("foo.csproj", LanguageKind.CSharp)]
    [InlineData("foo.sln", LanguageKind.CSharp)]
    [InlineData("foo.cpp", LanguageKind.Cpp)]
    [InlineData("foo.cc", LanguageKind.Cpp)]
    [InlineData("foo.cxx", LanguageKind.Cpp)]
    [InlineData("foo.c", LanguageKind.Cpp)]
    [InlineData("foo.h", LanguageKind.Cpp)]
    [InlineData("foo.hpp", LanguageKind.Cpp)]
    [InlineData("foo.hh", LanguageKind.Cpp)]
    [InlineData("foo.hxx", LanguageKind.Cpp)]
    [InlineData("foo.inl", LanguageKind.Cpp)]
    [InlineData("foo.gd", LanguageKind.GDScript)]
    [InlineData("foo.txt", LanguageKind.Unknown)]
    public void DetectFile_FilesMapping(string filePath, LanguageKind expected)
    {
        Assert.Equal(expected, LanguageDetector.DetectFile(filePath));
    }

    [Fact]
    public void Discover_GroupsMultiLangDirectory()
    {
        var root = TempDir();
        File.WriteAllText(Path.Combine(root, "a.cs"), "class A {}");
        File.WriteAllText(Path.Combine(root, "b.cpp"), "int main() {}");
        File.WriteAllText(Path.Combine(root, "c.gd"), "extends Node");
        File.WriteAllText(Path.Combine(root, "ignored.txt"), "noize");

        var groups = LanguageDetector.Discover(root);
        Assert.Equal(3, groups.Count);
        Assert.Contains(LanguageKind.CSharp, groups.Keys);
        Assert.Contains(LanguageKind.Cpp, groups.Keys);
        Assert.Contains(LanguageKind.GDScript, groups.Keys);
        Assert.Single(groups[LanguageKind.CSharp]);
        Assert.Single(groups[LanguageKind.Cpp]);
        Assert.Single(groups[LanguageKind.GDScript]);
    }

    [Fact]
    public void PrimaryOrUnknown_PicksCsprojOverCount()
    {
        var root = TempDir();
        // 1 个 .gd + 2 个 .cs，但有 .csproj → CSharp
        File.WriteAllText(Path.Combine(root, "a.cs"), "class A {}");
        File.WriteAllText(Path.Combine(root, "b.cs"), "class B {}");
        File.WriteAllText(Path.Combine(root, "c.gd"), "extends Node");
        File.WriteAllText(Path.Combine(root, "demo.csproj"), "<Project />");

        Assert.Equal(LanguageKind.CSharp, LanguageDetector.PrimaryOrUnknown(root));
    }

    [Fact]
    public void PrimaryOrUnknown_FallsBackToMajority()
    {
        var root = TempDir();
        File.WriteAllText(Path.Combine(root, "a.cs"), "class A {}");
        File.WriteAllText(Path.Combine(root, "b.gd"), "extends Node");
        File.WriteAllText(Path.Combine(root, "c.gd"), "extends Node");
        // GDScript 2 vs CSharp 1
        Assert.Equal(LanguageKind.GDScript, LanguageDetector.PrimaryOrUnknown(root));
    }

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "AIDeLang_" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        return dir;
    }
}