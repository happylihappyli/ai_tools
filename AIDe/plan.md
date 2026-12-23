# AIDe v0.1 开发任务

你现在开始开发一个新的 C#/.NET 工具：

**项目名称：AIDe**

全称：

**AI Decomposition Engine**

第一阶段产品：

**AIDe Code**

核心目标：

> AIDe 不负责替 AI 写代码，而负责把复杂代码系统自动拆解、建立结构关系、缩小问题范围，并生成适合 AI 诊断的最小上下文。

以后我会把 AIDe 输出的诊断信息直接提供给 AI，让 AI 不再需要从整个代码库重新扫描，而是基于 AIDe 提供的结构、关系、影响范围和源码片段进行分析。

---

# 一、第一原则

严格遵守以下原则：

1. 第一版只做只读分析。
2. 禁止修改用户源代码。
3. 禁止自动重构。
4. 禁止自动修复 Bug。
5. 禁止自动插入日志。
6. 不依赖大模型完成基础代码解析。
7. 能通过确定性静态分析得到的信息，不允许让 AI 猜。
8. AI 只负责高层语义解释，不负责替代代码结构分析器。
9. 所有分析结果必须可以追溯到具体文件、类型、方法和行号。
10. AIDe 自己必须尽可能简单、稳定、可测试。

第一版的核心不是“智能”，而是：

> **可靠地建立代码系统地图。**

---

# 二、技术要求

使用：

* C#
* .NET 8
* 首先支持 Windows
* CLI 程序
* 不需要 GUI
* 不需要数据库
* 不需要网络
* 不需要 AI API

第一版优先使用 .NET 自带能力和成熟的 C# 编译器 API。

如果项目是 C#：

优先使用 Roslyn 分析：

* Microsoft.CodeAnalysis
* Microsoft.CodeAnalysis.CSharp
* Microsoft.CodeAnalysis.MSBuild

不要自己写 C# 语法解析器。

---

# 三、项目结构

创建：

```text
AIDe/
│
├── AIDe.sln
│
├── src/
│   └── AIDe/
│       ├── Program.cs
│       │
│       ├── Model/
│       │   ├── CodeNode.cs
│       │   ├── CodeEdge.cs
│       │   ├── CodeGraph.cs
│       │   ├── SourceLocation.cs
│       │   ├── Module.cs
│       │   └── AnalysisResult.cs
│       │
│       ├── Scanner/
│       │   ├── ProjectScanner.cs
│       │   ├── SourceScanner.cs
│       │   └── TestScanner.cs
│       │
│       ├── Graph/
│       │   ├── GraphBuilder.cs
│       │   ├── CallGraphBuilder.cs
│       │   ├── TypeGraphBuilder.cs
│       │   └── DependencyGraphBuilder.cs
│       │
│       ├── Analysis/
│       │   ├── ComplexityAnalyzer.cs
│       │   ├── ModuleDetector.cs
│       │   ├── ImpactAnalyzer.cs
│       │   └── BoundaryAnalyzer.cs
│       │
│       ├── Context/
│       │   ├── ModuleContextBuilder.cs
│       │   ├── ImpactContextBuilder.cs
│       │   └── MarkdownContextWriter.cs
│       │
│       └── Output/
│           ├── JsonWriter.cs
│           └── ReportWriter.cs
│
├── tests/
│   └── AIDe.Tests/
│
└── README.md
```

不要为了“未来可能需要”提前增加大量目录。

---

# 四、第一版必须实现的核心对象

## 1. CodeNode

至少支持：

```text
Project
File
Namespace
Class
Interface
Struct
Enum
Method
Constructor
Property
Field
Parameter
Test
```

每个 Node 至少具有：

```text
Id
Kind
Name
FullName
FilePath
StartLine
EndLine
ParentId
```

Node ID 必须稳定。

同一份代码重复扫描时，如果源码没有发生变化，不应该随机产生新的 ID。

---

# 五、CodeEdge

第一版只实现：

```text
CALLS
READS
WRITES
CREATES
RETURNS
DEPENDS_ON
INHERITS
IMPLEMENTS
```

结构：

```text
FromNodeId
ToNodeId
Kind
SourceLocation
```

如果无法确定关系：

不要猜。

宁可：

```text
Unknown
```

也不要生成错误关系。

---

# 六、建立 CodeGraph

最终形成：

```text
CodeGraph

Nodes[]
Edges[]
```

例如：

```text
Validator.Validate
        |
       CALLS
        ↓
StructuralValidator.Validate
        |
       CALLS
        ↓
SemanticValidator.Validate
```

同时可以表示：

```text
CandidateGenerator
       |
    CREATES
       ↓
Candidate
```

以及：

```text
Validator
    |
 READS
    ↓
Candidate
```

---

# 七、扫描流程

执行：

```bash
aide scan path/to/project
```

如果输入：

```text
StructNN.csproj
```

首先：

1. 加载 `.csproj`
2. 建立 Roslyn Compilation
3. 获取所有源码文件
4. 获取 Namespace
5. 获取 Type
6. 获取 Method
7. 获取 Property
8. 获取 Field
9. 获取 Parameter
10. 获取 Test
11. 分析调用关系
12. 分析类型关系
13. 分析基本读写关系
14. 建立 CodeGraph

不要运行用户程序。

不要修改项目。

---

# 八、输出目录

在被分析项目旁边生成：

```text
.aide/
```

例如：

```text
StructNN/
├── StructNN.csproj
├── ...
└── .aide/
    ├── graph.json
    ├── nodes.json
    ├── edges.json
    ├── modules.json
    ├── metrics.json
    └── architecture.md
```

`.aide` 必须可以删除。

它是：

> 分析缓存，不是源代码的一部分。

建议默认加入：

```text
.aide/
```

到 `.gitignore`，但不要自动修改用户的 `.gitignore`。

只在 README 中说明。

---

# 九、CLI 命令

第一版至少实现：

```bash
aide scan <project>
```

```bash
aide stats <project>
```

```bash
aide modules <project>
```

```bash
aide inspect <project> <node>
```

```bash
aide impact <project> <node> [--radius N]
```

```bash
aide context <project> <node> [--radius N]
```

---

# 十、scan

例如：

```bash
aide scan StructNN.csproj
```

输出：

```text
AIDe v0.1

Scanning:
    StructNN.csproj

Files:
    83

Types:
    146

Methods:
    927

Tests:
    1065

Nodes:
    2381

Edges:
    7412

Call relations:
    3821

Type relations:
    917

Scan completed.

Output:
    .aide/
```

---

# 十一、stats

例如：

```bash
aide stats StructNN.csproj
```

输出：

```text
AIDe Architecture Statistics

Files:       83
Classes:     124
Interfaces:   12
Methods:     927
Tests:       1065

Nodes:       2381
Edges:       7412

Top dependency hubs:

1. Validator
2. SemanticGraph
3. Entity
4. Mention
5. Reference
```

不要做“最好/最差”之类的主观评价。

这里只显示客观指标。

---

# 十二、ModuleDetector

第一版自动模块发现必须是：

> 图结构 + 目录结构 + 类型关系 + 调用关系

综合分析。

不要直接：

```text
一个文件 = 一个模块
```

也不要：

```text
一个 namespace = 一个模块
```

模块应该尽可能满足：

```text
内部连接较多
外部连接较少
```

计算至少两个指标：

```text
Cohesion
Coupling
```

定义要简单透明。

例如：

```text
Cohesion =
模块内部关系数 /
模块全部关系数
```

```text
Coupling =
跨模块关系数
```

第一版不需要复杂图算法。

可以先使用简单的图聚类/连通组件/贪心合并方法。

最重要的是：

> ModuleDetector 必须输出“为什么这些节点属于同一模块”的依据。

例如：

```text
Module: Reference

Members:
    ReferenceAnalyzer
    Reference
    ReferenceResolver

Reason:
    High internal call density
    Shared type dependencies
    Same namespace
    Low external coupling
```

---

# 十三、模块不是永久事实

模块检测结果必须允许：

```text
Detected
```

而不是：

```text
AbsoluteTruth
```

因为代码架构可能存在人为设计边界。

因此：

```text
modules.json
```

中记录：

```text
moduleId
name
members
cohesion
coupling
evidence
```

以后可以允许人工修改模块名称和边界。

第一版暂时不实现编辑功能，但数据结构必须为以后保留空间。

---

# 十四、ImpactAnalyzer

这是 AIDe 非常重要的功能。

例如：

```bash
aide impact StructNN.csproj ReferenceAnalyzer --radius 3
```

结果：

```text
Target:
    ReferenceAnalyzer

Radius:
    3

Upstream:
    MentionResolver
    EntityResolver
    SemanticParser

Target:
    ReferenceAnalyzer

Downstream:
    ReferenceValidator
    SemanticValidator
    StructureLearningEngine
```

必须区分：

```text
UPSTREAM
DOWNSTREAM
```

不要只输出一个混合列表。

---

# 十五、影响范围必须保留路径

例如：

```text
ReferenceAnalyzer
    ↑
MentionResolver
    ↑
SemanticParser
```

不要只说：

```text
SemanticParser affected
```

而应该给：

```text
SemanticParser
    → MentionResolver
    → ReferenceAnalyzer
```

这样以后 AI 才能进行因果链分析。

---

# 十六、Context Builder

这是 v0.1 最终要交付给 AI 的东西。

执行：

```bash
aide context StructNN.csproj ReferenceAnalyzer --radius 3
```

生成：

```text
.aide/context/ReferenceAnalyzer.md
```

内容至少包括：

```text
# AIDe Analysis Context

## Target

ReferenceAnalyzer

## Responsibility

...

## Source Location

ReferenceAnalyzer.cs
lines 42-183

## Inputs

...

## Outputs

...

## Upstream

...

## Downstream

...

## Reads

...

## Writes

...

## Calls

...

## Called By

...

## Related Tests

...

## Module

Reference

## Impact Radius

3

## Relevant Source

...
```

---

# 十七、源码上下文不能无限扩大

这是 AIDe 的核心设计之一。

Context Builder 必须：

> 只输出与目标有关的最小源码集合。

优先级：

```text
1. Target 方法
2. Target 所在 Class
3. 直接调用者
4. 直接被调用者
5. 相关类型定义
6. 相关测试
7. Radius 范围内其他节点
```

不要把整个文件无脑复制进去。

如果源码太大：

```text
完整方法
+
相关定义
+
必要上下文
```

而不是整个项目。

---

# 十八、Context 必须标注“证据来源”

例如：

```text
[STATIC]
CALLS:
    Validator.Validate → StructuralValidator.Validate

[STATIC]
READS:
    Validator.Validate → Candidate.State

[SOURCE]
Validator.cs:42-87

[TEST]
SelfTest.cs:1023-1047
```

以后 AI 可以明确区分：

```text
确定事实
```

和：

```text
AI 推断
```

这是非常重要的。

---

# 十九、禁止 AIDe 自己进行语义幻觉

例如代码：

```csharp
candidate.Score = x;
```

AIDe 可以确定：

```text
WRITES candidate.Score
```

但是不能自行说：

```text
candidate.Score 表示候选位置质量
```

除非源码名称、注释或明确结构支持这一解释。

第一版原则：

> **静态分析得到事实，语义解释留给 AI。**

---

# 二十、测试扫描

识别常见测试：

```text
[Fact]
[Test]
[TestMethod]
[TestCase]
```

以及项目中明显的：

```text
SelfTest
Tests
Test_
```

测试 Node 必须关联被测试代码。

如果无法确定：

不要猜。

记录：

```text
TestTarget = Unknown
```

---

# 二十一、稳定性要求

同一个项目连续执行：

```bash
aide scan
```

两次。

如果源代码没有变化：

```text
graph.json
```

中的 Node ID 和 Edge ID 必须稳定。

这是后续增量分析的基础。

---

# 二十二、增量扫描暂时不实现，但设计必须允许

以后要支持：

```text
第一次：
1000 个文件

第二次：
只修改了 3 个文件

AIDe：
只重新分析相关部分
```

因此 Node 必须保留：

```text
SourceHash
```

File 必须保留：

```text
FileHash
```

---

# 二十三、不要做 AI API

v0.1 暂时：

```text
没有 OpenAI API
没有模型调用
没有网络
```

原因：

AIDe 首先必须证明：

> “自动拆解本身有价值。”

以后可以增加：

```text
AIDe
 ↓
Context
 ↓
AI Adapter
 ↓
OpenAI / Claude / 本地模型 / 其他 Agent
```

AI Adapter 必须作为未来独立层。

---

# 二十四、README 必须说明产品定位

README 开头明确写：

```text
AIDe
AI Code Decomposition Engine

AIDe does not try to understand an entire codebase at once.

It decomposes software into structured, traceable analysis units,
then generates minimal context for AI-assisted diagnosis.
```

中文：

```text
AIDe 不是让 AI 一次性理解整个代码库。

AIDe 首先建立代码结构图，
自动拆解模块，
追踪调用、依赖和影响范围，
然后生成适合 AI 诊断的最小上下文。
```

---

# 二十五、第一版验收标准

必须用一个真实 C# 项目测试。

优先使用 StructNN。

验收至少包括：

### Test A

能够加载 `.csproj`。

### Test B

能够发现：

```text
File
Class
Method
Property
Field
Test
```

### Test C

能够发现：

```text
A → CALLS → B
```

### Test D

能够发现基本：

```text
INHERITS
IMPLEMENTS
CREATES
RETURNS
```

### Test E

生成：

```text
graph.json
```

### Test F

自动产生模块。

### Test G

可以：

```bash
aide inspect
```

查看节点。

### Test H

可以：

```bash
aide impact
```

得到 upstream/downstream。

### Test I

可以：

```bash
aide context
```

生成 AI 分析上下文。

### Test J

连续扫描两次：

Node ID 稳定。

---

# 二十六、非常重要：开发过程

严格按照以下顺序：

```text
Phase 1
项目创建
 ↓
Phase 2
Model
 ↓
Phase 3
Roslyn Scanner
 ↓
Phase 4
Graph
 ↓
Phase 5
Call Graph
 ↓
Phase 6
Module Detection
 ↓
Phase 7
Impact
 ↓
Phase 8
Context
 ↓
Phase 9
CLI
 ↓
Phase 10
Tests
```

每完成一个 Phase：

1. 编译
2. 运行测试
3. 输出结果
4. 检查是否有回归
5. 再进入下一阶段

禁止一次性写完整系统后才测试。

---

# 二十七、开发汇报格式

每完成一个阶段，只报告：

```text
Phase:
Baseline:
Changed:
Implemented:
Tests:
Passed:
Failed:
Known limitations:
Next:
```

不要长篇描述没有验证的功能。

---

# 二十八、最重要的产品哲学

AIDe 的目标不是：

> “替 AI 理解代码。”

而是：

> **让 AI 不需要反复理解整个代码。**

AIDe 应该把：

```text
复杂系统
```

压缩成：

```text
结构
+
关系
+
边界
+
影响范围
+
最小源码上下文
```

然后交给 AI。

最终形成：

```text
Source Code
      ↓
     AIDe
      ↓
System Graph
      ↓
Module
      ↓
Impact
      ↓
Minimal Context
      ↓
AI
      ↓
Diagnosis
      ↓
Minimal Test
      ↓
Evidence
```

第一版只做到：

```text
Source Code
      ↓
     AIDe
      ↓
System Graph
      ↓
Module
      ↓
Impact
      ↓
Minimal Context
```

做到这里就停止。

不要提前实现自动修复、自动重构、AI Agent、自动日志等高级功能。
