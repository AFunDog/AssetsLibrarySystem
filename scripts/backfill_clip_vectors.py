"""一次性脚本：为“视频剪辑”素材按当前 embedding 模型（默认 text-embedding-v4@2048d）补齐缺失的片段向量。

背景：用户切换 embedding 维度（1024 → 2048）后，旧模型下的片段向量不会被新模型检索到，
快速检索窗报“未找到符合条件的素材”。本脚本读取已有描述 JSON，逐角度调用 DashScope
embedding API，并按与 C# AssetDescriptionVectorStore 相同格式写入 asset_description_vectors。

用法（在仓库根目录）：
    python scripts/backfill_clip_vectors.py [--model text-embedding-v4] [--dim 2048] [--asset-id 1720]

幂等：同一素材同一角度在目标模型下已存在且 source_fingerprint 一致时跳过（不重复计费）。
"""

from __future__ import annotations

import argparse
import hashlib
import json
import sqlite3
import sys
import time
from datetime import datetime, timezone
from pathlib import Path

import numpy as np

REPO_ROOT = Path(__file__).resolve().parents[1]
DB_PATH = REPO_ROOT / "data" / "asset_descriptions.db"
ENV_PATH = REPO_ROOT / "src" / "backend" / ".env"
TARGET_MODEL_KEY = "text-embedding-v4@2048d"


def load_api_key() -> str:
    """从 src/backend/.env 读取 DASHSCOPE_API_KEY。"""
    if not ENV_PATH.exists():
        raise SystemExit(f"未找到 {ENV_PATH}，请先配置 DASHSCOPE_API_KEY")
    for line in ENV_PATH.read_text(encoding="utf-8").splitlines():
        line = line.strip()
        if line.startswith("DASHSCOPE_API_KEY="):
            return line.split("=", 1)[1].strip().strip('"').strip("'")
    raise SystemExit("src/backend/.env 中未配置 DASHSCOPE_API_KEY")


def compute_fingerprint(text: str) -> str:
    """与 C# ComputeFingerprint 一致：SHA256(UTF8(text)) 前 16 位 hex（大写）。"""
    return hashlib.sha256(text.encode("utf-8")).hexdigest()[:16].upper()


def enumerate_segment_angle_texts(description_json: str) -> list[tuple[str, str]]:
    """与 C# EnumerateSegmentAngleTexts 一致：返回 [(angle_type, text)]。

    angle_type = "seg{数组下标}_{角度}"；text 取对象 .text 或字符串值。
    """
    result: list[tuple[str, str]] = []
    raw = description_json.strip()
    if not raw.startswith("{"):
        return result
    try:
        document = json.loads(raw)
    except json.JSONDecodeError:
        return result
    segments = document.get("segments")
    if not isinstance(segments, list):
        return result

    for segment_index, segment in enumerate(segments):
        if not isinstance(segment, dict):
            continue
        for key, value in segment.items():
            if key in ("start_time", "end_time"):
                continue
            if isinstance(value, str):
                text = value.strip()
            elif isinstance(value, dict) and isinstance(value.get("text"), str):
                text = value["text"].strip()
            else:
                continue
            if text:
                result.append((f"seg{segment_index}_{key}", text))
    return result


def embed_text(api_key: str, model: str, dim: int, text: str) -> tuple[np.ndarray, int | None]:
    """调用 DashScope embedding，返回 (向量, token 数)。"""
    import dashscope
    from http import HTTPStatus
    import numpy as np

    response = dashscope.TextEmbedding.call(
        api_key=api_key,
        model=model,
        input=text,
        dimension=dim,
        timeout=300,
    )
    if response.status_code != HTTPStatus.OK:
        raise RuntimeError(f"DashScope 向量化失败: status={response.status_code}, body={response}")
    embeddings = response.output["embeddings"]
    if not embeddings:
        raise RuntimeError("DashScope 返回空向量")
    vector = np.asarray(embeddings[0]["embedding"], dtype=np.float32)
    usage = response.usage
    tokens = None
    if isinstance(usage, dict):
        tokens = usage.get("total_tokens") or usage.get("input_tokens")
    return vector, tokens


def main() -> int:
    parser = argparse.ArgumentParser(description="为视频剪辑素材补齐目标 embedding 模型的片段向量")
    parser.add_argument("--model", default="text-embedding-v4", help="embedding 模型名")
    parser.add_argument("--dim", type=int, default=2048, help="向量维度")
    parser.add_argument("--asset-id", type=int, default=None, help="只处理指定素材（调试用）")
    args = parser.parse_args()

    model_key = f"{args.model}@{args.dim}d"
    api_key = load_api_key()

    conn = sqlite3.connect(DB_PATH)
    conn.execute("PRAGMA busy_timeout = 30000")
    cur = conn.cursor()

    # 1. 收集视频剪辑素材（有描述）
    if args.asset_id is not None:
        assets = cur.execute(
            "SELECT a.id, a.asset_uid, a.asset_name FROM assets AS a WHERE a.id = ?", (args.asset_id,)
        ).fetchall()
    else:
        assets = cur.execute(
            """
            SELECT DISTINCT a.id, a.asset_uid, a.asset_name
            FROM assets AS a
            JOIN asset_descriptions AS d ON d.asset_id = a.id
            WHERE a.asset_type = '视频剪辑'
            ORDER BY a.id
            """
        ).fetchall()

    if not assets:
        print("没有找到视频剪辑素材。")
        return 0

    print(f"目标模型: {model_key}，素材数: {len(assets)}")

    total_called = 0
    total_skipped = 0
    total_tokens = 0
    ok_assets = 0
    failed_assets = 0

    for asset_id, asset_uid, asset_name in assets:
        row = cur.execute(
            "SELECT description, content_hash FROM asset_descriptions WHERE asset_id = ?", (asset_id,)
        ).fetchone()
        if row is None or not row[0]:
            continue
        description_json, content_hash = row

        angle_texts = enumerate_segment_angle_texts(description_json)
        if not angle_texts:
            print(f"  [跳过] {asset_name} (id={asset_id})：描述无可向量化角度")
            continue

        # 2. 现有目标模型向量（按角度索引）
        existing = {}
        for angle, fp, blob in cur.execute(
            "SELECT angle_type, source_fingerprint, vector_blob FROM asset_description_vectors "
            "WHERE asset_id = ? AND embedding_model = ?",
            (asset_id, model_key),
        ):
            existing[angle] = (fp, blob)

        documents = []
        for angle_type, text in angle_texts:
            fingerprint = compute_fingerprint(text)
            if angle_type in existing and existing[angle_type][0] == fingerprint:
                # 已存在且未变化：复用
                documents.append((angle_type, fingerprint, existing[angle_type][1]))
                total_skipped += 1
                continue

            try:
                vector, tokens = embed_text(api_key, args.model, args.dim, text)
            except Exception as exc:
                print(f"  [失败] {asset_name} {angle_type}: {exc}")
                failed_assets += 1
                break
            total_called += 1
            total_tokens += tokens or 0
            documents.append((angle_type, fingerprint, vector.tobytes()))
            print(f"  {asset_name} {angle_type}: {len(vector)}d (token={tokens})", flush=True)

        if not documents:
            continue

        # 3. 替换该素材在目标模型下的全部向量（与 C# ReplaceForAssetAsync 语义一致）
        now = datetime.now(timezone.utc).isoformat(timespec="microseconds")
        cur.execute(
            "DELETE FROM asset_description_vectors WHERE asset_id = ? AND embedding_model = ?",
            (asset_id, model_key),
        )
        for angle_type, fingerprint, blob in documents:
            cur.execute(
                "INSERT INTO asset_description_vectors "
                "(asset_id, angle_type, embedding_model, vector_dim, vector_blob, vectorized_at, content_hash, source_fingerprint) "
                "VALUES (?, ?, ?, ?, ?, ?, ?, ?)",
                (asset_id, angle_type, model_key, args.dim, blob, now, content_hash, fingerprint),
            )
        # 4. 同步 asset_metadata（与 C# UpdateAssetMetadataAsync 一致）
        cur.execute(
            """
            INSERT INTO asset_metadata (asset_id, tags_json, metadata_status, vector_state, created_at, updated_at)
            VALUES (?, '[]', 'described', 'indexed', ?, ?)
            ON CONFLICT(asset_id) DO UPDATE SET vector_state = excluded.vector_state, updated_at = excluded.updated_at
            """,
            (asset_id, now, now),
        )
        conn.commit()
        ok_assets += 1

    print("-" * 60)
    print(
        f"完成: 素材 {ok_assets}/{len(assets)}，API 调用 {total_called} 次，跳过复用 {total_skipped} 次，"
        f"累计 token {total_tokens}"
    )
    conn.close()
    return 0


if __name__ == "__main__":
    sys.exit(main())
