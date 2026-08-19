"""清理本程序历史写入的素材旁 .uid 侧写。

安全约束：
- 只处理已登记素材库根目录内、扩展名为 .uid 的文件
- 只删除 JSON 且 createdBy=AssetsLibrarySystem 的侧写
- 文件过大（超过 8KB）直接跳过，避免误伤
- 绝不删除对应素材本体（去掉末尾 .uid 后的那个文件）
- 默认 dry-run；传入 --apply 才真正删除
"""

from __future__ import annotations

import argparse
import json
import sqlite3
from pathlib import Path

SYSTEM_CREATED_BY = "AssetsLibrarySystem"
MAX_SIDECAR_BYTES = 8 * 1024


def load_library_roots(db_path: Path) -> list[tuple[int, str, Path]]:
    connection = sqlite3.connect(db_path)
    try:
        rows = connection.execute("SELECT id, name, root_path FROM libraries").fetchall()
    finally:
        connection.close()
    return [(int(row[0]), str(row[1]), Path(row[2])) for row in rows]


def is_owned_sidecar(path: Path) -> tuple[bool, str]:
    if path.suffix.lower() != ".uid":
        return False, "扩展名不是 .uid"

    try:
        size = path.stat().st_size
    except OSError as exc:
        return False, f"无法读取大小: {exc}"

    if size <= 0 or size > MAX_SIDECAR_BYTES:
        return False, f"大小异常({size} bytes)"

    try:
        text = path.read_text(encoding="utf-8")
        document = json.loads(text)
    except (OSError, UnicodeError, json.JSONDecodeError) as exc:
        return False, f"不是可解析的侧写 JSON: {exc}"

    if not isinstance(document, dict):
        return False, "JSON 根节点不是对象"

    created_by = document.get("createdBy")
    if created_by != SYSTEM_CREATED_BY:
        return False, f"createdBy 不是本程序: {created_by!r}"

    uid = document.get("uid")
    if not isinstance(uid, str) or not uid.startswith("asset_"):
        return False, f"uid 格式不像本程序侧写: {uid!r}"

    return True, "ok"


def collect_sidecars(root: Path) -> list[Path]:
    if not root.is_dir():
        return []
    return sorted(path for path in root.rglob("*.uid") if path.is_file())


def main() -> int:
    parser = argparse.ArgumentParser(description="清理本程序历史写入的 .uid 侧写")
    parser.add_argument(
        "--db",
        default=str(Path(__file__).resolve().parents[1] / "data" / "asset_descriptions.db"),
        help="SQLite 数据库路径",
    )
    parser.add_argument("--apply", action="store_true", help="真正删除；默认只预览")
    args = parser.parse_args()

    db_path = Path(args.db)
    if not db_path.is_file():
        print(f"数据库不存在：{db_path}")
        return 1

    libraries = load_library_roots(db_path)
    if not libraries:
        print("没有已登记素材库。")
        return 0

    deleted = 0
    skipped = 0
    missing_roots = 0

    for library_id, name, root in libraries:
        print(f"库 {library_id} {name} -> {root}")
        if not root.is_dir():
            print("  目录不存在，跳过")
            missing_roots += 1
            continue

        candidates = collect_sidecars(root)
        print(f"  发现 {len(candidates)} 个 *.uid")
        cleaned_here = 0
        for sidecar in candidates:
            owned, reason = is_owned_sidecar(sidecar)
            if not owned:
                print(f"  跳过 {sidecar} ({reason})")
                skipped += 1
                continue

            if sidecar.suffix.lower() != ".uid":
                print(f"  跳过 {sidecar}（拒绝删除非 .uid 路径）")
                skipped += 1
                continue

            if args.apply:
                sidecar.unlink()
            cleaned_here += 1
            deleted += 1

        print(f"  本库可清理 {cleaned_here} 个")

    mode = "已删除" if args.apply else "预览将删除"
    print(f"{mode}: {deleted}；跳过: {skipped}；缺失库目录: {missing_roots}")
    if not args.apply and deleted:
        print("确认无误后再次运行并加上 --apply。")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
