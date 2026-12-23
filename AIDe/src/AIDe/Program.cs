using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AIDe.Analysis;
using AIDe.Context;
using AIDe.Language;
using AIDe.Model;
using AIDe.Output;
using AIDe.Project;

namespace AIDe;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args.Length == 0) return PrintHelp();
            var sub = args[0].ToLowerInvariant();
            return sub switch
            {
                "scan"      => await RunScan(args.AsSpan(1).ToArray()),
                "languages" => await RunLanguages(args.AsSpan(1).ToArray()),
                "stats"     => await RunStats(args.AsSpan(1).ToArray()),
                "modules"   => await RunModules(args.AsSpan(1).ToArray()),
                "inspect"   => await RunInspect(args.AsSpan(1).ToArray()),
                "impact"    => await RunImpact(args.AsSpan(1).ToArray()),
                "context"   => await RunContext(args.AsSpan(1).ToArray()),
                "explain"   => await RunExplain(args.AsSpan(1).ToArray()),
                "help" or "--help" or "-h" => PrintHelp(),
                _ => PrintUnknown(sub)
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("AIDe error: " + ex.Message);
            Console.Error.WriteLine(ex.StackTrace);
            return 2;
        }
    }

    private static int PrintHelp()
    {
        Console.WriteLine("AIDe v0.3 — Multi-language AI Decomposition Engine");
        Console.WriteLine();
        Console.WriteLine("Usage:");
        Console.WriteLine("  aide scan        <path> [--no-X ...]");
        Console.WriteLine("                     --no-call/--no-read/--no-write/--no-create/--no-deps");
        Console.WriteLine("                     --no-inherit/--no-implement/--no-unknown");
        Console.WriteLine("                     Path = dir | .csproj | .gd | .cpp | ... (auto-detect)");
        Console.WriteLine("  aide languages   <path>      Show detected language statistics");
        Console.WriteLine("  aide stats       <path>      Architecture statistics");
        Console.WriteLine("  aide modules     <path>      List detected modules");
        Console.WriteLine("  aide inspect     <path> <node>");
        Console.WriteLine("  aide impact      <path> <node> [--radius N] [--full]");
        Console.WriteLine("  aide context     <path> <node> [--radius N] [--overwrite]");
        Console.WriteLine("  aide explain     <path>      High-level architecture summary");
        Console.WriteLine();
        Console.WriteLine("Note: --no-X only trims graph/nodes/edges JSON. metrics.json always keeps");
        Console.WriteLine("      the full counts so baseline verification stays accurate.");
        Console.WriteLine();
        Console.WriteLine("Reads only. No source modification.");
        return 0;
    }

    private static int PrintUnknown(string sub)
    {
        Console.Error.WriteLine($"Unknown command: {sub}");
        PrintHelp();
        return 1;
    }

    private static async Task<int> RunScan(string[] a)
    {
        if (a.Length < 1) { Console.Error.WriteLine("Missing <path>"); return 1; }
        var path = a[0];
        // M5: 解析 --no-X 标志
        var filter = OutputFilter.FromCliArgs(a, 1);
        var scanner = new CentralScanner(LanguageAnalyzerRegistry.CreateDefault());
        var out_ = await scanner.ScanAsync(path);
        var result = out_.Analysis;

        Console.WriteLine("AIDe v0.3");

        Console.WriteLine();
        Console.WriteLine("Scanning:");
        Console.WriteLine("    " + path);
        Console.WriteLine();
        Console.WriteLine($"Languages:    {string.Join(", ", out_.Info.Languages)}");
        Console.WriteLine($"Files:        {result.Metrics.GetValueOrDefault("Files", 0)}");
        Console.WriteLine($"Methods:      {result.Metrics.GetValueOrDefault("Methods", 0) + result.Metrics.GetValueOrDefault("Functions", 0)}");
        Console.WriteLine($"Tests:        {result.Metrics.GetValueOrDefault("Tests", 0)}");
        Console.WriteLine($"Nodes:        {result.Metrics.GetValueOrDefault("Nodes", 0)}");
        Console.WriteLine($"Edges:        {result.Metrics.GetValueOrDefault("Edges", 0)}");
        Console.WriteLine();
        Console.WriteLine($"CALLS:        {result.Metrics.GetValueOrDefault("Edges.Call", 0)}");
        Console.WriteLine($"  LowConf:    {result.Metrics.GetValueOrDefault("Edges.LowConfidence", 0)}");
        Console.WriteLine($"READS:        {result.Metrics.GetValueOrDefault("Edges.Read", 0)}");
        Console.WriteLine($"WRITES:       {result.Metrics.GetValueOrDefault("Edges.Write", 0)}");
        Console.WriteLine($"CREATES:      {result.Metrics.GetValueOrDefault("Edges.Create", 0)}");
        Console.WriteLine($"DEPENDS_ON:   {result.Metrics.GetValueOrDefault("Edges.DependsOn", 0)}");
        Console.WriteLine($"INHERITS:     {result.Metrics.GetValueOrDefault("Edges.Inherit", 0)}");
        Console.WriteLine($"IMPLEMENTS:   {result.Metrics.GetValueOrDefault("Edges.Implement", 0)}");
        Console.WriteLine();
        if (filter.ExcludedEdgeKinds != null)
        {
            var skipped = result.Graph.Edges.Count(e => filter.ExcludedEdgeKinds.Contains(e.Kind));
            Console.WriteLine($"[M5 filter] excluded {skipped} edges of kinds: {string.Join(", ", filter.ExcludedEdgeKinds)}");
            Console.WriteLine("[M5 filter] metrics.json keeps full counts; only graph/nodes/edges JSON are trimmed");
            Console.WriteLine();
        }
        Console.WriteLine("Scan completed.");

        var aideDir = Path.Combine(out_.Analysis.ProjectRoot, ".aide");
        Directory.CreateDirectory(aideDir);
        JsonWriter.WriteAll(aideDir, result, filter);
        File.WriteAllText(Path.Combine(aideDir, "project.json"),
            System.Text.Json.JsonSerializer.Serialize(out_.Info, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(aideDir, "architecture.md"),
            ReportWriter.Architecture(result));

        Console.WriteLine("Output:");
        Console.WriteLine("    " + aideDir);
        Console.WriteLine();
        return 0;
    }

    private static async Task<int> RunLanguages(string[] a)
    {
        if (a.Length < 1) { Console.Error.WriteLine("Missing <path>"); return 1; }
        var path = a[0];
        var info = ScanInfoOnly(path);
        Console.WriteLine("AIDe Language Detection");
        Console.WriteLine();
        foreach (var kv in info.FilesPerLanguage.OrderByDescending(k => k.Value))
        {
            var lang = kv.Key;
            Console.WriteLine($"{lang}:");
            Console.WriteLine($"    {kv.Value} files");
        }
        Console.WriteLine();
        Console.WriteLine($"Total files: {info.TotalFiles}");
        return await Task.FromResult(0);
    }

    private static async Task<int> RunStats(string[] a)
    {
        if (a.Length < 1) { Console.Error.WriteLine("Missing <path>"); return 1; }
        var path = a[0];
        var scanner = new CentralScanner(LanguageAnalyzerRegistry.CreateDefault());
        var result = (await scanner.ScanAsync(path)).Analysis;
        Console.WriteLine("AIDe Architecture Statistics");
        Console.WriteLine();
        foreach (var k in new[] { "Files", "Classes", "Interfaces", "Structs", "Enums", "Methods", "Functions", "Constructors", "Properties", "Fields", "Tests", "Nodes", "Edges" })
            Console.WriteLine($"{k,-14} {result.Metrics.GetValueOrDefault(k, 0)}");
        Console.WriteLine();
        Console.WriteLine("Top dependency hubs:");
        int rank = 1;
        var hubs = result.Graph.Nodes
            .Where(n => n.Kind == NodeKind.Method || n.Kind == NodeKind.Constructor || n.Kind == NodeKind.Function)
            .Select(n => new { N = n, C = result.Graph.EdgesTo(n.Id).Count(e => e.Kind == EdgeKind.Calls)
                          + result.Graph.EdgesFrom(n.Id).Count(e => e.Kind == EdgeKind.Calls) })
            .Where(x => x.C > 0) // M2-1: 零值拒绝
            .OrderByDescending(x => x.C).Take(10)
            .ToList();
        if (hubs.Count == 0)
        {
            // M2-1: 显式说明"无依赖关系"
            Console.WriteLine("  (no callers detected — call graph may be unavailable for this project)");
            // 标注 UnknownCalls（v0.3 M1-4 已经埋点）
            var unknownCalls = result.Metrics.GetValueOrDefault("UnknownCalls", 0);
            if (unknownCalls > 0)
                Console.WriteLine($"  ({unknownCalls} invocation site(s) had unknown targets — see Edges.Unknown)");
        }
        else
        {
            foreach (var x in hubs)
                Console.WriteLine($"  {rank++}. {x.N.FullName} ({x.C} calls)");
        }
        return 0;
    }

    private static async Task<int> RunModules(string[] a)
    {
        if (a.Length < 1) { Console.Error.WriteLine("Missing <path>"); return 1; }
        var scanner = new CentralScanner(LanguageAnalyzerRegistry.CreateDefault());
        var result = (await scanner.ScanAsync(a[0])).Analysis;
        // M2-3: 高耦合列表过滤 0 值；并在 0 模块时显示提示
        var ranked = result.Modules
            .OrderByDescending(m => m.CouplingOut)
            .Where(m => m.CouplingOut > 0)
            .Take(40)
            .ToList();
        if (ranked.Count == 0)
        {
            Console.WriteLine("(no inter-module edges detected — modules are isolated)");
        }
        else
        {
            foreach (var m in ranked)
            {
                Console.WriteLine($"Module: {m.Name}");
                Console.WriteLine($"  cohesion={m.Cohesion:F2} coupling={m.CouplingOut} members={m.MemberIds.Count}");
                foreach (var ev in m.Evidence.Take(5)) Console.WriteLine($"  - {ev}");
                Console.WriteLine();
            }
        }
        return 0;
    }

    private static async Task<int> RunInspect(string[] a)
    {
        if (a.Length < 2) { Console.Error.WriteLine("Usage: aide inspect <path> <node>"); return 1; }
        var scanner = new CentralScanner(LanguageAnalyzerRegistry.CreateDefault());
        var result = (await scanner.ScanAsync(a[0])).Analysis;
        var node = ResolveNode(result.Graph, a[1]);
        if (node == null) { Console.Error.WriteLine($"Node not found: {a[1]}"); return 1; }
        Console.WriteLine($"#{node.Kind} {node.FullName}");
        Console.WriteLine($"File: {node.FilePath}");
        // M4-3: 行号是绝对行号（1-based），不是类内 offset
        if (node.StartLine > 0) Console.WriteLine($"Lines (absolute, 1-based): {node.StartLine}-{node.EndLine}");
        // M4-3: 加 access modifier（Public/Internal/Protected/Private/Unknown）
        Console.WriteLine($"Access: {node.Access}");
        if (!string.IsNullOrEmpty(node.Signature)) Console.WriteLine($"Sig: {node.Signature}");
        var outE = result.Graph.EdgesFrom(node.Id).Count();
        var inE = result.Graph.EdgesTo(node.Id).Count();
        Console.WriteLine($"Out edges: {outE}");
        Console.WriteLine($"In edges:  {inE}");
        return 0;
    }

    private static async Task<int> RunImpact(string[] a)
    {
        if (a.Length < 2) { Console.Error.WriteLine("Usage: aide impact <path> <node> [--radius N] [--full]"); return 1; }
        int radius = 2;
        bool full = false;
        for (int i = 2; i < a.Length; i++)
        {
            if (a[i] == "--radius" && i + 1 < a.Length && int.TryParse(a[i + 1], out var r)) { radius = r; i++; }
            else if (a[i] == "--full") full = true;
        }
        var scanner = new CentralScanner(LanguageAnalyzerRegistry.CreateDefault());
        var result = (await scanner.ScanAsync(a[0])).Analysis;
        var node = ResolveNode(result.Graph, a[1]);
        if (node == null) { Console.Error.WriteLine($"Node not found: {a[1]}"); return 1; }

        var imp = new ImpactAnalyzer().Analyze(result.Graph, node, radius);
        Console.WriteLine($"Target: {node.FullName}");
        Console.WriteLine($"Radius: {radius}");
        Console.WriteLine();

        // M4-2: --full 时输出完整 FullName，否则输出 7 字符 SHA1 前缀
        string Label(string id)
        {
            if (full)
            {
                var n = result.Graph.FindNode(id);
                return n != null ? n.FullName : id;
            }
            return id.Substring(0, Math.Min(7, id.Length));
        }

        Console.WriteLine("Upstream:");
        foreach (var p in imp.UpstreamPaths.Take(30))
            Console.WriteLine("  " + string.Join(" -> ", p.Select(Label)));
        Console.WriteLine();
        Console.WriteLine("Downstream:");
        foreach (var p in imp.DownstreamPaths.Take(30))
            Console.WriteLine("  " + string.Join(" -> ", p.Select(Label)));
        return 0;
    }

    private static async Task<int> RunContext(string[] a)
    {
        if (a.Length < 2) { Console.Error.WriteLine("Usage: aide context <path> <node> [--radius N] [--overwrite]"); return 1; }
        int radius = 2;
        bool overwrite = false;
        for (int i = 2; i < a.Length; i++)
        {
            if (a[i] == "--radius" && i + 1 < a.Length && int.TryParse(a[i + 1], out var r)) { radius = r; i++; }
            else if (a[i] == "--overwrite") overwrite = true;
        }
        var scanner = new CentralScanner(LanguageAnalyzerRegistry.CreateDefault());
        var out_ = await scanner.ScanAsync(a[0]);
        var node = ResolveNode(out_.Analysis.Graph, a[1]);
        if (node == null) { Console.Error.WriteLine($"Node not found: {a[1]}"); return 1; }

        var ctx = new ContextBuilder(out_.Analysis, out_.SourceFiles);
        var md = ctx.BuildMarkdown(node, radius);
        var aideDir = Path.Combine(out_.Analysis.ProjectRoot, ".aide");
        Directory.CreateDirectory(Path.Combine(aideDir, "context"));
        // M4-5: 默认带时间戳避免覆盖；--overwrite 时同名覆盖
        var baseName = SanitizeName(node.Name);
        var fileName = overwrite ? $"{baseName}.md" : $"{baseName}__{DateTime.UtcNow:yyyyMMdd-HHmmss}.md";
        var outPath = Path.Combine(aideDir, "context", fileName);
        File.WriteAllText(outPath, md);
        Console.WriteLine($"Wrote: {outPath}");
        return 0;
    }

    private static async Task<int> RunExplain(string[] a)
    {
        if (a.Length < 1) { Console.Error.WriteLine("Missing <path>"); return 1; }
        var scanner = new CentralScanner(LanguageAnalyzerRegistry.CreateDefault());
        var out_ = await scanner.ScanAsync(a[0]);
        var result = out_.Analysis;

        Console.WriteLine("AIDe Architecture Summary");
        Console.WriteLine();
        Console.WriteLine("Languages:");
        foreach (var l in out_.Info.Languages) Console.WriteLine($"    {l}");
        Console.WriteLine();
        Console.WriteLine($"Files:        {result.Metrics.GetValueOrDefault("Files", 0)}");
        Console.WriteLine($"Nodes:        {result.Metrics.GetValueOrDefault("Nodes", 0)}");
        Console.WriteLine($"Edges:        {result.Metrics.GetValueOrDefault("Edges", 0)}");
        Console.WriteLine();
        Console.WriteLine($"Detected Modules: {result.Modules.Count}");
        // M2-3: 过滤 coupling=0
        var highCoupling = result.Modules
            .OrderByDescending(m => m.CouplingOut)
            .Where(m => m.CouplingOut > 0)
            .Take(5)
            .ToList();
        Console.WriteLine();
        Console.WriteLine("High Coupling Modules:");
        if (highCoupling.Count == 0)
            Console.WriteLine("  (no inter-module edges detected — modules are isolated)");
        else
            foreach (var m in highCoupling)
                Console.WriteLine($"  - {m.Name} (coupling={m.CouplingOut})");
        Console.WriteLine();
        // M2-2: 过滤 in=0
        var impact = result.Graph.Nodes
            .Where(n => n.Kind == NodeKind.Method || n.Kind == NodeKind.Function)
            .Select(n => new { N = n, C = result.Graph.EdgesTo(n.Id).Count(e => e.Kind == EdgeKind.Calls) })
            .Where(x => x.C > 0) // 零值拒绝
            .OrderByDescending(x => x.C).Take(5)
            .ToList();
        Console.WriteLine("High Impact Nodes:");
        if (impact.Count == 0)
        {
            Console.WriteLine("  (no callers detected — call graph may be unavailable)");
            var unknownCalls = result.Metrics.GetValueOrDefault("UnknownCalls", 0);
            if (unknownCalls > 0)
                Console.WriteLine($"  ({unknownCalls} invocation site(s) had unknown targets)");
        }
        else
            foreach (var x in impact)
                Console.WriteLine($"  - {x.N.FullName} (in={x.C})");
        return 0;
    }

    private static ProjectInfo ScanInfoOnly(string path)
    {
        if (File.Exists(path))
        {
            var root = Path.GetDirectoryName(Path.GetFullPath(path)) ?? path;
            var info = new ProjectInfo { Root = root };
            var lang = LanguageDetector.PrimaryOrUnknown(path);
            info.Languages.Add(lang);
            info.FilesPerLanguage[lang.ToString()] = 1;
            info.TotalFiles = 1;
            return info;
        }
        var groups = LanguageDetector.Discover(path);
        var info2 = new ProjectInfo { Root = Path.GetFullPath(path), Languages = groups.Keys.ToList() };
        foreach (var kv in groups) info2.FilesPerLanguage[kv.Key.ToString()] = kv.Value.Count;
        info2.TotalFiles = groups.Values.Sum(v => v.Count);
        return info2;
    }

    private static CodeNode? ResolveNode(CodeGraph g, string q)
    {
        var n = g.Nodes.FirstOrDefault(x => x.Id.StartsWith(q, StringComparison.OrdinalIgnoreCase));
        if (n != null) return n;
        n = g.Nodes.FirstOrDefault(x => string.Equals(x.FullName, q, StringComparison.OrdinalIgnoreCase));
        if (n != null) return n;
        n = g.Nodes.FirstOrDefault(x => string.Equals(x.Name, q, StringComparison.OrdinalIgnoreCase));
        return n;
    }

    private static string SanitizeName(string s)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        return s;
    }
}
