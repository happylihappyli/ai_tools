using System;
using System.Collections.Generic;
using System.Linq;

namespace AIDe.Model;

/// <summary>
/// 整张图：节点 + 边集合。提供 O(1) Id 查询供 impact / stats 使用。
/// </summary>
public sealed class CodeGraph
{
    private readonly Dictionary<string, CodeNode> _nodesById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CodeEdge> _edgesById = new(StringComparer.Ordinal);

    public IReadOnlyList<CodeNode> Nodes => _nodesById.Values
        .OrderBy(n => n.FilePath, StringComparer.OrdinalIgnoreCase)
        .ThenBy(n => n.StartLine)
        .ThenBy(n => n.Name, StringComparer.Ordinal)
        .ToList();

    public IReadOnlyList<CodeEdge> Edges => _edgesById.Values.ToList();

    public string? ProjectRoot { get; set; }
    public DateTime ScanTimeUtc { get; set; } = DateTime.UtcNow;
    public string AideVersion { get; set; } = "0.1";

    public void AddNode(CodeNode node)
    {
        if (string.IsNullOrEmpty(node.Id))
            throw new ArgumentException("Node must have a stable Id.", nameof(node));
        _nodesById[node.Id] = node;
    }

    /// <summary>添加节点：已有同 Id 时跳过，返回 false。</summary>
    public bool TryAddNode(CodeNode node)
    {
        if (string.IsNullOrEmpty(node.Id)) return false;
        if (_nodesById.ContainsKey(node.Id)) return false;
        _nodesById[node.Id] = node;
        return true;
    }

    public void AddEdge(CodeEdge edge)
    {
        if (string.IsNullOrEmpty(edge.Id))
            throw new ArgumentException("Edge must have a stable Id.", nameof(edge));
        _edgesById[edge.Id] = edge;
    }

    public bool TryAddEdge(CodeEdge edge)
    {
        if (string.IsNullOrEmpty(edge.Id)) return false;
        if (_edgesById.ContainsKey(edge.Id)) return false;
        _edgesById[edge.Id] = edge;
        return true;
    }

    public CodeNode? FindNode(string id) => _nodesById.TryGetValue(id, out var n) ? n : null;

    public CodeNode? FindNodeByFullName(string fullName)
        => _nodesById.Values.FirstOrDefault(n =>
            string.Equals(n.FullName, fullName, StringComparison.Ordinal));

    public CodeNode? FindNodeByKindAndName(NodeKind kind, string name)
        => _nodesById.Values.FirstOrDefault(n => n.Kind == kind && string.Equals(n.Name, name, StringComparison.Ordinal));

    public IEnumerable<CodeEdge> EdgesFrom(string nodeId)
        => _edgesById.Values.Where(e => string.Equals(e.FromNodeId, nodeId, StringComparison.Ordinal));

    public IEnumerable<CodeEdge> EdgesTo(string nodeId)
        => _edgesById.Values.Where(e => string.Equals(e.ToNodeId, nodeId, StringComparison.Ordinal));
}
