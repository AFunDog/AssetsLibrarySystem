"""一次性试跑脚本：用 OmniShotCut 对 01.mkv 做镜头边界检测，并与现有 PySceneDetect 结果对比。

用法（仓库根目录，使用独立 venv）：
    src/backend/.venv-omnishotcut/Scripts/python.exe scripts/try_omnishotcut.py

输出：检测段数、时长分布、耗时、内存峰值，并读取 DB 中现有分段做对比。
"""

from __future__ import annotations

import json
import sqlite3
import subprocess
import sys
import time
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[1]
VIDEO_PATH = r"D:\Data\全资源\MyGo素材\官方资源\mygo\01.mkv"
DB_PATH = REPO_ROOT / "data" / "asset_descriptions.db"


def video_meta(path: str) -> tuple[float, float]:
    """返回 (时长秒, fps)。"""
    out = subprocess.run(
        ["ffprobe", "-v", "error", "-show_entries", "format=duration:stream=r_frame_rate",
         "-of", "json", path],
        capture_output=True, text=True, check=True,
    ).stdout
    doc = json.loads(out)
    duration = float(doc["format"]["duration"])
    fps_str = doc["streams"][0]["r_frame_rate"]
    num, _, den = fps_str.partition("/")
    fps = float(num) / (float(den) if den else 1.0)
    return duration, fps


def main() -> int:
    import omnishotcut

    duration, fps = video_meta(VIDEO_PATH)
    total_frames = int(round(duration * fps))
    print(f"视频: 时长 {duration:.1f}s, fps={fps:.3f}, 总帧数≈{total_frames}", flush=True)

    t0 = time.perf_counter()
    cut_model = omnishotcut.load("uva-cv-lab/OmniShotCut")
    t_load = time.perf_counter() - t0
    print(f"模型加载/权重下载: {t_load:.1f}s", flush=True)

    t0 = time.perf_counter()
    ranges = cut_model.inference(VIDEO_PATH, mode="clean_shot")
    t_infer = time.perf_counter() - t0
    print(f"推理耗时: {t_infer:.1f}s", flush=True)

    if not ranges:
        print("未检测到任何边界（整段视为一个镜头）")
        return 0

    segs = [{"start_frame": s, "end_frame": e, "start_sec": s / fps, "end_sec": e / fps} for s, e in ranges]
    durs = [(e - s) / fps for s, e in ranges]
    print(f"OmniShotCut 段数: {len(segs)}")
    print(f"时长: 最短 {min(durs):.1f}s, 最长 {max(durs):.1f}s, 平均 {sum(durs)/len(durs):.1f}s")
    print(f"覆盖: {segs[0]['start_sec']:.1f}s ~ {segs[-1]['end_sec']:.1f}s")
    print("首 10 段:", [(round(s / fps, 1), round(e / fps, 1)) for s, e in ranges[:10]])
    print("尾 5 段:", [(round(s / fps, 1), round(e / fps, 1)) for s, e in ranges[-5:]])

    # 与 DB 现有分段对比
    conn = sqlite3.connect(DB_PATH)
    row = conn.execute(
        "SELECT description FROM asset_descriptions WHERE asset_id = 1720"
    ).fetchone()
    if row:
        doc = json.loads(row[0])
        cur = doc.get("segments", [])
        cur_durs = sorted(s.get("end_time", 0) - s.get("start_time", 0) for s in cur)
        print("\n--- 对比: DB 现有分段(PySceneDetect) ---")
        print(f"段数: {len(cur)}")
        print(f"时长: 最短 {min(cur_durs):.1f}s, 最长 {max(cur_durs):.1f}s, 平均 {sum(cur_durs)/len(cur_durs):.1f}s")
        # 切点对比:统计 OmniShotCut 边界中落在现有分段边界 ±1s 内的比例
        cur_bounds = set()
        for s in cur:
            cur_bounds.add(round(s.get("start_time", 0), 0))
            cur_bounds.add(round(s.get("end_time", 0), 0))
        omni_bounds = set()
        for s, e in ranges:
            omni_bounds.add(round(s / fps, 0))
            omni_bounds.add(round(e / fps, 0))
        overlap = len(cur_bounds & omni_bounds)
        print(f"切点重合(±0.5s): OmniShotCut {len(omni_bounds)} 个切点中 {overlap} 个与现有分段切点一致 ({overlap/max(len(omni_bounds),1)*100:.0f}%)")
    conn.close()
    return 0


if __name__ == "__main__":
    sys.exit(main())
