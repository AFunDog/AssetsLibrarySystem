# AssetsLibrarySystem — Avalonia Desktop

素材快速查询系统的本地桌面客户端。管理文本、图片、视频、音乐四类素材，支持 AI 描述生成和语义搜索，并直接返回符合描述的素材信息。

## 项目结构

```
src/avalonia/
├── AssetsLibrarySystem.Avalonia/       # 桌面 UI（入口）
├── AssetsLibrarySystem.Application/    # 领域层（可复用）
├── AssetsLibrarySystem.Console/        # 命令行工具
└── AssetsLibrarySystem.Application.Tests/  # 单元测试
```

`AssetLibraryService` 负责扫描编排、身份匹配和 SQLite 持久化，纯文件系统职责拆分为：

- `AssetFileScanner`：支持格式判断与目录枚举
- `AssetContentHasher`：SHA-256 内容指纹与扫描期缓存
- `AssetRecordFormatter`：标签与展示摘要生成

扫描身份：同库 `current_path` 命中视为同一条素材；路径未命中时用内容 hash 识别移动/重命名（旧路径文件已不存在才复用）；hash 相同但旧文件仍在则视为副本并新建记录。`asset_uid` 只写 SQLite，不在素材旁落盘。扫描遇到本程序历史写入的 `.uid` 侧写会删除。
图片还会按同目录逻辑名合并分辨率变体（`_2x` / `_4x` / `@2x`），主文件用于描述和缩略图，最大尺寸用于打开/定位。`_监控` 这类语义后缀不会合并。

用户设置采用 500ms 防抖保存，并通过同目录临时文件原子替换；应用退出释放容器时会刷新最后一次待保存修改。

### 工作台 ViewModel 结构

- `LibraryWorkspaceViewModel`：素材库树、浏览区、选中详情与描述展示（选中时从 SQLite 加载描述）
- `AssetDescriptionPanelViewModel` / `AssetVectorizationPanelViewModel`：描述与向量化任务
- `LibraryPageViewModel`：组合上述子 VM，工具栏与右键菜单统一转发到面板实现
- 结构化描述主角度为 **「整体」**，读取时兼容历史 **「全面」**
- 内容 hash 变化：描述标 `stale`、删除向量；向量化会跳过过期描述
- 后台任务状态通过 `IBackgroundTaskUiScheduler` 调度到 UI 线程，避免跨线程改集合
- 浏览区支持图标 / 列表 / 详情三视图；`ViewMode` 写入 `user-settings.json`
- 树节点缩略图支持属性变更通知；详情侧可编辑主描述并保存
- 本地 HNSW 按 embedding 模型进程内缓存，指纹用 float 二进制哈希

## 功能概览

| 功能 | 说明 |
|---|---|
| **素材库管理** | 目录扫描、路径 + SHA256 身份匹配、SQLite 持久化 |
| **描述生成** | 调用 Python 后端 AI 模型，生成多角度结构化描述 |
| **语义搜索** | 本地 HNSW 近似召回 + 远程精排 + 混合评分 |
| **搜索索引** | 向量持久化 + HNSW 图文件持久化 + 指纹校验 |
| **模型引擎** | 默认嵌入 Python.NET 初始化（`in-process`）；就绪前不放行描述/检索 |
| **快捷搜索** | 全局热键 `Ctrl+Shift+Space`，快速搜索任意素材 |
| **系统托盘** | 最小化到托盘，后台常驻 |

## 技术栈

- **.NET 10** + **Avalonia 12**（FluentTheme Dark）
- **CommunityToolkit.Mvvm** 源码生成器
- **Autofac** 依赖注入
- **Serilog** 日志
- **SQLite** 本地存储
- **HNSW.Net** 近似最近邻搜索
- **Python.NET** 嵌入式模型网关（进程内，无 HTTP 服务）

## 快速开始

```bash
# 构建
dotnet build

# 运行桌面端
dotnet run --project AssetsLibrarySystem.Avalonia

# 命令行帮助
dotnet run --project AssetsLibrarySystem.Console -- --help
```

### 命令行工具（Console）

与桌面端共享同一套 Application 层与 SQLite/HNSW 数据，适合批处理与脚本化维护：

```bash
# 素材库管理
dotnet run --project AssetsLibrarySystem.Console -- libraries list
dotnet run --project AssetsLibrarySystem.Console -- libraries add <folderPath> [--kind clip|standard]
dotnet run --project AssetsLibrarySystem.Console -- libraries scan <libraryId|libraryName|rootPath>
dotnet run --project AssetsLibrarySystem.Console -- libraries remove <libraryId|libraryName|rootPath>
dotnet run --project AssetsLibrarySystem.Console -- libraries rename <libraryId|libraryName|rootPath> --name <新名称>

# 素材维护（与桌面端操作等价）
dotnet run --project AssetsLibrarySystem.Console -- assets delete --library <key> --asset <key>
dotnet run --project AssetsLibrarySystem.Console -- assets rename --library <key> --asset <key> --name <新名称>
dotnet run --project AssetsLibrarySystem.Console -- assets set-type --library <key> --asset <key> --type <视频|视频剪辑>
dotnet run --project AssetsLibrarySystem.Console -- assets tag --library <key> --asset <key> --add <标签>
dotnet run --project AssetsLibrarySystem.Console -- assets set-description --library <key> --asset <key> --text <内容>
dotnet run --project AssetsLibrarySystem.Console -- assets clear-description --library <key> --asset <key>

# 核心链路（描述/分割/向量化/搜索/重建索引）
dotnet run --project AssetsLibrarySystem.Console -- assets describe --library <key> --asset <key> [--start <秒>] [--end <秒>]
dotnet run --project AssetsLibrarySystem.Console -- assets describe-dir --library <key> --folder <相对路径>
dotnet run --project AssetsLibrarySystem.Console -- assets split --library <key> --asset <key> [--start <秒>] [--end <秒>]
dotnet run --project AssetsLibrarySystem.Console -- assets vectorize-missing [--library <key>]
dotnet run --project AssetsLibrarySystem.Console -- assets search <查询文本> [--top-k <n>] [--format <素材类型>] [--json]
dotnet run --project AssetsLibrarySystem.Console -- assets reindex
dotnet run --project AssetsLibrarySystem.Console -- tools schema [--profile retrieval|media]
dotnet run --project AssetsLibrarySystem.Console -- tools invoke --name <tool> --arguments-json <json> [--profile retrieval|media]
dotnet run --project AssetsLibrarySystem.Console -- agents doctor --json
dotnet run --project AssetsLibrarySystem.Console -- agents config --client generic|cursor|claude-desktop|codex [--profile retrieval|media]
dotnet run --project AssetsLibrarySystem.Console -- mcp [--profile retrieval|media]

# Token/费用统计（描述/向量化/检索等所有 API 调用自动累计持久化到 SQLite 流水表）
dotnet run --project AssetsLibrarySystem.Console -- assets usage [--library <key>] [--asset <key>] [--limit <n>]
```

`<key>` 可以是素材库 ID、名称或根路径。详细参数见 `--help`。

MCP 默认使用只读 `retrieval` profile。Windows 下会在 stdio transport 开始读取前初始化 Python.NET 运行时并预载搜索客户端依赖，避免 CPython 标准流初始化或依赖导入与 JSON-RPC stdin 读取互相等待；搜索业务模块和外部模型请求仍在首次 `search_assets` 时按需启动，`initialize` 与 `tools/list` 不会预先调用模型 API。`media` profile 会额外暴露具有写文件副作用的 `extract_clip`。MCP 和 Function Calling 结果共用结构化契约，成功与失败均可机器读取。

## 系统要求

- .NET 10 SDK
- Python 3.11+（用于后端模型服务）
- Windows 10+（全局热键依赖 Win32 API）

## 配置

`appsettings.json` 中主要配置项：

| 配置 | 默认值 | 说明 |
|---|---|---|
| `Runtime.DataRoot` | `""` | 数据根目录（空=自动检测） |

## 相关文档

- [项目整体说明](../../README.md)
- [未来计划](../../docs/roadmap.md)
- [后端 Python 服务](../backend/README.md)
