#!/usr/bin/env python3
"""按时间范围从视频中截取片段（智能体/脚本调用用）。

用法:
  python extract_clip.py --input <视频路径> --start <秒> --end <秒> [--output <输出路径>] [--reencode]

说明:
  - 默认 --codec copy（关键帧对齐，速度快）；--reencode 用 libx264 精确重编码（慢但逐帧准确）
  - --start/--end 支持 "123.4" 或 "00:02:03.4" 两种格式
  - 输出默认放在输入文件同目录: <原名>_<start>-<end>s.mp4
"""
import argparse
import shutil
import subprocess
import sys
from pathlib import Path


def parse_seconds(value: str) -> float:
    """解析秒数: 支持 '123.4' 或 'HH:MM:SS.mmm'。"""
    value = value.strip()
    if ":" in value:
        parts = value.split(":")
        if len(parts) == 3:
            h, m, s = parts
            return int(h) * 3600 + int(m) * 60 + float(s)
        if len(parts) == 2:
            m, s = parts
            return int(m) * 60 + float(s)
    return float(value)


def format_ffmpeg_time(seconds: float) -> str:
    h = int(seconds // 3600)
    m = int((seconds % 3600) // 60)
    s = seconds % 60
    return f"{h:02d}:{m:02d}:{s:06.3f}"


def extract_clip(input_path: Path, start: float, end: float, output_path: Path, reencode: bool) -> Path:
    if not input_path.exists():
        raise FileNotFoundError(f"输入视频不存在: {input_path}")

    duration = end - start
    if duration <= 0:
        raise ValueError(f"end 必须大于 start: start={start}, end={end}")

    output_path = output_path.resolve()
    output_path.parent.mkdir(parents=True, exist_ok=True)

    cmd = [
        "ffmpeg", "-y",
        "-ss", format_ffmpeg_time(start),
        "-i", str(input_path),
        "-t", format_ffmpeg_time(duration),
    ]
    if reencode:
        cmd += ["-c:v", "libx264", "-crf", "18", "-preset", "fast", "-c:a", "aac"]
    else:
        cmd += ["-c", "copy"]
    cmd += [str(output_path)]

    print(f"执行: {' '.join(cmd)}", file=sys.stderr)
    proc = subprocess.run(cmd, capture_output=True, text=True)
    if proc.returncode != 0:
        raise RuntimeError(f"ffmpeg 失败(exit={proc.returncode}): {proc.stderr[-800:]}")

    if not output_path.exists():
        raise RuntimeError("ffmpeg 退出码为 0 但输出文件不存在")

    return output_path


def main() -> int:
    parser = argparse.ArgumentParser(description="按时间范围从视频中截取片段")
    parser.add_argument("--input", required=True, help="输入视频路径")
    parser.add_argument("--start", required=True, help="开始时间(秒 或 HH:MM:SS)")
    parser.add_argument("--end", required=True, help="结束时间(秒 或 HH:MM:SS)")
    parser.add_argument("--output", default=None, help="输出路径(默认: 输入同目录 <原名>_<start>-<end>s.mp4)")
    parser.add_argument("--reencode", action="store_true", help="用 libx264 精确重编码(默认 fast copy)")
    args = parser.parse_args()

    if shutil.which("ffmpeg") is None:
        print("错误: 未找到 ffmpeg，请先安装并加入 PATH", file=sys.stderr)
        return 2

    start = parse_seconds(args.start)
    end = parse_seconds(args.end)

    input_path = Path(args.input)
    if args.output:
        output_path = Path(args.output)
    else:
        output_path = input_path.with_name(
            f"{input_path.stem}_{start:g}-{end:g}s.mp4")

    try:
        result = extract_clip(input_path, start, end, output_path, args.reencode)
        print(f"已截取: {result} (时长 {end - start:.2f}s, 大小 {result.stat().st_size / 1024 / 1024:.1f} MB)")
        return 0
    except (FileNotFoundError, ValueError, RuntimeError) as exc:
        print(f"错误: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
