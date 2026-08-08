# Goal 提示词:批量完成 03.mkv ~ 13.mkv 的切片与描述

> 用途:将以下提示词作为长期任务的 goal 描述,对 `D:\Data\全资源\MyGo素材\官方资源\mygo\` 下的
> 03.mkv ~ 13.mkv(共 11 个素材)逐一完成"切片 → 描述 → 向量化 → 整体摘要"闭环并监督质量。
> 参考经验:01.mkv(92 段)、02.mkv(87 段)已按此流程完成,费用约 1.1~4.7 元/素材。

---

## 任务目标

对 03.mkv ~ 13.mkv 每个素材,完成与 01/02.mkv 相同的完整链路,并**逐素材监督**:

1. 重新切片(场景检测 + max_seconds=40 兜底)
2. 全量描述(4 个角度:整体/场景/动作/镜头,分批调用 LLM)
3. 向量化(`text-embedding-v4@2048d`,与当前 user-settings.json 一致)
4. 整体摘要重算(`rebuild_clip_overall_summary.py`,qwen3.7-flash)
5. 检索验证(剧情关键词命中对应片段)

## 执行流程(每素材)

### Step 0 前置检查
```sql
-- 查素材 id / 现有描述 / 现有向量 / 时长
SELECT a.id, a.asset_name, a.file_size FROM assets a WHERE a.asset_name='NN.mkv';
SELECT description FROM asset_descriptions WHERE asset_id=<id>;  -- 检查段数与非空
SELECT embedding_model, COUNT(*) FROM asset_description_vectors WHERE asset_id=<id> GROUP BY 1;
ffprobe -v error -show_entries format=duration -of default=noprint_wrappers=1:nokey=1 "…\NN.mkv";
```
- 若已有完整描述(段数合理且全部非空)→ 跳过描述,只补向量/摘要
- 若描述不完整(段数过少/空文本)→ **清空**该素材的描述与向量后重新处理:
  `DELETE FROM asset_descriptions WHERE asset_id=<id>; DELETE FROM asset_description_vectors WHERE asset_id=<id>;`

### Step 1 分批描述(核心)
```bash
cd src/avalonia
# 每批独立落库;带重试(最多 3 次);失败批次单独重跑(幂等,骨架在则只补缺失段)
for batch in "0 360" "360 720" "720 1080" "1080 <end>"; do ... done
dotnet AssetsLibrarySystem.Console/bin/Debug/net10.0/AssetsLibrarySystem.Console.dll assets describe --library mygo --asset NN.mkv --start <s> --end <e>
```
- **预期**:每批约 20~25 段;24 分钟视频共约 85~95 段,时长 3~38s,无 >40s 段
- **中间态**:骨架先落库(空文本属正常),LLM 完成后合并回写;中途失败不丢骨架,重跑只补缺失段

### Step 2 向量化
```bash
dotnet AssetsLibrarySystem.Console/bin/Debug/net10.0/AssetsLibrarySystem.Console.dll assets vectorize-missing --library mygo
```
- 预期:段数 × 4 角度 ≈ 350~390 条 `text-embedding-v4@2048d`;失败重试(最多 3 次)

### Step 3 整体摘要
```bash
python scripts/rebuild_clip_overall_summary.py --asset-id <id>
```
- 预期:输出"场景数=N,模型=qwen3.7-flash,标签数≈15~20",摘要能概括该集主线剧情

## 监督标准(每素材必须检查)

| 检查项 | 合格线 |
|---|---|
| 段数 | 80~100(24 分钟),覆盖 0 ~ 时长末尾 |
| 时长分布 | 最短 ≥3s,最长 ≤40s,**无 >40s 段** |
| 描述非空 | 100%(每段 4 角度均有 text) |
| 质量抽查 | 抽 3 段(开头/中段/结尾)剧情、画面、镜头描述合理 |
| 向量化 | 段数×4 条左右,embedding_model 为 `text-embedding-v4@2048d` |
| 检索验证 | 用该集 2 个剧情关键词(如"天文馆 星空")Console 搜索,命中对应片段(desc 与关键词相关) |

## 已知坑(从 01/02 处理中总结)

1. **网络瞬时故障频繁**:`dashscope.aliyuncs.com`(API)正常,但
   `dashscope-file-mgr.oss-cn-beijing.aliyuncs.com`(视频上传)与 embedding 端点会间歇性
   SSL EOF / ConnectionResetError(10054) / ProxyError。**处理**:失败重试 2~3 次;
   用 `curl -s -o /dev/null -w "%{http_code}" --max-time 10 https://dashscope-file-mgr.oss-cn-beijing.aliyuncs.com/`
   探测(返回非 000 即恢复,403 属正常)。
2. **describe 命令链注意**:`cmd1 && cmd2` 中单批失败会短路;建议逐批执行并检查退出码,
   失败批次单独重跑而不是整链重跑。
3. **不要用 `-t:Compile` 验证 Avalonia 改动**;改动后完整 `dotnet build` + 实际启动验证。
4. **费用**:每素材描述约 1~5 元(取决于视频帧复杂度与段数)+ 向量化约 0.01 元 + 摘要约 0.1 元;
   11 个素材总计约 15~60 元,执行前可告知用户预算。
5. **整体摘要的已知局限**:模型对"人物发色 → 身份"对应不可靠(紫发/银发/棕发混用)、
   偶有跨集内容混入(如 02 的描述出现疑似第 3 集雨伞海画面)。剧情主线概括可用,人物级准确度不保证。

## 完成标准

- 03 ~ 13 共 11 个素材全部完成 Step 1~4 且监督项全过
- 汇总输出:每集剧情一句话概述 + 段数/费用统计
- 报告任何失败 3 次仍无法完成的素材,不静默跳过
