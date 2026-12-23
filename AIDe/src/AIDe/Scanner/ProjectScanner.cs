using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace AIDe.Scanner;

/// <summary>
/// .csproj / 自由 .cs 加载器。v0.1 留下来的、专为 v0.2 CSharpAdapter 提供"按 .csproj 加载 compilation"能力。
/// v0.2 的 CentralScanner 在 Project/ProjectScanner.cs；本类是 fallback/compatibility 层。
/// </summary>
public sealed class ProjectScanner
{
    public sealed record LoadResult(Compilation Compilation, string ProjectFilePath, string ProjectDirectory);

    public async Task<LoadResult> LoadAsync(string projectPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(projectPath))
            throw new ArgumentException("Project path is required.", nameof(projectPath));

        var abs = Path.GetFullPath(projectPath);
        if (!File.Exists(abs))
            throw new FileNotFoundException("Project file not found.", abs);

        var dir = Path.GetDirectoryName(abs) ?? "";

        // 1. 优先尝试 MSBuildWorkspace
        try
        {
            var withMsBuild = await TryLoadWithMsBuildAsync(abs, ct).ConfigureAwait(false);
            if (withMsBuild != null) return withMsBuild;
        }
        catch
        {
            // 退化继续
        }

        // 2. 退化路径：直接解析 .csproj / 兜底 .cs 列表
        var fallback = LoadFromProjXml(abs, dir);
        var compilation = CSharpCompilation.Create(
            "AIDe.Project",
            fallback.SyntaxTrees,
            fallback.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        return new LoadResult(compilation, abs, dir);
    }

    private async Task<LoadResult?> TryLoadWithMsBuildAsync(string abs, CancellationToken ct)
    {
        var asmName = "Microsoft.CodeAnalysis.Workspaces.MSBuild";
        var t = AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType(asmName + ".MSBuildWorkspace"))
            .FirstOrDefault(x => x != null);
        if (t == null) return null;
        var workspace = Activator.CreateInstance(t);
        if (workspace == null) return null;
        var openProject = t.GetMethods()
            .FirstOrDefault(m => m.Name == "OpenProjectAsync" && m.GetParameters()[0].ParameterType == typeof(string));
        if (openProject == null) return null;
        var task = (Task?)openProject.Invoke(workspace, new object?[] { abs });
        if (task == null) return null;
        await task.ConfigureAwait(false);
        var projectProp = task.GetType().GetProperty("Result");
        if (projectProp == null) return null;
        var project = projectProp.GetValue(task);
        if (project == null) return null;
        var getCompilation = project.GetType().GetMethods()
            .FirstOrDefault(m => m.Name == "GetCompilationAsync");
        var taskC = (Task?)getCompilation?.Invoke(project, Array.Empty<object?>());
        if (taskC == null) return null;
        await taskC.ConfigureAwait(false);
        var cProp = taskC.GetType().GetProperty("Result");
        var compilation = cProp?.GetValue(taskC) as Compilation;
        if (compilation == null) return null;
        return new LoadResult(compilation, abs, Path.GetDirectoryName(abs) ?? "");
    }

    private sealed record FallbackCompile(List<SyntaxTree> SyntaxTrees, List<MetadataReference> References);

    private static FallbackCompile LoadFromProjXml(string abs, string dir)
    {
        XDocument doc;
        using (var fs = File.OpenRead(abs))
            doc = XDocument.Load(fs);
        var root = doc.Root ?? throw new InvalidOperationException("Empty .csproj");
        XNamespace ns = root.Name.Namespace;

        var files = new List<string>();
        foreach (var c in root.Descendants(ns + "Compile"))
        {
            var inc = c.Attribute("Include")?.Value;
            if (string.IsNullOrWhiteSpace(inc)) continue;
            var fp = Path.GetFullPath(Path.Combine(dir, inc));
            if (File.Exists(fp)) files.Add(fp);
        }

        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "obj","bin",".git",".vs",".aide",
            "q3","q4","q5","q6","问题","问题2","docs"
        };
        var existing = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(dir))
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
            {
                var rel = f.Substring(dir.Length).TrimStart(Path.DirectorySeparatorChar);
                var firstSeg = rel.Split(Path.DirectorySeparatorChar).FirstOrDefault() ?? "";
                if (excluded.Contains(firstSeg)) continue;
                existing.Add(f);
            }
        }
        files = existing.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var trees = files.Select(p => CSharpSyntaxTree.ParseText(File.ReadAllText(p), path: p)).ToList();
        var refs = new List<MetadataReference>
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Console).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(System.Runtime.CompilerServices.RuntimeHelpers).Assembly.Location)
        };
        var sysCore = Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location) ?? "", "System.Runtime.dll");
        if (File.Exists(sysCore)) refs.Add(MetadataReference.CreateFromFile(sysCore));

        return new FallbackCompile(trees, refs);
    }
}
