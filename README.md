# Assets Library System

一个面向文本、图片、视频、音乐素材的本地素材管理与快速查询系统。

本软件的核心目的，是让用户通过自然语言快速找到符合描述的素材。系统只需要返回匹配素材的名称、类型、路径、描述、标签和相关度等信息，不承担知识问答或内容生成职责。

当前阶段已经把职责重新收敛为四部分：

- `Avalonia/.NET` 负责图形界面工作台
- `Console/.NET` 负责无界面命令行操作
- `Application/.NET` 负责共享服务、模型和本地存储
- `Python` 通过 Python.NET 嵌入桌面端进程内，负责模型生成、向量化和重排

也就是说，素材库、目录、元数据、向量召回、索引持久化和工作流由本地 .NET 侧承担；Python 侧不包含素材管理功能，只提供模型生成、向量化和重排序能力。

当前桌面端以 **进程内嵌入 Python.NET** 调用模型网关逻辑（`BaseUrl = in-process`），不再提供独立 HTTP 服务（FastAPI/uvicorn 已移除）。
桌面端会把素材描述和向量集中保存到本地 SQLite，通过本地 exact/HNSW 完成召回，再调用 embedding/rerank。
数据库内部使用数值 `libraries.id` 和 `assets.id` 建立外键关系。`asset_uid` 是库内生成的稳定字符串 ID，不再向素材目录写入 `.uid` 侧写。扫描按「同库路径优先、内容 hash 认移动/重命名」匹配身份；路径只作为 `current_path` 保存。
同一目录下仅差 `_2x` / `_4x` / `@2x` 等倍率后缀的图片视为一条素材的多个尺寸，只描述和检索一次。已分别入库的变体可用 `scripts/merge_image_resolution_variants.py` 合并。
结构化描述的主角度键为 **「整体」**（兼容历史数据中的「全面」）。
扫描发现文件内容 hash 变化时，会将旧描述标为 `stale`、删除旧向量并要求重新打标。
桌面端现在同时支持托盘常驻模式，主窗口可以隐藏到托盘，快捷键 `Ctrl+Shift+Space` 可弹出极简快速检索窗口。
桌面端启动后会初始化嵌入 Python 引擎；引擎就绪前不会放行描述/向量化/检索。

## 目标

- 管理多种素材类型：文本、图片、视频、音乐
- 参考 `D:\GitRepository\RenderTest\test2.py` 的“召回 + 精排 + 索引持久化”思路，支持素材打标、向量检索与自然语言搜索
- 快速返回符合查询描述的素材信息，不实现 RAG、问答生成或检索上下文拼装
- 提供明确分层的前后端结构，便于后续逐步实现

## 当前结构

```text
docs/
  roadmap.md               # 只记录未来计划
scripts/                   # 一次性数据库迁移等 Python 脚本
src/
  avalonia/
    AssetsLibrarySystem.Application/ # 共享服务、模型、本地存储与后端启动器
    AssetsLibrarySystem.Avalonia/ # 桌面端主入口，承担素材管理工作台
    AssetsLibrarySystem.Console/   # 命令行入口，支持库管理、扫描、描述
  backend/
    app/                   # Python 模型网关（嵌入式，无 HTTP 层）
      application/         # 模型调用服务
      core/                # provider / prompt 配置
      schemas/             # 进程内调用使用的输入输出模型
    pyproject.toml
    configs/
      providers.example.yaml # 私有 provider 模板，实际 providers.yaml 不进仓库
      prompts.yaml
AGENTS.md
CLAUDE.md
README.md
```

## 当前边界

- Avalonia/.NET
  - 素材库登记
  - 本地目录管理
  - 素材元数据维护
  - 工作台状态展示
  - 自然语言检索入口
  - 索引重建入口
- Python 模型网关（嵌入式）
  - 文本与多模态素材描述生成
  - 文本向量化与候选集重排
  - 视频场景检测与片段帧提取
  - 后续统一扩展多模型调用

## 现有检索入口

- Avalonia 库页：描述当前范围 / 描述当前素材 / 批量向量化、素材树右键描述与向量化
- Avalonia 快速检索：托盘模式下 `Ctrl+右Alt+.` 打开弹窗，回车后查看最相关结果
- 本地 HNSW：按 embedding 模型进程内缓存；库中无向量时清空索引文件并成功返回
- 命令行入口支持（`AssetsLibrarySystem.Console`，子命令见 `--help`）：
  - `dotnet run --project AssetsLibrarySystem.Console -- assets search <query> [--format <素材类型>]`
  - `dotnet run --project AssetsLibrarySystem.Console -- assets search <query> [--format 视频剪辑] [--top-k 10] --json`（机器可读 JSON 输出，供智能体/脚本调用；结果为片段时含 `startTime`/`endTime` 秒级时间点）
  - `dotnet run --project AssetsLibrarySystem.Console -- assets reindex`

## 智能体检索与截取

把本项目作为本地素材检索工具给外部智能体使用，有三条路。库需要先扫描、生成描述并向量化。

### 1. MCP（推荐，常驻进程）

#### 5 分钟快速接入

开始前，先在桌面端完成以下准备：至少登记并扫描一个素材库，并对需要检索的素材生成描述和向量。真实检索还需要当前模型供应商的 API Key 与可用网络；仅列出素材库不调用模型。

在仓库根目录打开 PowerShell，发布 Console 并记录实际 DLL 路径：

```powershell
dotnet publish src/avalonia/AssetsLibrarySystem.Console -c Release
$mcpDll = (Resolve-Path "src/avalonia/AssetsLibrarySystem.Console/bin/Release/net10.0/publish/AssetsLibrarySystem.Console.dll").Path
```

先运行接入检查。只有 `status` 为 `ready` 时再继续；`required: true` 的失败项必须修复，`ffmpeg` 等可选项不影响只读素材检索。

```powershell
dotnet $mcpDll agents doctor --json
```

按客户端生成配置。命令只向终端打印配置，不会修改客户端文件：

```powershell
dotnet $mcpDll agents config --client codex --profile retrieval
dotnet $mcpDll agents config --client cursor --profile retrieval
dotnet $mcpDll agents config --client claude-desktop --profile retrieval
dotnet $mcpDll agents config --client generic --profile retrieval
```

只需运行与自己客户端对应的一条：

- Codex 输出为 TOML。将完整片段合并到用户级 `~/.codex/config.toml`，或可信项目的 `.codex/config.toml`。本机 ChatGPT 桌面端、Codex CLI 和 IDE 扩展共享同一份 Codex MCP 配置。
- Cursor、Claude Desktop 和 generic 输出为 `mcpServers` JSON。将 `assets_library_system` 节点合并进客户端现有配置；已有其他服务器时不要直接覆盖整个文件。
- 配置中的 DLL 与数据目录均为生成时的绝对路径。移动仓库、切换发布目录或更新程序后，应重新发布并重新生成配置。

保存配置并重启客户端，然后依次向智能体发送以下验证请求：

1. “列出当前所有素材库。”——应调用 `list_libraries`，且不需要模型 API。
2. “查找适合作为黄昏室内背景的图片，返回 3 个候选。”——应调用 `search_assets`，结果应包含 `path` 与优先打开的 `openPath`。
3. 检查返回路径能否在 MCP 所在 Windows 主机访问。这里返回的是本机路径，不是可供云端智能体直接下载的 URL。

默认 `retrieval` profile 只暴露只读工具 `search_assets` 和 `list_libraries`，适合作为智能体的日常素材检索配置。需要让智能体把视频片段写入文件时，才显式改用 `media` profile；它会额外暴露 `extract_clip`：

```powershell
dotnet $mcpDll agents config --client codex --profile media
```

也可以不接入客户端，直接在终端启动 MCP 服务器做协议调试：

```powershell
dotnet $mcpDll mcp --profile retrieval
```

MCP 返回带 `outputSchema` 的 `structuredContent`，业务失败带 `isError=true` 和稳定错误码。stdout 专供 JSON-RPC，日志在 stderr。Windows 下服务会在启动 stdio transport 前初始化 CPython 运行时并预载搜索客户端依赖，避免 Python.NET 或依赖导入与 JSON-RPC stdin 读取互相等待；搜索业务模块和外部模型请求仍在首次 `search_assets` 时按需启动，工具发现不会预先调用模型 API。生成的 Codex 配置把启动超时设为 10 秒、工具调用超时设为 120 秒，以容纳首次搜索的模型与索引初始化。

常见问题：

| 现象 | 处理方式 |
| --- | --- |
| `agents doctor` 不是 `ready` | 按输出修复所有 `required: true` 项，再重新生成配置。 |
| 客户端看不到工具 | 确认已保存生成片段、DLL 绝对路径仍存在，并完全重启客户端。 |
| `search_assets` 首次调用较慢 | 首次搜索会启动搜索模块并请求外部模型；保留生成配置中的 120 秒工具超时。 |
| 返回 `backend_unavailable` | 检查模型 API Key、供应商配置和网络，再运行 `agents doctor --json`。 |
| 智能体无法打开结果路径 | MCP 返回服务主机的本地路径；云端客户端需要额外的文件传输机制。 |
| 更新代码后仍是旧行为 | 重新执行 `dotnet publish`，确认配置指向该发布产物，再重启客户端。 |

### 2. Function Calling schema

```powershell
dotnet run --project src/avalonia/AssetsLibrarySystem.Console -- tools schema
```

打印启用 `strict: true` 的 OpenAI 兼容 `tools` 数组。默认只导出只读检索工具；`--profile media` 额外导出 `extract_clip`。

外部进程可通过统一执行入口调用导出的工具：

```powershell
dotnet run --project src/avalonia/AssetsLibrarySystem.Console -- tools invoke --name search_assets --arguments-json '{"query":"黄昏室内","format":"图片","topK":5}'
```

结果使用与 MCP 相同的 `schemaVersion/ok/data/error/warnings` 包络。退出码 `0` 表示成功，`2` 表示参数错误，`3` 表示工具执行失败。

### 3. 一次性 CLI

```powershell
dotnet run --project src/avalonia/AssetsLibrarySystem.Console -- assets search "黄昏室内" --format 图片 --top-k 5 --json
python scripts/extract_clip.py --input <视频路径> --start <秒> --end <秒>
```

JSON 结果含 `path`（主文件）和 `openPath`（图片默认打开最大尺寸）。路径属于运行服务的本机，不是 URL。每次一次性 CLI 检索都会冷启动 Python 引擎。

播放器路径可在 `AssetsLibrarySystem.Avalonia/appsettings.json` 的 `PlayerPaths` 节配置（PotPlayer/mpv），留空时自动探测 PATH 与常见安装目录。

## 文档约定

- 项目整体说明写在本文件。
- Avalonia、Application 与 Console 说明写在 `src/avalonia/README.md`。
- Python 模型网关说明写在 `src/backend/README.md`。
- 智能体开发约束写在各级 `AGENTS.md`、`CLAUDE.md`。
- `docs/` 只保留尚未落地的未来计划，见 `docs/roadmap.md`。

## 本地启动方式

当前主要有两个入口。

Python 模型网关：由桌面端启动时自动嵌入（Python.NET），无需单独启动；若需手动验证可执行：

```powershell
cd src/backend
copy configs\providers.example.yaml configs\providers.yaml
pip install -e .
pytest
```

后端测试：

```powershell
cd src/backend
pytest
```

Avalonia 桌面端：

```powershell
cd src/avalonia
dotnet build AssetsLibrarySystem.sln
```

## 一次性数据库迁移

升级到数据库素材库、数值外键与多 embedding 模型向量结构时，先关闭桌面端和控制台，再执行：

```powershell
python scripts/migrate_to_surrogate_ids_and_multi_model_vectors.py --dry-run
python scripts/migrate_to_surrogate_ids_and_multi_model_vectors.py
```

脚本会把旧 `libraries.json` 中的素材库信息迁入数据库，并在修改前创建带 UTC 时间戳的 `.bak` 备份。可通过 `--db <path>` 指定数据库文件；旧 JSON 不在数据库同目录时，可通过 `--libraries-json <path>` 指定。

把已经分别入库的图片分辨率变体（`_2x` / `_4x` 等）合并为同一条素材时，先关闭桌面端和控制台：

```powershell
python scripts/merge_image_resolution_variants.py --dry-run
python scripts/merge_image_resolution_variants.py
```

脚本只改 SQLite，不删磁盘文件；合并后再扫一次库会补上宽高并刷新 `asset_files`。

## 剪辑素材整体摘要重算

增量描述合并时"整体"采用"已有非空则保留"，整体摘要可能停留在最早批次或仅为拼接文本。`scripts/rebuild_clip_overall_summary.py` 会读取该素材全部片段描述，调用 LLM（`providers.yaml` 中"视频"槽位模型，默认 qwen3.7-flash）生成精炼概述与精选标签并写回 DB；LLM 调用失败时自动回退为纯拼接：

```powershell
src/backend/.venv/Scripts/python.exe scripts/rebuild_clip_overall_summary.py --asset-id 1720
```

`--dry-run` 只打印不写库。整体摘要仅作为素材概览展示，不参与片段向量检索，重算后无需刷新向量。
