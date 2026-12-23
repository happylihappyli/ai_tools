using System.IO;
using System.Text.Json;
using AIDe.Model;

namespace AIDe.Output;

/// <summary>
/// 写出 .aide/ 目录全部 JSON。
/// 不修改源代码；删除该目录随时可重新生成。
/// v0.3 M5: 加 OutputFilter 重载，让 --no-X 标志只影响 graph/nodes/edges，
/// metrics.json 永远记录真实数字（baseline verify 不能失真）。
/// </summary>
public static class JsonWriter
{
    private static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    public static void WriteAll(string aideDir, AnalysisResult result)
        => WriteAll(aideDir, result, OutputFilter.Default);

    /// <summary>M5: 接受 OutputFilter；metrics.json 不受影响。</summary>
    public static void WriteAll(string aideDir, AnalysisResult result, OutputFilter filter)
    {
        Directory.CreateDirectory(aideDir);

        var filteredGraph = filter.FilterGraph(result.Graph);

        // graph.json: 整个 AnalysisResult JSON；需要把 Graph 换成过滤后的
        var resultForJson = filteredGraph != null
            ? new AnalysisResult
            {
                Graph = filteredGraph,
                Modules = result.Modules,
                Metrics = result.Metrics,
                ProjectRoot = result.ProjectRoot
            }
            : result;
        var edges = filteredGraph != null ? filteredGraph.Edges : result.Graph.Edges;

        WriteFile(Path.Combine(aideDir, "graph.json"), resultForJson);
        WriteFile(Path.Combine(aideDir, "nodes.json"), filteredGraph?.Nodes ?? result.Graph.Nodes);
        WriteFile(Path.Combine(aideDir, "edges.json"), edges);
        WriteFile(Path.Combine(aideDir, "modules.json"), result.Modules);
        // metrics 永远用真实数字（不受 filter 影响）
        WriteFile(Path.Combine(aideDir, "metrics.json"), result.Metrics);
    }

    private static void WriteFile<T>(string path, T obj)
    {
        using var fs = File.Open(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        JsonSerializer.Serialize(fs, obj, Opts);
    }
}
