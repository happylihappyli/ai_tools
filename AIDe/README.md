# AIDe — AI Decomposition Engine (CLI, v0.3)

AIDe 不是让 AI 一次性理解整个代码库。

AIDe 首先建立代码结构图，自动拆解模块，追踪调用、依赖和影响范围，
然后生成适合 AI 诊断的最小上下文。

## Build

```
dotnet build AIDe.sln
```

## Run

```
aide scan        <path>      # Path = dir | .csproj | .gd | .cpp | ... (auto-detect)
aide languages   <path>      # Show detected language statistics (excludes bin/obj/.aide/.git)
aide stats       <path>      # Architecture statistics
aide modules     <path>      # List detected modules
aide inspect     <path> <node>
aide impact      <path> <node> [--radius N] [--full]
aide context     <path> <node> [--radius N]
aide explain     <path>      # High-level architecture summary
```

或用 dotnet run：

```
dotnet run --project src\AIDe\AIDe.csproj -- scan <path>
dotnet run --project src\AIDe\AIDe.csproj -- stats <path>
... 等等
```

## v0.3 变化

- **修通 call graph**：v0.2 实测 C# 项目 Edges.Call=0（根因是 MethodKeyUtil 和 SourceWalker 的 FullName 格式不一致）。v0.3 统一走 `CSharpQualifiedName.From(symbol)`，StructNN 38 files / 512 methods → Edges.Call=5560 + Edges.Unknown=5086（dynamic 调用显式落到 sentinel 节点 `_(unknown-call)`）。
- **零值拒绝**：RunStats / RunExplain / RunModules 的 Top hubs / High Impact / High Coupling 在零值时显式打印 `(no callers detected — call graph may be unavailable)` 而不是显示一堆 `(in=0)` 的假 hubs。
- **Tests 识别精度提升**：扩展正则（`^V\d{2,}_` / `^RunTest` / `^RunLevel` / `^Test[A-Z]`）+ 单词边界后缀（`(?<![A-Za-z])Test$`），避免 `NotATest` / `GraphControl.HitTest` 等业务方法误识别成 Test。
- **Module 切分**：M3 加防御性合并 — 单成员 module（典型 nested type noise）若 namespace 与兄弟 module 相同，自动并入。

## Known Limitations（v0.3）

- **local function / nested local**：Roslyn `MethodDeclarationSyntax` 不递归扫描 local functions，所以反编译产物（如 ilspycmd 把顶级 method 反编译成 local function）会被 AIDe 漏识别。StructNN 实际有 ~1300 个 test，但 AIDe 只能识别 ~19 个顶级 test method（其余都在 local function 里）。
- **dynamic 调用**：所有 `dynamic d.Method()` 形式都会落到 sentinel `_(unknown-call)`，并在 metrics 报 `UnknownCalls`。
- **coupling 计算**：当前 CouplingOut 只算 Call 边；Reads/Writes/Creates/DependsOn 也会产生跨模块边但还没纳入。
- **不会跑 `dotnet build`**：Selftest/单元测试的实际执行靠用户自己跑；AIDe 只做静态分析。

## Output

在被分析项目根目录下写入 `.aide/`：

```
.aide/
├── graph.json         # 全图（节点 + 边）
├── nodes.json         # 只含节点
├── edges.json         # 只含边
├── modules.json       # 自动检测的模块
├── metrics.json       # 统计（Files / Classes / Tests / Edges.Call 等 23 项）
├── architecture.md    # 人类可读的架构概览
└── context/<name>__<timestamp>.md   # 每次 context 命令的输出（v0.3 加时间戳避免覆盖）
```

`.aide/` 可以随时删除，下次扫描会重新生成。建议在项目的 `.gitignore` 中加入：

```
.aide/
```

AIDe 不会自动修改你的 `.gitignore`。

## 设计原则

1. 只读分析（不修改源、不跑项目、不联外网）
2. 静态分析得到事实，语义解释留给 AI
3. 所有事实可追溯到具体文件 + 行号
4. Node / Edge Id 通过 SHA1 内容哈希得到，重扫幂等
5. 拿不到的关系显式记 Unknown（v0.3 起通过 sentinel 节点 `_(unknown-call)` 显式落库，不再 silent drop）
