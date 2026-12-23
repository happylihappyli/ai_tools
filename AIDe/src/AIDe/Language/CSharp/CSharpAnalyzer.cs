using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AIDe.Internal;
using AIDe.Language;
using AIDe.Model;
using AIDe.Project;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace AIDe.Language.CSharp;

/// <summary>
/// C# 语言适配器（v0.3）。
/// 关键修复（针对 v0.2 实测 StructNN Edges.Call=0 的根因）：
///   - MethodKeyUtil 与 CSharpSourceWalker 的 FullName 之前不一致
///     （一边 MinimallyQualifiedFormat，一边 parent.FullName + "." + name），
///     导致 MethodIndex.TryGetValue(toFn) 永远 miss。
///   - 改成统一走 CSharpQualifiedName.From(symbol) 一个出口
///   - Reads / Writes / Creates / DependsOn 的 join key 全部走同一套 From(symbol)
///   - name-match 兜底：不再用 toId == fromId 当硬过滤；改成"高 confidence 命中优先，name-match 标 Low + evidence"
///   - 拿不到的关系记 Edges.Unknown（plan §22）
/// </summary>
public sealed class CSharpAnalyzer : ILanguageAnalyzer
{
    public LanguageKind Language => LanguageKind.CSharp;
    public bool CanAnalyze(string filePath) => LanguageDetector.DetectFile(filePath) == LanguageKind.CSharp;

    public async Task<LanguageAnalysisResult> AnalyzeAsync(LanguageAnalysisContext context, CancellationToken cancellationToken = default)
    {
        var result = new CSharpAnalysisCollector();
        var files = (context.Files ?? Array.Empty<string>())
            .Where(f => !string.IsNullOrEmpty(f) && File.Exists(f))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var compilation = BuildCompilation(context.ProjectRoot, files);
        result.Compilation = compilation;

        // ---- Phase A: 节点 ----
        var projNode = MakeProjectNode(context.ProjectRoot);
        result.Add(projNode);

        foreach (var tree in compilation.SyntaxTrees)
        {
            var path = tree.FilePath;
            if (string.IsNullOrWhiteSpace(path)) continue;
            string text;
            try { text = tree.GetText().ToString(); }
            catch { continue; }
            result.SourceFiles.Add(new SourceFileText(path, text));

            var fileNode = new CodeNode
            {
                Id = IdFactory.Compute("File", path),
                Kind = NodeKind.File,
                Name = Path.GetFileName(path),
                FullName = path,
                FilePath = path,
                StartLine = 1,
                EndLine = CountLines(text),
                ParentId = projNode.Id
            };
            result.Add(fileNode);

            var sw = new CSharpSourceWalker(result, tree, fileNode);
            sw.Visit(tree.GetRoot());

            // Test 节点扫描
            foreach (var method in tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>())
            {
                if (TestUtil.IsTestMethod(method, tree.FilePath))
                {
                    TestUtil.AddTestNode(result, tree.FilePath, method);
                }
            }
        }

        // ---- Phase B: 边 ----
        foreach (var tree in compilation.SyntaxTrees)
        {
            var model = compilation.GetSemanticModel(tree);
            var root = tree.GetRoot();

            // ---- CALLS：invocation ----
            foreach (var inv in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                var fromMethod = inv.FirstAncestorOrSelf<MethodDeclarationSyntax>();
                if (fromMethod == null) continue;
                if (!result.TryGetMethodFromDeclaration(model, fromMethod, out var fromId)) continue;

                var loc = SourceLocation.FromTree(tree, inv.Span);
                var sym = model.GetSymbolInfo(inv).Symbol as IMethodSymbol;
                string? toId = null;
                Confidence confidence = Confidence.Unknown;
                string evidence = "no-symbol";

                if (sym != null && sym.ContainingType != null)
                {
                    var toKey = CSharpQualifiedName.FromMethod(sym);
                    if (result.MethodIndex.TryGetValue(toKey, out var id))
                    {
                        toId = id;
                        confidence = Confidence.High;
                        evidence = "symbol-resolved";
                    }
                    else
                    {
                        // 类型对得上但是本项目之外的方法（DLL）→ 标记 Unknown
                        evidence = "external-symbol";
                    }
                }

                // 兜底：按方法名匹配
                if (toId == null)
                {
                    var name = (inv.Expression as MemberAccessExpressionSyntax)?.Name.Identifier.Text
                               ?? (inv.Expression as IdentifierNameSyntax)?.Identifier.Text
                               ?? (inv.Expression as GenericNameSyntax)?.Identifier.Text;
                    if (!string.IsNullOrEmpty(name))
                    {
                        var matches = result.MethodsByName(name!).ToList();
                        if (matches.Count == 1)
                        {
                            toId = matches[0].Id;
                            confidence = Confidence.Low;
                            evidence = "name-match-unique";
                        }
                        else if (matches.Count > 1)
                        {
                            // 多重载时跳到第一个同名同 arity（heuristic），标 Low
                            var arity = (inv.ArgumentList?.Arguments.Count) ?? 0;
                            var pick = matches.FirstOrDefault(m =>
                                CountParameters(m) == arity);
                            if (pick != null)
                            {
                                toId = pick.Id;
                                confidence = Confidence.Low;
                                evidence = $"name-match-arity({arity})";
                            }
                            else
                            {
                                evidence = "name-match-ambiguous";
                            }
                        }
                    }
                }

                if (toId == null || toId == fromId)
                {
                    if (confidence == Confidence.Unknown && toId == null)
                    {
                        // M2-4: 拿不到目标时仍 emit 一条 unknown edge，让 Edges.Call+Confidence.Unknown
                        // 反映出"调用图里有 N 条 unknown"，而不是 silently drop。
                        // 指向一个 sentinel node "_(unknown-call)"，独立创建以避开 self-loop。
                        result.UnknownCalls++;
                        var sinkId = result.EnsureUnknownSink();
                        result.Edges.Add(new RawEdge
                        {
                            Kind = EdgeKind.Calls,
                            FromNodeId = fromId!,
                            ToNodeId = sinkId,
                            Location = loc,
                            Confidence = Confidence.Unknown,
                            Evidence = evidence + "-unknown-target"
                        });
                    }
                    continue;
                }

                result.Edges.Add(new RawEdge
                {
                    Kind = EdgeKind.Calls,
                    FromNodeId = fromId!,
                    ToNodeId = toId!,
                    Location = loc,
                    Confidence = confidence,
                    Evidence = evidence
                });
            }

            // ---- CREATES：new T(...) ----
            foreach (var obj in root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>())
            {
                var sym = model.GetSymbolInfo(obj).Symbol as IMethodSymbol;
                var fromMethod = obj.FirstAncestorOrSelf<MethodDeclarationSyntax>();
                if (fromMethod == null || sym == null || sym.ContainingType == null) continue;
                if (!result.TryGetMethodFromDeclaration(model, fromMethod, out var fromId)) continue;

                var typeKey = CSharpQualifiedName.FromType(sym.ContainingType);
                var toId = result.TypesByName(typeKey).FirstOrDefault()?.Id;
                if (toId == null || toId == fromId) continue;

                result.Edges.Add(new RawEdge
                {
                    Kind = EdgeKind.Creates,
                    FromNodeId = fromId!,
                    ToNodeId = toId,
                    Location = SourceLocation.FromTree(tree, obj.Span),
                    Confidence = Confidence.High,
                    Evidence = "symbol-resolved"
                });
            }

            // ---- READS / WRITES：字段、属性 ----
            // (1) obj.field / obj.Property 这种 member access 形式
            foreach (var ma in root.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
            {
                if (ma.Parent is AssignmentExpressionSyntax assign
                    && assign.Left == ma)
                {
                    continue; // 由下面 Writes 单独处理
                }
                var sym = model.GetSymbolInfo(ma).Symbol;
                if (sym is IFieldSymbol fs)
                    EmitMemberAccess(result, model, ma, tree, ma.FirstAncestorOrSelf<MethodDeclarationSyntax>(), fs, EdgeKind.Reads);
                else if (sym is IPropertySymbol ps)
                    EmitMemberAccess(result, model, ma, tree, ma.FirstAncestorOrSelf<MethodDeclarationSyntax>(), ps, EdgeKind.Reads);
            }
            // (2) 简单 IdentifierName 形式（this._n 在裸用 _n 时是 IdentifierNameSyntax 而非 MemberAccess）
            foreach (var id in root.DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                // 跳过 MemberAccess 里作为 Name 出现的（已处理）
                if (id.Parent is MemberAccessExpressionSyntax) continue;
                // 跳过 AssignmentExpression 的左值（已处理 / 避免重复 Write）
                if (id.Parent is AssignmentExpressionSyntax assign && assign.Left == id) continue;
                // 跳过 GDScript-like 干扰：不要重复 DependsOn
                var sym = model.GetSymbolInfo(id).Symbol;
                if (sym is IFieldSymbol fs)
                    EmitMemberAccess(result, model, id, tree, id.FirstAncestorOrSelf<MethodDeclarationSyntax>(), fs, EdgeKind.Reads);
                else if (sym is IPropertySymbol ps)
                    EmitMemberAccess(result, model, id, tree, id.FirstAncestorOrSelf<MethodDeclarationSyntax>(), ps, EdgeKind.Reads);
            }
            foreach (var assign in root.DescendantNodes().OfType<AssignmentExpressionSyntax>())
            {
                if (assign.Left is MemberAccessExpressionSyntax left)
                {
                    var sym = model.GetSymbolInfo(left).Symbol;
                    if (sym is IFieldSymbol fs2)
                        EmitMemberAccess(result, model, assign, tree, assign.FirstAncestorOrSelf<MethodDeclarationSyntax>(), fs2, EdgeKind.Writes);
                    else if (sym is IPropertySymbol ps2)
                        EmitMemberAccess(result, model, assign, tree, assign.FirstAncestorOrSelf<MethodDeclarationSyntax>(), ps2, EdgeKind.Writes);
                }
                else if (assign.Left is IdentifierNameSyntax lid)
                {
                    // 裸字段赋值：_n = ...
                    var sym = model.GetSymbolInfo(lid).Symbol;
                    if (sym is IFieldSymbol fs2)
                        EmitMemberAccess(result, model, assign, tree, assign.FirstAncestorOrSelf<MethodDeclarationSyntax>(), fs2, EdgeKind.Writes);
                    else if (sym is IPropertySymbol ps2)
                        EmitMemberAccess(result, model, assign, tree, assign.FirstAncestorOrSelf<MethodDeclarationSyntax>(), ps2, EdgeKind.Writes);
                }
            }

            // ---- DEPENDS_ON：方法体里出现 type 引用 ----
            foreach (var tref in root.DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                // 跳过 MemberAccess / Assignment 的子节点（已被 Reads/Writes 处理或不算 type 引用）
                if (tref.Parent is MemberAccessExpressionSyntax) continue;
                if (tref.Parent is AssignmentExpressionSyntax a && a.Left == tref) continue;
                // 只对类型符号感兴趣（避免和上面 Reads 重复）
                var sym = model.GetSymbolInfo(tref).Symbol as INamedTypeSymbol;
                if (sym == null || sym.TypeKind == TypeKind.Pointer) continue;
                var fromMethod = tref.FirstAncestorOrSelf<MethodDeclarationSyntax>();
                if (fromMethod == null) continue;
                if (!result.TryGetMethodFromDeclaration(model, fromMethod, out var fromId)) continue;

                var typeKey = CSharpQualifiedName.FromType(sym);
                var toId = result.TypesByName(typeKey).FirstOrDefault()?.Id;
                if (toId == null || toId == fromId) continue;

                result.Edges.Add(new RawEdge
                {
                    Kind = EdgeKind.DependsOn,
                    FromNodeId = fromId!,
                    ToNodeId = toId,
                    Location = SourceLocation.FromTree(tree, tref.Span),
                    Confidence = Confidence.High,
                    Evidence = "symbol-resolved"
                });
            }

            // ---- 类型边 Inherits / Implements ----
            foreach (var td in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                var declared = model.GetDeclaredSymbol(td) as INamedTypeSymbol;
                if (declared == null) continue;
                var typeKey = CSharpQualifiedName.FromType(td, declared);
                var fromId = result.TypesByName(typeKey).FirstOrDefault()?.Id;
                if (fromId == null) continue;
                var base_ = declared.BaseType;
                if (base_ != null && base_.SpecialType != SpecialType.System_Object && base_.TypeKind != TypeKind.Error)
                {
                    var baseKey = CSharpQualifiedName.FromType(base_);
                    var toId = result.TypesByName(baseKey).FirstOrDefault()?.Id;
                    if (toId != null && toId != fromId)
                        result.Edges.Add(new RawEdge
                        {
                            Kind = EdgeKind.Inherits,
                            FromNodeId = fromId,
                            ToNodeId = toId,
                            Location = SourceLocation.FromTree(tree, td.Span),
                            Confidence = Confidence.High,
                            Evidence = "symbol-resolved"
                        });
                }
                var ifs = declared.AllInterfaces;
                if (ifs.IsDefault) ifs = System.Collections.Immutable.ImmutableArray<INamedTypeSymbol>.Empty;
                foreach (var iface in ifs)
                {
                    var ifaceKey = CSharpQualifiedName.FromType(iface);
                    var toId = result.TypesByName(ifaceKey).FirstOrDefault()?.Id;
                    if (toId != null && toId != fromId)
                        result.Edges.Add(new RawEdge
                        {
                            Kind = EdgeKind.Implements,
                            FromNodeId = fromId,
                            ToNodeId = toId,
                            Location = SourceLocation.FromTree(tree, td.Span),
                            Confidence = Confidence.High,
                            Evidence = "symbol-resolved"
                        });
                }
            }
        }

        result.Metrics["UnknownCalls"] = result.UnknownCalls;

        await Task.CompletedTask;

        // M2-4: 把 analyzer-level metrics 合并到返回结果，
        // 让上层 caller（RunStats / RunExplain）拿到精确的 unknown 计数
        return new LanguageAnalysisResult
        {
            Language = LanguageKind.CSharp,
            Nodes = result.AllNodes,
            Edges = result.Edges,
            SourceFiles = result.SourceFiles,
            Metrics = result.Metrics.Count > 0
                ? new Dictionary<string, int>(result.Metrics)
                : null
        };
    }

    private static CodeNode MakeProjectNode(string? projectRoot)
    {
        var root = projectRoot ?? "unknown";
        return new CodeNode
        {
            Id = IdFactory.Compute("Project", root),
            Kind = NodeKind.Project,
            Name = Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar)) ?? "project",
            FullName = root,
            FilePath = root,
            StartLine = 1,
            EndLine = 1
        };
    }

    private static int CountParameters(CodeNode m)
    {
        // CodeNode 没有 arity 字段；从 FullName 末尾推（方法签名含 "(...)"）
        var sig = m.Signature ?? "";
        var l = sig.IndexOf('(');
        var r = sig.IndexOf(')', l + 1);
        if (l < 0 || r < 0 || r <= l + 1) return 0;
        var inside = sig.Substring(l + 1, r - l - 1);
        if (string.IsNullOrWhiteSpace(inside)) return 0;
        // 简单按逗号计数（不处理嵌套泛型 / 数组，作为 arity heuristic）
        return inside.Split(',').Length;
    }

    private static void EmitMemberAccess(CSharpAnalysisCollector result, SemanticModel model,
        SyntaxNode location, SyntaxTree tree, MethodDeclarationSyntax? fromMethod,
        ISymbol memberSymbol, EdgeKind kind)
    {
        if (fromMethod == null || memberSymbol.ContainingType == null) return;
        if (!result.TryGetMethodFromDeclaration(model, fromMethod, out var fromId)) return;

        var typeKey = CSharpQualifiedName.FromType(memberSymbol.ContainingType);
        var memberName = memberSymbol.Name;
        var target = result.AllNodes.FirstOrDefault(n =>
            (n.Kind == NodeKind.Field || n.Kind == NodeKind.Property)
            && string.Equals(n.Name, memberName, StringComparison.Ordinal)
            && (n.FullName.StartsWith(typeKey, StringComparison.Ordinal)
                || n.FullName.StartsWith(typeKey + ".", StringComparison.Ordinal)));
        if (target == null || target.Id == fromId) return;

        result.Edges.Add(new RawEdge
        {
            Kind = kind,
            FromNodeId = fromId!,
            ToNodeId = target.Id,
            Location = SourceLocation.FromTree(tree, location.Span),
            Confidence = Confidence.High,
            Evidence = "symbol-resolved"
        });
    }

    private static int CountLines(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        int n = 1;
        foreach (var c in text) if (c == '\n') n++;
        return n;
    }

    /// <summary>优先尝试按 .csproj 加载；退化为纯 .cs 列表编译。</summary>
    private static Compilation BuildCompilation(string? projectRoot, List<string> files)
    {
        if (!string.IsNullOrEmpty(projectRoot) && Directory.Exists(projectRoot))
        {
            try
            {
                var csproj = Directory.EnumerateFiles(projectRoot, "*.csproj", SearchOption.TopDirectoryOnly).FirstOrDefault();
                if (csproj != null)
                {
                    // AIDe.Scanner.ProjectScanner 旧版 v0.1 的入口；v0.2 也兼容 .csproj 加载
                    var t = new AIDe.Scanner.ProjectScanner().LoadAsync(csproj).GetAwaiter().GetResult();
                    if (t.Compilation != null) return t.Compilation;
                }
            }
            catch { /* 退化继续 */ }
        }

        var trees = files
            .Where(File.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(p => CSharpSyntaxTree.ParseText(File.ReadAllText(p), path: p))
            .ToList();

        var refs = new List<MetadataReference>
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Console).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(System.Runtime.CompilerServices.RuntimeHelpers).Assembly.Location)
        };
        var sysCore = Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location) ?? "", "System.Runtime.dll");
        if (File.Exists(sysCore) && !refs.Any(r => r.Display?.Contains("System.Runtime.dll") == true))
            refs.Add(MetadataReference.CreateFromFile(sysCore));

        return CSharpCompilation.Create("AIDe.CSharpAdapter", trees, refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }
}

/// <summary>
/// v0.3 新增：统一的 C# 限定名生成器。
/// - 之前：MethodKeyUtil 用 MinimallyQualifiedFormat，SourceWalker 用 parent.FullName+"."+name
/// - 现在：全部走本类，Method/Type/Parameter 三类节点 join key 100% 一致
/// </summary>
internal static class CSharpQualifiedName
{
    /// <summary>把方法符号（含泛型参数化、嵌套类、匿名类型）转成稳定字符串。</summary>
    public static string FromMethod(IMethodSymbol sym)
    {
        var typePart = sym.ContainingType != null
            ? FromType(sym.ContainingType)
            : (sym.ContainingNamespace?.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat) ?? "");
        var name = sym.Name;
        return string.IsNullOrEmpty(typePart) ? name : $"{typePart}.{name}";
    }

    /// <summary>把类型符号（含泛型实例化、嵌套类）转成稳定字符串。</summary>
    public static string FromType(INamedTypeSymbol t)
    {
        var ns = t.ContainingNamespace;
        var nsPart = ns != null && !ns.IsGlobalNamespace
            ? ns.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)
            : "";
        var name = t.Name;
        return string.IsNullOrEmpty(nsPart) ? name : $"{nsPart}.{name}";
    }

    /// <summary>把类型声明（SyntaxNode）+ 它的 INamedTypeSymbol 转成稳定字符串。</summary>
    public static string FromType(TypeDeclarationSyntax td, INamedTypeSymbol sym)
        => FromType(sym);
}

/// <summary>
/// C# analyzer 内部的"快速查询 + 收集"容器。
/// 关键变更：MethodIndex 现在用 CSharpQualifiedName.FromMethod(symbol) 做 key；
/// TypesByName 也用 CSharpQualifiedName.FromType(symbol) 做 key —— 两套格式一致。
/// 同时把 Compilation 缓存进来，让 walker 也能拿 SemanticModel 解析类型限定名。
/// </summary>
internal sealed class CSharpAnalysisCollector
{
    private readonly Dictionary<string, CodeNode> _nodes = new(System.StringComparer.Ordinal);
    private readonly List<CodeNode> _nodesList = new();

    public List<SourceFileText> SourceFiles { get; } = new();
    public List<RawEdge> Edges { get; } = new();
    public Dictionary<string, int> Metrics { get; } = new(System.StringComparer.OrdinalIgnoreCase);
    public int UnknownCalls { get; set; }
    public Microsoft.CodeAnalysis.Compilation? Compilation { get; set; }

    /// <summary>key = CSharpQualifiedName.FromMethod(symbol)，value = node Id。</summary>
    public Dictionary<string, string> MethodIndex { get; } = new(System.StringComparer.Ordinal);
    private readonly Dictionary<string, List<CodeNode>> _methodsByName = new(System.StringComparer.Ordinal);
    private readonly Dictionary<string, List<CodeNode>> _typesByName = new(System.StringComparer.Ordinal);

    public IEnumerable<CodeNode> AllNodes => _nodesList;

    public void Add(CodeNode n)
    {
        if (_nodes.ContainsKey(n.Id)) return;
        _nodes[n.Id] = n;
        _nodesList.Add(n);

        if (n.Kind == NodeKind.Method || n.Kind == NodeKind.Constructor)
        {
            // 用 FullName 当 key（与 CSharpQualifiedName.FromMethod 输出对齐）
            if (!MethodIndex.ContainsKey(n.FullName)) MethodIndex[n.FullName] = n.Id;
            if (!_methodsByName.TryGetValue(n.Name, out var l)) { l = new(); _methodsByName[n.Name] = l; }
            l.Add(n);
        }
        else if (n.Kind == NodeKind.Class || n.Kind == NodeKind.Interface || n.Kind == NodeKind.Struct || n.Kind == NodeKind.Enum)
        {
            if (!_typesByName.TryGetValue(n.FullName, out var l)) { l = new(); _typesByName[n.FullName] = l; }
            l.Add(n);
        }
    }

    public IEnumerable<CodeNode> MethodsByName(string name) => _methodsByName.TryGetValue(name, out var l) ? l : System.Array.Empty<CodeNode>();
    public IEnumerable<CodeNode> TypesByName(string name) => _typesByName.TryGetValue(name, out var l) ? l : System.Array.Empty<CodeNode>();

    /// <summary>从方法声明 + SemanticModel 反查它的 Id（统一用 CSharpQualifiedName）。</summary>
    public bool TryGetMethodFromDeclaration(SemanticModel model, MethodDeclarationSyntax method, out string? id)
    {
        id = null;
        var sym = model.GetDeclaredSymbol(method) as IMethodSymbol;
        if (sym == null) return false;
        var key = CSharpQualifiedName.FromMethod(sym);
        return MethodIndex.TryGetValue(key, out id);
    }

    /// <summary>让 walker 也能拿 SemanticModel（统一 FullName 需要）。</summary>
    public SemanticModel? GetSemanticModel(SyntaxTree tree)
        => Compilation?.GetSemanticModel(tree);

    /// <summary>M2-4: 拿不到目标的 invocation 统一指向这个 sentinel node。
    /// 创建一次后保持稳定 Id，所有 unknown 边都汇聚到它。</summary>
    private string? _unknownSinkId;
    public string EnsureUnknownSink()
    {
        if (_unknownSinkId != null) return _unknownSinkId;
        var sink = new CodeNode
        {
            Id = IdFactory.Compute("Sentinel", "unknown-call-target"),
            Kind = NodeKind.Unknown,
            Name = "_(unknown-call)",
            FullName = "_(unknown-call)",
            FilePath = string.Empty,
            StartLine = 0,
            EndLine = 0
        };
        // 直接放进 nodes dict，绕开 MethodIndex / TypesByName 索引
        if (!_nodes.ContainsKey(sink.Id))
        {
            _nodes[sink.Id] = sink;
            _nodesList.Add(sink);
        }
        _unknownSinkId = sink.Id;
        return sink.Id;
    }
}

/// <summary>给 walker 复用：声明方法的全限定名 Key。</summary>
internal static class MethodKeyUtil
{
    // 兼容旧调用：仍暴露 KeyFromDeclaration，但底层走 CSharpQualifiedName
    public static string? KeyFromDeclaration(SemanticModel model, MethodDeclarationSyntax method)
    {
        var sym = model.GetDeclaredSymbol(method) as IMethodSymbol;
        return sym == null ? null : CSharpQualifiedName.FromMethod(sym);
    }
}

/// <summary>把 v0.1 TestScanner 的判定 + 添加逻辑搬到这里。
/// v0.3 M3: 扩展正则以覆盖 Selftest.* / V6xx_* / RunTestLevel* / RunLevel* 等命名约定。</summary>
internal static class TestUtil
{
    /// <summary>
    /// 判定名称是否符合"测试方法"约定：
    ///   - SelfTest / Selftest 前缀
    ///   - ^Tests / ^Test_ / ^Test[A-Z] 前缀（"Test" 后面紧跟大写或下划线）
    ///   - (?<![A-Za-z])(Tests|Test|SelfTest)$ 后缀（单词边界，避免 NotATest 误中）
    ///   - V\d{2,}_* 前缀（StructNN 自我测试约定）
    ///   - RunTest* / RunLevel* / TestRun* 前缀
    /// </summary>
    public static bool MatchesConvention(string s)
        => System.Text.RegularExpressions.Regex.IsMatch(
            s ?? "",
            @"(^SelfTest|^Selftest"
            + @"|^Tests"
            + @"|^Test_"   // Test_xxx
            + @"|^Test[A-Z]"   // TestXxx / TestSomething（避免 TestFoo 拼写错误误中）
            + @"|(?<![A-Za-z])(Tests|Test|SelfTest)$"
            + @"|^V\d{2,}_"
            + @"|^RunTest"
            + @"|^RunLevel"
            + @"|^TestRun"
            + @")");

    public static bool IsTestMethod(MethodDeclarationSyntax method, string filePath)
    {
        foreach (var attrList in method.AttributeLists)
            foreach (var attr in attrList.Attributes)
            {
                var n = attr.Name.ToString();
                if (n == "Fact" || n == "Test" || n == "TestMethod" || n == "TestCase"
                    || n == "Xunit.Fact" || n == "NUnit.Framework.Test"
                    || n == "Microsoft.VisualStudio.TestTools.UnitTesting.TestMethod")
                    return true;
            }
        var fileName = Path.GetFileNameWithoutExtension(filePath) ?? "";
        var declaringType = method.FirstAncestorOrSelf<TypeDeclarationSyntax>();
        var declaringName = declaringType?.Identifier.Text ?? "";
        return MatchesConvention(fileName) || MatchesConvention(declaringName) || MatchesConvention(method.Identifier.Text);
    }

    public static void AddTestNode(CSharpAnalysisCollector c, string filePath, MethodDeclarationSyntax method)
    {
        var declaringType = method.FirstAncestorOrSelf<TypeDeclarationSyntax>();
        var typeName = declaringType?.Identifier.Text ?? "Unknown";
        var fullName = $"{typeName}.{method.Identifier.Text}";
        var id = IdFactory.Compute("Test", fullName, filePath, method.ParameterList.ToString());
        var s = method.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
        var e = method.GetLocation().GetLineSpan().EndLinePosition.Line + 1;
        var node = new CodeNode
        {
            Id = id,
            Kind = NodeKind.Test,
            Name = method.Identifier.Text,
            FullName = fullName,
            FilePath = filePath,
            StartLine = s,
            EndLine = e,
            ParentId = null,
            Signature = $"{method.Identifier.Text}({method.ParameterList})"
        };
        node.Metadata["TestTarget"] = ResolveTestTarget(method.Identifier.Text, typeName) ?? "Unknown";
        node.Metadata["Source"] = "CSharpAnalyzer";
        c.Add(node);
    }

    private static string? ResolveTestTarget(string methodName, string declaringType)
    {
        if (methodName.StartsWith("Test_", System.StringComparison.Ordinal))
        {
            var body = methodName.Substring(5);
            var parts = body.Split('_');
            if (parts.Length >= 1 && !string.IsNullOrWhiteSpace(parts[0])) return parts[0];
        }
        if (methodName.StartsWith("SelfTest_", System.StringComparison.Ordinal))
        {
            var body = methodName.Substring("SelfTest_".Length);
            var parts = body.Split('_');
            if (parts.Length >= 1 && !string.IsNullOrWhiteSpace(parts[0])) return parts[0];
        }
        if (declaringType.StartsWith("Test", System.StringComparison.Ordinal)
            && declaringType.Length > 4 && char.IsUpper(declaringType[4]))
            return declaringType.Substring(4);
        return null;
    }
}

/// <summary>
/// C# Source walker：扫类型 + 成员节点；边由 AnalyzeAsync 单独做。
/// 关键变更：用 CSharpQualifiedName.FromType(sym) 生成 FullName，跟 MethodKeyUtil 输出对齐。
/// </summary>
internal sealed class CSharpSourceWalker : CSharpSyntaxWalker
{
    private readonly CSharpAnalysisCollector _c;
    private readonly SyntaxTree _tree;
    private readonly CodeNode _fileNode;
    private readonly Stack<CodeNode> _stack = new();

    public CSharpSourceWalker(CSharpAnalysisCollector c, SyntaxTree tree, CodeNode fileNode)
    {
        _c = c; _tree = tree; _fileNode = fileNode; _stack.Push(fileNode);
    }

    private CodeNode? Peek() => _stack.Count == 0 ? null : _stack.Peek();
    private static int S(SyntaxNode n) => n.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
    private static int E(SyntaxNode n) => n.GetLocation().GetLineSpan().EndLinePosition.Line + 1;

    private static AccessModifier Tr(SyntaxTokenList m)
    {
        if (m.Any(SyntaxKind.PublicKeyword)) return AccessModifier.Public;
        if (m.Any(SyntaxKind.InternalKeyword)) return AccessModifier.Internal;
        if (m.Any(SyntaxKind.ProtectedKeyword)) return AccessModifier.Protected;
        if (m.Any(SyntaxKind.PrivateKeyword)) return AccessModifier.Private;
        return AccessModifier.Unknown;
    }

    public override void VisitNamespaceDeclaration(NamespaceDeclarationSyntax n)
    {
        var fullName = n.Name.ToString();
        var node = new CodeNode { Id = IdFactory.Compute("Namespace", _tree.FilePath, fullName), Kind = NodeKind.Namespace, Name = fullName, FullName = fullName, FilePath = _tree.FilePath, StartLine = S(n), EndLine = E(n), ParentId = Peek()?.Id };
        _c.Add(node); _stack.Push(node); base.VisitNamespaceDeclaration(n); _stack.Pop();
    }

    public override void VisitFileScopedNamespaceDeclaration(FileScopedNamespaceDeclarationSyntax n)
    {
        var fullName = n.Name.ToString();
        var node = new CodeNode { Id = IdFactory.Compute("Namespace", _tree.FilePath, fullName), Kind = NodeKind.Namespace, Name = fullName, FullName = fullName, FilePath = _tree.FilePath, StartLine = S(n), EndLine = E(n), ParentId = Peek()?.Id };
        _c.Add(node); _stack.Push(node); base.VisitFileScopedNamespaceDeclaration(n); _stack.Pop();
    }

    public override void VisitEnumDeclaration(EnumDeclarationSyntax n)
    {
        var parent = Peek();
        // 通过 SemanticModel 拿符号以得到 nested type 的完整限定名
        var sem = _c.GetSemanticModel(_tree);
        var sym = sem?.GetDeclaredSymbol(n) as INamedTypeSymbol;
        var fullName = sym != null
            ? CSharpQualifiedName.FromType(sym)
            : Compose(parent, n.Identifier.Text);
        var node = new CodeNode { Id = IdFactory.Compute("Type", fullName, _tree.FilePath, NodeKind.Enum.ToString()), Kind = NodeKind.Enum, Name = n.Identifier.Text, FullName = fullName, FilePath = _tree.FilePath, StartLine = S(n), EndLine = E(n), ParentId = parent?.Id, Access = Tr(n.Modifiers) };
        _c.Add(node); _stack.Push(node); base.VisitEnumDeclaration(n); _stack.Pop();
    }

    public override void VisitClassDeclaration(ClassDeclarationSyntax n) => VisitType(n, NodeKind.Class);
    public override void VisitInterfaceDeclaration(InterfaceDeclarationSyntax n) => VisitType(n, NodeKind.Interface);
    public override void VisitStructDeclaration(StructDeclarationSyntax n) => VisitType(n, NodeKind.Struct);
    public override void VisitRecordDeclaration(RecordDeclarationSyntax n)
        => VisitType(n, n.IsKind(SyntaxKind.RecordStructDeclaration) ? NodeKind.Struct : NodeKind.Class);

    private void VisitType(TypeDeclarationSyntax n, NodeKind kind)
    {
        var parent = Peek();
        var sem = _c.GetSemanticModel(_tree);
        var sym = sem?.GetDeclaredSymbol(n) as INamedTypeSymbol;
        var fullName = sym != null
            ? CSharpQualifiedName.FromType(sym)
            : Compose(parent, n.Identifier.Text);
        var node = new CodeNode { Id = IdFactory.Compute("Type", fullName, _tree.FilePath, kind.ToString()), Kind = kind, Name = n.Identifier.Text, FullName = fullName, FilePath = _tree.FilePath, StartLine = S(n), EndLine = E(n), ParentId = parent?.Id, Access = Tr(n.Modifiers) };
        _c.Add(node); _stack.Push(node);
        foreach (var ch in n.ChildNodes())
        {
            if (ch is NamespaceDeclarationSyntax ns) VisitNamespaceDeclaration(ns);
            else if (ch is FileScopedNamespaceDeclarationSyntax fsn) VisitFileScopedNamespaceDeclaration(fsn);
            else if (ch is ClassDeclarationSyntax cls) VisitClassDeclaration(cls);
            else if (ch is InterfaceDeclarationSyntax ifs) VisitInterfaceDeclaration(ifs);
            else if (ch is StructDeclarationSyntax st) VisitStructDeclaration(st);
            else if (ch is EnumDeclarationSyntax en) VisitEnumDeclaration(en);
            else if (ch is RecordDeclarationSyntax rec) VisitRecordDeclaration(rec);
            else if (ch is MethodDeclarationSyntax md) VisitMethodDeclaration(md);
            else if (ch is ConstructorDeclarationSyntax ctor) VisitConstructorDeclaration(ctor);
            else if (ch is PropertyDeclarationSyntax pr) VisitPropertyDeclaration(pr);
            else if (ch is FieldDeclarationSyntax fd) VisitFieldDeclaration(fd);
        }
        _stack.Pop();
    }

    public override void VisitMethodDeclaration(MethodDeclarationSyntax n)
    {
        var parent = Peek();
        var sig = $"{n.Identifier.Text}({n.ParameterList}) : {n.ReturnType}";
        var sem = _c.GetSemanticModel(_tree);
        var sym = sem?.GetDeclaredSymbol(n) as IMethodSymbol;
        var fullName = sym != null
            ? CSharpQualifiedName.FromMethod(sym)
            : Compose(parent, n.Identifier.Text);
        var id = IdFactory.Compute("Method", fullName, _tree.FilePath, sig, "Method");
        var node = new CodeNode { Id = id, Kind = NodeKind.Method, Name = n.Identifier.Text, FullName = fullName, FilePath = _tree.FilePath, StartLine = S(n), EndLine = E(n), ParentId = parent?.Id, Signature = sig, Access = Tr(n.Modifiers) };
        _c.Add(node);
        int ord = 0;
        foreach (var p in n.ParameterList.Parameters)
        {
            ord++;
            var pfull = $"{fullName}::{p.Identifier.Text}#{ord}";
            var pn = new CodeNode { Id = IdFactory.Compute("Parameter", pfull, _tree.FilePath), Kind = NodeKind.Parameter, Name = p.Identifier.Text, FullName = pfull, FilePath = _tree.FilePath, StartLine = S(p), EndLine = E(p), ParentId = id, Signature = $"{p.Identifier.Text} : {p.Type}" };
            pn.Metadata["ParameterType"] = p.Type?.ToString() ?? "Unknown";
            _c.Add(pn);
        }
        base.VisitMethodDeclaration(n);
    }

    public override void VisitConstructorDeclaration(ConstructorDeclarationSyntax n)
    {
        var parent = Peek();
        var sig = $"{n.Identifier.Text}({n.ParameterList})";
        var sem = _c.GetSemanticModel(_tree);
        var sym = sem?.GetDeclaredSymbol(n) as IMethodSymbol;
        var fullName = sym != null
            ? CSharpQualifiedName.FromMethod(sym!)
            : Compose(parent, n.Identifier.Text);
        var node = new CodeNode { Id = IdFactory.Compute("Method", fullName, _tree.FilePath, sig, "Constructor"), Kind = NodeKind.Constructor, Name = n.Identifier.Text, FullName = fullName, FilePath = _tree.FilePath, StartLine = S(n), EndLine = E(n), ParentId = parent?.Id, Signature = sig, Access = Tr(n.Modifiers) };
        _c.Add(node);
        base.VisitConstructorDeclaration(n);
    }

    public override void VisitPropertyDeclaration(PropertyDeclarationSyntax n)
    {
        var parent = Peek();
        var sem = _c.GetSemanticModel(_tree);
        var sym = sem?.GetDeclaredSymbol(n) as IPropertySymbol;
        var fullName = sym != null && sym.ContainingType != null
            ? $"{CSharpQualifiedName.FromType(sym.ContainingType)}.{n.Identifier.Text}"
            : Compose(parent, n.Identifier.Text);
        var node = new CodeNode { Id = IdFactory.Compute("Property", fullName, _tree.FilePath, Tr(n.Modifiers).ToString()), Kind = NodeKind.Property, Name = n.Identifier.Text, FullName = fullName, FilePath = _tree.FilePath, StartLine = S(n), EndLine = E(n), ParentId = parent?.Id, Access = Tr(n.Modifiers), Signature = $"{n.Identifier.Text} : {n.Type}" };
        _c.Add(node);
        base.VisitPropertyDeclaration(n);
    }

    public override void VisitFieldDeclaration(FieldDeclarationSyntax n)
    {
        var parent = Peek();
        var sem = _c.GetSemanticModel(_tree);
        foreach (var v in n.Declaration.Variables)
        {
            var sym = sem?.GetDeclaredSymbol(v) as IFieldSymbol;
            var fullName = sym != null && sym.ContainingType != null
                ? $"{CSharpQualifiedName.FromType(sym.ContainingType)}.{v.Identifier.Text}"
                : Compose(parent, v.Identifier.Text);
            var node = new CodeNode { Id = IdFactory.Compute("Field", fullName, _tree.FilePath, Tr(n.Modifiers).ToString()), Kind = NodeKind.Field, Name = v.Identifier.Text, FullName = fullName, FilePath = _tree.FilePath, StartLine = S(v), EndLine = E(v), ParentId = parent?.Id, Access = Tr(n.Modifiers), Signature = $"{v.Identifier.Text} : {n.Declaration.Type}" };
            _c.Add(node);
        }
        base.VisitFieldDeclaration(n);
    }

    private static string Compose(CodeNode? p, string n)
        => p == null || string.IsNullOrEmpty(p.FullName) ? n : $"{p.FullName}.{n}";
}
