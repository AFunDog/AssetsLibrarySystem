# 外部智能体素材检索接入计划

**状态：** 实施中（P0–P4 主链路已落地，P5 兼容性评测待继续）
**制定日期：** 2026-08-19
**基线提交：** `52b724a feat(素材检索): 支持图片倍率变体与 MCP 接口`

| 阶段 | 进度 | 当前结果 |
|---|---|---|
| P0 | 主链路完成 | 统一 DTO、错误包络、工具目录、Dispatcher 与契约测试已落地；大规模路由样例集待 P5 补齐 |
| P1 | 完成 | MCP 结构化输出、输出 Schema、工具注解、服务端说明、retrieval/media profile 和 SDK 协议测试已落地 |
| P2 | 完成 | 工具发现与 Python 启动解耦；首次搜索按需启动，并发启动合并和结构化失败已覆盖 |
| P3 | 完成 | strict Function Calling Schema、默认只读导出及 `tools invoke` 执行闭环已落地 |
| P4 | 完成 | Release publish、`agents doctor`、客户端配置生成和 README 已落地 |
| P5 | 进行中 | 自动协议测试和 Release stdio smoke 已完成；真实外部客户端路由评测矩阵待继续 |
| P6 | 未开始 | 仍为单独立项的可选远端 MCP |

## 1. 目标

让本项目能被 Cursor、Claude Desktop、Codex、OpenAI Responses API 调用方以及通用 MCP 客户端稳定识别，并围绕“查找本地素材”正确选择、调用和消费工具结果。

“正确识别并调用”具体指：

1. 客户端能在不依赖模型后端已预热的情况下完成 MCP `initialize` 和 `tools/list`。
2. 模型能从工具名称、说明、参数、输出结构和工具注解判断何时调用 `search_assets`。
3. 调用结果是有输出 Schema 的结构化数据，不再要求客户端二次解析 JSON 字符串。
4. MCP、OpenAI Function Calling 和 CLI 复用同一组契约与应用服务，避免三套定义漂移。
5. 本地路径、视频片段、图片倍率变体、无结果和失败状态都有稳定、可验证的语义。
6. 默认接入面只读；会写文件的能力必须显式启用并被客户端识别为有副作用。

## 2. 非目标

- 不新增 RAG、知识问答、答案生成或检索上下文拼装。
- 不另建向量库、消息队列或第二套检索服务。
- 不把 Python 模型网关改成 HTTP 服务。
- 第一阶段不向公网暴露服务，也不把本地绝对路径伪装成远端可访问 URL。
- 不在此次计划内调整召回、精排和描述生成算法；只验证并复用现有 `IAssetSearchService` 闭环。

## 3. 当前基线与主要缺口

当前已经具备：

- MCP stdio 主机和 `search_assets`、`list_libraries`、`extract_clip` 三个工具。
- OpenAI Function Calling 风格的 `tools schema` 输出。
- 一次性 CLI 搜索入口。
- 图片倍率变体和 `openPath` 返回。
- MCP stdout 仅承载 JSON-RPC，日志进入 stderr。

仍需解决：

| 缺口 | 影响 |
|---|---|
| 工具方法返回序列化后的 JSON 字符串 | MCP 客户端只能得到文本块，无法依据 `outputSchema` 校验和稳定消费字段 |
| MCP 属性、`ToolDefinitions`、`ToolSchemaExporter` 分别维护元数据 | 名称、说明、参数默认值和 Schema 会逐步漂移 |
| Function Calling 只有 Schema，没有统一的按名称调用入口 | 外部调用方知道“有什么工具”，但仍要自行实现执行映射 |
| MCP 启动前先启动 Python 后端 | 后端初始化慢或失败时，客户端连工具列表都无法发现 |
| 缺少服务端说明和工具行为注解 | 智能体难以区分只读检索与会覆盖文件的片段导出 |
| 错误被包装成普通文本 JSON | 客户端无法可靠判断失败、是否重试及应如何修正参数 |
| 使用 `dotnet run` 的配置偏开发态 | 工作目录、构建耗时、SDK 安装和日志都可能导致接入不稳定 |
| 缺少真实协议和智能体路由评测 | 静态 Schema 测试通过，不代表外部智能体会正确选工具并读懂结果 |

## 4. 推荐架构

```mermaid
flowchart LR
    A[外部智能体] -->|MCP stdio 默认| M[MCP 适配器]
    A -->|OpenAI Function Calling| F[严格 Schema + tools invoke]
    U[开发者/诊断] -->|CLI JSON| C[CLI 适配器]
    M --> D[统一 AgentToolDispatcher]
    F --> D
    C --> D
    D --> S[IAssetSearchService]
    D --> L[素材库查询服务]
    D --> E[可选片段导出服务]
    S --> B[现有 Python.NET 模型与 SQLite 检索闭环]
```

核心原则：

- **本地优先：** 默认传输保持 MCP stdio，适合由桌面智能体作为子进程启动。
- **单一契约源：** 请求 DTO、响应 DTO、工具元数据和错误码只定义一次，各适配器从同一来源生成协议对象。
- **发现与执行解耦：** MCP 主机先完成握手和工具发现，真正搜索时才确保 Python 后端就绪。
- **只读默认：** 默认 `retrieval` 配置只暴露检索工具；`extract_clip` 放进显式启用的 `media` 配置。
- **结果而非回答：** 工具返回素材候选及证据字段，由外部智能体决定如何向用户呈现，不在本项目内生成回答。

## 5. 对外工具契约

### 5.1 默认 `retrieval` 配置

| 工具 | 触发语义 | 副作用注解 | 主要输出 |
|---|---|---|---|
| `search_assets` | 用户要求查找、定位、挑选或列出符合自然语言描述的本地素材 | `ReadOnly=true`、`Destructive=false`、`Idempotent=true`、`OpenWorld=false` | 查询、过滤器、候选素材、分数、可打开路径、片段和变体 |
| `list_libraries` | 用户询问有哪些素材库，或检索前必须限定素材库 | 同上 | 稳定库 ID、名称、根路径、可用状态和素材数量摘要 |

`search_assets` 的说明必须明确：

- 返回现有文件，不生成图片、视频、音频或文本答案。
- `query` 应是用户的素材语义描述，而不是问题答案模板。
- `format` 只接受项目支持的素材类型；未指定时跨类型检索。
- `openPath` 是建议实际打开的文件，`path` 是归组后的主素材路径。
- 对视频片段应读取 `segment.startTime` / `segment.endTime`，而不是猜测时间范围。

### 5.2 可选 `media` 配置

| 工具 | 触发语义 | 副作用注解 | 安全策略 |
|---|---|---|---|
| `extract_clip` | 用户明确要求把某个视频候选的时间段导出为新文件 | `ReadOnly=false`、`Destructive=true`、`Idempotent=false`、`OpenWorld=false` | 默认不暴露；显式启用；执行前由客户端确认；限制输入为已登记素材，输出路径进入允许目录，禁止静默覆盖 |

现有实现使用 ffmpeg `-y`，可能覆盖输出文件，因此不能继续标注成普通检索能力。实施时应将“已存在输出文件”转为结构化冲突错误，除非调用方显式传入 `overwrite=true`。

### 5.3 统一请求和响应类型

建议在 Application 层新增不依赖 Avalonia、MCP SDK 或 Console 的契约：

```text
AgentTools/
├── AgentToolNames
├── AgentToolDescriptor
├── SearchAssetsRequest / SearchAssetsResponse
├── ListLibrariesRequest / ListLibrariesResponse
├── ExtractClipRequest / ExtractClipResponse
├── AssetSearchHit
├── AssetSegment
├── AssetVariant
└── AgentToolError
```

所有响应包含：

- `schemaVersion`：从 `1` 开始，用于兼容未来字段演进。
- `ok`：明确成功或失败。
- 成功时的 `data`；失败时的 `error`，两者互斥。
- `error.code`：稳定的机器错误码。
- `error.message`：面向调用方的简短说明。
- `error.retryable`：客户端是否适合原参数重试。
- `warnings`：非致命状态，例如索引仍在更新。

`search_assets.data` 至少包含：

- `query`、规范化后的 `filters`、`returnedCount`。
- `results[].assetId`、`libraryId`、`name`、`type`、`description`、`score`。
- `results[].path` 和 `results[].openPath`，并明确它们是运行 MCP 服务的本机路径。
- `results[].segment`：可空对象，包含 `index`、`startTime`、`endTime`。
- `results[].variants[]`：`path`、`scaleX`。

不在首版加入游标分页、复杂布尔过滤器或任意 SQL 风格条件。当前 `topK` 上限保持小而明确，避免工具输出挤占智能体上下文。

### 5.4 错误码最小集合

| 错误码 | 可重试 | 含义 |
|---|---:|---|
| `invalid_arguments` | 否 | 参数缺失、格式不支持或时间范围非法 |
| `backend_starting` | 是 | Python 后端正在首次启动，返回建议重试时间 |
| `backend_unavailable` | 视情况 | Python 运行时、模型配置或依赖不可用 |
| `library_not_found` | 否 | 指定的素材库不存在 |
| `index_not_ready` | 是 | 库存在但检索索引尚未可用 |
| `asset_not_found` | 否 | 片段导出的输入不属于已登记素材 |
| `output_conflict` | 否 | 输出文件已存在且未允许覆盖 |
| `tool_not_enabled` | 否 | 调用了当前配置未暴露的工具 |
| `cancelled` | 是 | 调用被客户端取消 |
| `internal_error` | 视情况 | 未分类内部错误；详细堆栈只写 stderr |

## 6. 分阶段实施

### 阶段 P0：冻结契约与验收样例

**目标：** 先固定外部智能体看到的语义，再改传输适配层。

**涉及文件：**

- 新建 `src/avalonia/AssetsLibrarySystem.Application/AgentTools/*.cs`
- 新建 `src/avalonia/AssetsLibrarySystem.Application.Tests/Fixtures/agent-tool-cases.json`
- 新建 `src/avalonia/AssetsLibrarySystem.Application.Tests/AgentToolContractTests.cs`

**任务：**

- [ ] 定义上述请求、响应、候选项和错误 DTO，使用统一的 camelCase JSON 策略。
- [ ] 定义工具名称、中文和英文可理解的详细说明、参数说明、默认值及注解。
- [ ] 建立 `AgentToolDispatcher`，只依赖 Application 层服务；MCP/CLI 不直接编排业务逻辑。
- [ ] 保存 25–40 条路由验收样例，覆盖中文和英文、图片/视频/音乐/文本、跨类型搜索、列库、片段导出、无需调用工具等情况。
- [ ] 为每个样例记录 `expectedTool`、`expectedArguments` 约束和允许的调用序列。
- [ ] 为响应 JSON 建立 Schema 快照和反序列化测试。

**验收：**

- Application 项目不引用 Avalonia、Console 或 MCP SDK。
- 三个工具的名称、参数和响应字段只存在一个权威定义。
- 旧 CLI 与新 Dispatcher 在同一测试数据上返回等价的素材候选。

### 阶段 P1：让 MCP 可发现、可理解、可结构化消费

**目标：** 优先把默认本地 MCP 接口做成可靠的主接入面。

**涉及文件：**

- 修改 `src/avalonia/AssetsLibrarySystem.Console/Mcp/AssetLibraryMcpTools.cs`
- 修改 `src/avalonia/AssetsLibrarySystem.Console/Mcp/McpHostRunner.cs`
- 删除或收敛 `src/avalonia/AssetsLibrarySystem.Console/Mcp/ToolDefinitions.cs`
- 新建 `src/avalonia/AssetsLibrarySystem.Application.Tests/McpProtocolIntegrationTests.cs`

**任务：**

- [ ] 工具方法直接返回强类型 DTO，不再返回 `Task<string>`。
- [ ] 为检索工具设置 `UseStructuredContent=true` 和明确的 `OutputSchemaType`。
- [ ] 保留兼容文本内容所需的 JSON 表示，但以 MCP `structuredContent` 为权威结果。
- [ ] 在特性上设置 `Title`、`ReadOnly`、`Destructive`、`Idempotent`、`OpenWorld`。
- [ ] 配置 `McpServerOptions.ServerInstructions`，说明推荐调用顺序、路径语义、片段语义和禁止臆造文件。
- [ ] 默认只注册 `search_assets` 与 `list_libraries`；通过 `mcp --profile media` 才注册 `extract_clip`。
- [ ] 将业务失败映射为 MCP `isError=true`，同时返回结构化 `AgentToolError`；确认输出 Schema 与错误包络在 SDK 2.2.0 下的实际表现。
- [ ] 使用 SDK 客户端完成 `initialize -> tools/list -> tools/call -> shutdown` 集成测试，不再只手写 JSON-RPC 行。
- [ ] 验证客户端取消能传递到搜索和片段导出。

**验收：**

- `tools/list` 中每个工具同时具有 `inputSchema`、`outputSchema`、说明和注解。
- `tools/call` 的成功响应可直接从 `structuredContent` 反序列化。
- 参数错误和后端错误具有 `isError=true` 及稳定错误码。
- stdout 零日志污染；stderr 不含协议消息。

### 阶段 P2：解耦发现与模型后端启动

**目标：** 即使 Python.NET 或模型配置有问题，客户端仍能识别服务和工具。

**涉及文件：**

- 修改 `src/avalonia/AssetsLibrarySystem.Console/Mcp/McpHostRunner.cs`
- 修改现有 Python 后端宿主启动服务
- 新建 `src/avalonia/AssetsLibrarySystem.Application/AgentTools/AgentBackendReadiness.cs`
- 扩展 MCP 协议集成测试

**任务：**

- [ ] MCP 主机启动时只加载轻量配置、SQLite 元数据和工具注册，不同步预热 Python。
- [ ] 第一次 `search_assets` 调用通过并发安全的 `EnsureStartedAsync` 启动后端。
- [ ] 多个并发首次调用共享同一启动任务，避免重复初始化 Python.NET。
- [ ] 启动中返回 `backend_starting` 或在合理超时内等待；策略由测试固化，不能无限挂起。
- [ ] 后端失败缓存明确状态，但允许经过冷却期或诊断修复后重试。
- [ ] 把库数量、索引状态、后端状态纳入 CLI `agents doctor --json`；暂不额外增加健康工具，除非兼容性评测证明智能体确实需要。

**验收：**

- 冷启动 `initialize + tools/list` 在普通开发机上不依赖模型加载，目标不超过 2 秒。
- 缺失 Python 依赖时仍能列出工具，调用搜索得到结构化 `backend_unavailable`。
- 10 个并发首次搜索只触发一次后端初始化。

### 阶段 P3：补齐 OpenAI Function Calling 的执行闭环

**目标：** Schema 与实际执行来自同一契约，外部进程不必自己编写工具路由。

**涉及文件：**

- 重构 `src/avalonia/AssetsLibrarySystem.Console/Mcp/ToolSchemaExporter.cs`
- 修改 `src/avalonia/AssetsLibrarySystem.Console/ConsoleCommandRunner.cs`
- 新建 `src/avalonia/AssetsLibrarySystem.Console/AgentTools/AgentToolInvoker.cs`
- 扩展 `ToolSchemaExporterTests.cs` 和 `ConsoleCommandRunnerTests.cs`

**任务：**

- [ ] `tools schema --dialect openai-responses` 从统一描述符生成工具数组。
- [ ] 每个函数启用 `strict: true`。
- [ ] 所有 object Schema 递归设置 `additionalProperties: false`。
- [ ] 按严格模式要求列出全部 `required` 字段；逻辑可选字段使用包含 `null` 的类型，并在 Dispatcher 内应用默认值。
- [ ] 新增 `tools invoke --name <tool> --arguments-json <json>`，stdout 只输出统一响应 JSON，stderr 输出诊断，退出码区分成功、参数错误和运行失败。
- [ ] MCP 和 Function Calling Schema 做语义等价测试：工具集合、字段名、枚举、范围、必填语义和输出类型不能漂移。
- [ ] 对重复 tool call、并行 tool call 和取消建立测试，调用层不能假设模型每轮只调用一次工具。

**验收：**

- 导出的函数 Schema 通过 OpenAI 严格 Schema 校验。
- 任一导出的工具都能通过 `tools invoke` 执行，不存在“只可发现、不可调用”的条目。
- MCP 与 OpenAI 两个入口的同一请求返回相同 `schemaVersion` 和业务数据。

### 阶段 P4：发布、配置生成与本地诊断

**目标：** 把开发态命令变成外部智能体可稳定启动的本地服务。

**涉及文件：**

- 修改 Console 项目的发布配置
- 修改根 `README.md` 与 `src/avalonia/README.md`
- 视现有命令布局新增少量配置生成代码；不引入复杂部署脚本

**任务：**

- [ ] 提供 Release publish 产物和固定入口，客户端配置优先指向已发布 exe/DLL，不把 `dotnet run` 作为正式配置。
- [ ] 新增 `agents config --client generic|cursor|claude-desktop|codex --profile retrieval`，只输出配置片段，不默认改写用户配置文件。
- [ ] 配置生成器使用绝对路径，并正确处理 Windows 空格、反斜杠和工作目录。
- [ ] 新增 `agents doctor --json`：检查程序版本、数据库、素材库数量、索引状态、Python.NET、模型配置和可选 ffmpeg。
- [ ] 诊断结果区分“检索必需”和“仅片段导出必需”，ffmpeg 缺失不能阻止只读检索配置启动。
- [ ] 在 README 明确本地路径只对运行服务的机器有效；外部智能体应使用 `openPath` 打开素材。
- [ ] 提供最小接入示例、真实协议 smoke 命令和常见错误表。
- [ ] 实施完成后，把当前使用说明归入 README；本计划仅保留实施记录，不在 `docs/roadmap.md` 重复已完成现状。

**验收：**

- 在一个未打开仓库的终端中，使用生成的配置可启动已发布 MCP 服务。
- 配置中路径含空格时仍能正常 `initialize`。
- `agents doctor --json` 在依赖缺失时给出机器可读错误和人工修复建议。

### 阶段 P5：兼容性矩阵与智能体路由评测

**目标：** 证明“协议能通”之外，智能体确实会在正确场景选择正确工具。

**测试矩阵：**

| 入口 | 必测行为 |
|---|---|
| 通用 C# MCP SDK 客户端 | 初始化、列工具、结构化调用、错误、取消、关闭 |
| Cursor 本地 MCP | 自动发现、中文查询、打开 `openPath` |
| Claude Desktop 本地 MCP | 工具列表、只读提示、片段导出确认 |
| Codex 本地 MCP | 搜索、多次调用、无结果处理 |
| OpenAI Responses Function Calling | strict Schema、一次/多次/并行调用、结果回填 |
| CLI | Schema 导出、按名调用、stdout/stderr 和退出码 |

**任务：**

- [ ] 对 P0 样例集运行智能体路由评测，记录模型、客户端版本和原始 tool call。
- [ ] 检索类提示选择 `search_assets` 的目标准确率不低于 95%。
- [ ] “有哪些库”类提示选择 `list_libraries` 的目标准确率为 100%。
- [ ] 非素材任务不调用本服务；纯检索请求不得调用 `extract_clip`。
- [ ] 所有工具输出 100% 通过对应输出 Schema 校验。
- [ ] 覆盖无结果、后端启动中、后端不可用、索引未就绪、文件消失、取消和输出冲突。
- [ ] 记录冷启动、暖启动和搜索 p50/p95；首轮先建立基线，再决定性能预算，避免脱离真实模型环境设武断阈值。
- [ ] 建立 stdout 纯净度回归测试，任意非 JSON-RPC 输出都直接失败。

**发布门槛：**

- 自动协议测试全绿。
- 至少两个桌面客户端和一个 OpenAI Function Calling 调用方完成真实 smoke。
- 路由评测达到上述目标；失败案例必须通过说明或 Schema 修正，不用客户端专属硬编码掩盖。
- README 中的每条配置都在干净的 Release publish 产物上复现通过。

### 阶段 P6：可选远端 MCP（单独立项）

**触发条件：** 只有当目标智能体运行在云端、无法启动本地 stdio 子进程，并且确实需要访问这台机器上的素材索引时才实施。

**方案边界：**

- 使用独立的 .NET MCP Streamable HTTP 宿主或安全隧道，不给 Python 模型网关增加 HTTP 层。
- 必须先确定认证、TLS、访问主体、库级授权、限流、审计、路径脱敏和文件传输策略。
- 远端首版建议只返回元数据和脱敏标识；若要让云端读取文件，需要单独设计受控资源下载，不直接暴露任意本地路径。
- 不复用无认证的本地 stdio 安全假设，不将服务直接裸露到公网。

该阶段必须有单独的需求确认和威胁建模，不作为 P0–P5 的阻塞项。

## 7. 安全与运行约束

- 默认配置只注册只读工具。
- MCP 子进程环境变量应使用允许列表，避免把无关的云凭据和密钥全部继承给服务。
- 日志不得输出 API Key、完整模型配置或不必要的用户目录信息。
- `extract_clip` 只能读取已登记素材，输出目录应可配置并做规范化路径校验。
- 所有文件存在性都在执行时重新检查；索引中的旧路径返回结构化警告或错误。
- 工具说明和结果中明确“路径属于 MCP 服务所在机器”，防止远端智能体把 Windows 路径当 URL。
- 工具结果限制数量和描述长度；需要更多候选时由智能体显式发起下一次更精确查询，而非一次返回整个库。

## 8. 建议实施顺序与提交边界

1. **提交 A：契约与 Dispatcher** — P0，不改变外部协议。
2. **提交 B：结构化 MCP 与工具注解** — P1，包含 SDK 客户端协议测试。
3. **提交 C：惰性后端启动** — P2，单独提交便于性能和生命周期问题回滚。
4. **提交 D：严格 Function Calling 与 invoke** — P3。
5. **提交 E：发布、配置、doctor 与 README** — P4。
6. **提交 F：兼容性用例和评测结果** — P5。

每个提交都应只暂存本阶段文件；开始前和提交前检查工作区，保护用户已有修改。

## 9. 验证命令

实施期间至少执行：

```powershell
dotnet build src/avalonia/AssetsLibrarySystem.sln -c Release
dotnet test src/avalonia/AssetsLibrarySystem.sln -c Release --no-build
dotnet run --project src/avalonia/AssetsLibrarySystem.Console -- tools schema --dialect openai-responses
dotnet run --project src/avalonia/AssetsLibrarySystem.Console -- agents doctor --json
```

此外必须运行：

- 使用正式 MCP SDK 客户端的协议集成测试。
- Release publish 产物的真实 stdio smoke。
- `tools invoke` 对每个已导出工具的成功和失败 smoke。
- 至少两个桌面智能体客户端的真实接入验证。
- OpenAI Responses API 的 strict Function Calling 评测；需要外部凭据的测试保持显式 opt-in，不进入普通单元测试。

## 10. 完成定义

只有同时满足以下条件，才能称为“可被外部智能体正确识别并调用”：

- [ ] 默认本地 MCP 可在后端未预热时快速完成发现。
- [ ] 工具具有清晰说明、输入 Schema、输出 Schema、注解和服务端说明。
- [ ] 成功和失败均为稳定结构化结果，不依赖解析文本 JSON。
- [ ] MCP、Function Calling、CLI 共用契约和 Dispatcher。
- [ ] Function Calling 不仅能导出 Schema，也有可执行入口。
- [ ] 默认只读，写文件工具显式启用且具有路径和覆盖保护。
- [ ] 协议测试、Schema 测试、并发/取消测试和 stdout 纯净度测试通过。
- [ ] 路由评测达到目标，真实客户端兼容性矩阵有记录。
- [ ] Release 接入说明可由未打开仓库的外部客户端复现。
- [ ] README 与最终代码一致，未引入 RAG、HTTP Python 网关或第二套检索链路。

## 11. 参考依据

- OpenAI Function Calling：工具通过 JSON Schema 定义；推荐清晰具体的名称、参数与说明，并为可靠调用启用 strict mode。strict mode 要求 object 禁止额外属性，并把逻辑可选字段表示为可空的必填字段。
  <https://developers.openai.com/api/docs/guides/function-calling>
- OpenAI Remote MCP：云端调用使用远端 MCP `server_url`；私有或本地服务需要安全隧道或可公开访问的受控服务。
  <https://developers.openai.com/api/docs/guides/tools-connectors-mcp>
- MCP C# SDK 工具：当前 SDK 支持由 .NET 类型生成输入/输出 Schema、结构化内容和工具注解。
  <https://github.com/modelcontextprotocol/csharp-sdk/blob/main/docs/concepts/tools/tools.md>
- MCP C# SDK 传输：stdio 适用于本地子进程集成；远端推荐 Streamable HTTP；stdio 子进程环境变量继承需要额外注意。
  <https://github.com/modelcontextprotocol/csharp-sdk/blob/main/docs/concepts/transports/transports.md>
- MCP 服务端能力划分：工具由模型控制，资源由应用控制，提示由用户控制；本计划因此把素材检索建模为工具，而不是提示或资源。
  <https://modelcontextprotocol.io/specification/2025-06-18/server/index>
