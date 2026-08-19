#!/usr/bin/env python3
"""合并已分别入库的图片分辨率变体，并补齐 asset_files。

规则必须与 C# ImageVariantGrouper 一致：
- 只处理 asset_type = 图片
- 同库、同目录、去掉末尾 _Nx / @Nx 后逻辑名相同的文件视为同一素材
- 不合并 _监控 等语义后缀
- 只改 SQLite，不删除磁盘文件
"""

from __future__ import annotations

import argparse
import os
import re
import shutil
import sqlite3
from collections import defaultdict
from datetime import datetime, timezone
from pathlib import Path

SCALE_SUFFIX_RE = re.compile(r"(?:_|@)(\d+)x$", re.IGNORECASE)

CREATE_ASSET_FILES = """
CREATE TABLE IF NOT EXISTS asset_files (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    asset_id INTEGER NOT NULL REFERENCES assets(id) ON DELETE CASCADE,
    file_path TEXT NOT NULL,
    file_name TEXT NOT NULL,
    scale_x INTEGER NOT NULL DEFAULT 1,
    width INTEGER NULL,
    height INTEGER NULL,
    file_size INTEGER NOT NULL,
    content_hash TEXT NOT NULL,
    modified_time_utc TEXT NOT NULL,
    is_primary INTEGER NOT NULL DEFAULT 0,
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL
);
DROP INDEX IF EXISTS ux_asset_files_file_path;
CREATE UNIQUE INDEX IF NOT EXISTS ux_asset_files_asset_path
    ON asset_files(asset_id, file_path);
CREATE INDEX IF NOT EXISTS ix_asset_files_file_path
    ON asset_files(file_path);
CREATE INDEX IF NOT EXISTS ix_asset_files_asset_id
    ON asset_files(asset_id);
"""


def parse_name(file_name: str) -> tuple[str, int, bool]:
    stem = Path(file_name).stem
    match = SCALE_SUFFIX_RE.search(stem)
    if not match:
        return stem, 1, False
    scale_x = int(match.group(1))
    if scale_x <= 0 or scale_x > 2_147_483_647:
        return stem, 1, False
    logical = stem[: match.start()]
    return logical, scale_x, True


def group_key(library_id: int, current_path: str) -> tuple[int, str, str]:
    path = Path(current_path)
    logical, _, _ = parse_name(path.name)
    parent = str(path.parent).replace("/", "\\").casefold()
    return library_id, parent, logical.casefold()


def pick_primary(rows: list[sqlite3.Row]) -> sqlite3.Row:
    originals = [row for row in rows if not parse_name(Path(row["current_path"]).name)[2]]
    if originals:
        return min(originals, key=lambda row: (row["file_size"] or 0, row["current_path"].casefold()))
    one_x = [row for row in rows if parse_name(Path(row["current_path"]).name)[1] == 1]
    if one_x:
        return min(one_x, key=lambda row: (row["file_size"] or 0, row["current_path"].casefold()))
    return min(
        rows,
        key=lambda row: (parse_name(Path(row["current_path"]).name)[1], row["current_path"].casefold()),
    )


def pick_survivor(rows: list[sqlite3.Row], primary: sqlite3.Row, described_ids: set[int]) -> sqlite3.Row:
    for row in rows:
        if row["current_path"].casefold() == primary["current_path"].casefold():
            return row
    described = [row for row in rows if row["id"] in described_ids]
    if described:
        return min(described, key=lambda row: row["id"])
    return min(rows, key=lambda row: row["id"])


def table_exists(connection: sqlite3.Connection, name: str) -> bool:
    row = connection.execute(
        "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = ?",
        (name,),
    ).fetchone()
    return row is not None


def resolve_db_path(explicit_path: str | None) -> Path:
    if explicit_path:
        return Path(explicit_path).expanduser().resolve()
    data_root = os.environ.get("DATA_ROOT")
    if data_root:
        return Path(data_root).expanduser().resolve() / "asset_descriptions.db"
    return Path(__file__).resolve().parent.parent / "data" / "asset_descriptions.db"


def create_backup(db_path: Path) -> Path:
    timestamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    backup_path = db_path.with_name(f"{db_path.name}.image-variants.{timestamp}.bak")
    shutil.copy2(db_path, backup_path)
    return backup_path


def has_description(connection: sqlite3.Connection, asset_id: int) -> bool:
    row = connection.execute(
        "SELECT 1 FROM asset_descriptions WHERE asset_id = ? LIMIT 1",
        (asset_id,),
    ).fetchone()
    return row is not None


def merge_loser(connection: sqlite3.Connection, survivor_id: int, loser_id: int) -> None:
    connection.execute(
        """
        UPDATE asset_descriptions
        SET asset_id = ?
        WHERE asset_id = ?
          AND NOT EXISTS (SELECT 1 FROM asset_descriptions WHERE asset_id = ?);
        """,
        (survivor_id, loser_id, survivor_id),
    )
    connection.execute(
        """
        UPDATE asset_description_vectors
        SET asset_id = ?
        WHERE asset_id = ?
          AND NOT EXISTS (
              SELECT 1
              FROM asset_description_vectors AS existing
              WHERE existing.asset_id = ?
                AND existing.angle_type = asset_description_vectors.angle_type
                AND existing.embedding_model = asset_description_vectors.embedding_model);
        """,
        (survivor_id, loser_id, survivor_id),
    )
    connection.execute(
        """
        UPDATE asset_metadata
        SET tags_json = (SELECT tags_json FROM asset_metadata WHERE asset_id = ?)
        WHERE asset_id = ?
          AND tags_json IN ('[]', '')
          AND EXISTS (
              SELECT 1 FROM asset_metadata
              WHERE asset_id = ? AND tags_json NOT IN ('[]', ''));
        """,
        (loser_id, survivor_id, loser_id),
    )
    connection.execute("DELETE FROM assets WHERE id = ?", (loser_id,))


def upsert_files(connection: sqlite3.Connection, asset_id: int, rows: list[sqlite3.Row], primary_path: str) -> int:
    now = datetime.now(timezone.utc).isoformat()
    connection.execute("DELETE FROM asset_files WHERE asset_id = ?", (asset_id,))
    attached = 0
    for row in rows:
        path = Path(row["current_path"])
        _, scale_x, _ = parse_name(path.name)
        is_primary = 1 if row["current_path"].casefold() == primary_path.casefold() else 0
        connection.execute(
            """
            INSERT INTO asset_files (
                asset_id, file_path, file_name, scale_x, width, height,
                file_size, content_hash, modified_time_utc, is_primary, created_at, updated_at)
            VALUES (?, ?, ?, ?, NULL, NULL, ?, ?, ?, ?, ?, ?);
            """,
            (
                asset_id,
                row["current_path"],
                path.name,
                scale_x,
                row["file_size"] or 0,
                row["content_hash"] or "",
                row["modified_time_utc"] or now,
                is_primary,
                now,
                now,
            ),
        )
        attached += 1
    return attached


def backfill_single_file(connection: sqlite3.Connection, row: sqlite3.Row) -> None:
    existing = connection.execute(
        "SELECT 1 FROM asset_files WHERE asset_id = ? LIMIT 1",
        (row["id"],),
    ).fetchone()
    if existing:
        return
    upsert_files(connection, row["id"], [row], row["current_path"])


def main() -> int:
    parser = argparse.ArgumentParser(description="合并图片分辨率变体并补齐 asset_files")
    parser.add_argument("--db", dest="db_path", help="Path to asset_descriptions.db")
    parser.add_argument("--dry-run", action="store_true", help="只打印将要合并的组，不写库")
    args = parser.parse_args()

    db_path = resolve_db_path(args.db_path)
    if not db_path.exists():
        print(f"数据库不存在：{db_path}")
        return 1

    connection = sqlite3.connect(db_path)
    connection.row_factory = sqlite3.Row
    try:
        if not table_exists(connection, "assets"):
            print("缺少 assets 表。")
            return 1

        rows = connection.execute(
            """
            SELECT id, library_id, asset_name, asset_type, current_path,
                   content_hash, file_size, modified_time_utc
            FROM assets
            ORDER BY id
            """
        ).fetchall()

        image_groups: dict[tuple[int, str, str], list[sqlite3.Row]] = defaultdict(list)
        others: list[sqlite3.Row] = []
        skipped_missing_path = 0
        for row in rows:
            if not row["current_path"]:
                skipped_missing_path += 1
                continue
            if row["asset_type"] == "图片":
                image_groups[group_key(row["library_id"], row["current_path"])].append(row)
            else:
                others.append(row)

        merge_groups = {key: items for key, items in image_groups.items() if len(items) > 1}
        print(f"图片组: {len(image_groups)}，其中需合并: {len(merge_groups)}，非图片: {len(others)}")
        for key, items in sorted(merge_groups.items(), key=lambda item: item[0]):
            names = ", ".join(Path(row["current_path"]).name for row in items)
            print(f"  合并 {key[2]} <- {names}")

        if args.dry_run:
            print("dry-run 结束，未写库。")
            return 0

        backup_path = create_backup(db_path)
        print(f"Backup created: {backup_path}")

        connection.execute("PRAGMA foreign_keys = ON;")
        connection.executescript(CREATE_ASSET_FILES)

        groups_merged = 0
        assets_deleted = 0
        files_attached = 0

        for items in merge_groups.values():
            described_ids = {row["id"] for row in items if has_description(connection, row["id"])}
            primary = pick_primary(items)
            survivor = pick_survivor(items, primary, described_ids)
            for loser in items:
                if loser["id"] == survivor["id"]:
                    continue
                merge_loser(connection, survivor["id"], loser["id"])
                assets_deleted += 1
            files_attached += upsert_files(connection, survivor["id"], items, primary["current_path"])
            connection.execute(
                """
                UPDATE assets
                SET current_path = ?, asset_name = ?, updated_at = ?
                WHERE id = ?
                """,
                (
                    primary["current_path"],
                    Path(primary["current_path"]).name,
                    datetime.now(timezone.utc).isoformat(),
                    survivor["id"],
                ),
            )
            groups_merged += 1

        for items in image_groups.values():
            if len(items) == 1:
                backfill_single_file(connection, items[0])
                files_attached += 1

        for row in others:
            backfill_single_file(connection, row)
            files_attached += 1

        connection.commit()
        violations = connection.execute("PRAGMA foreign_key_check;").fetchall()
        if violations:
            raise RuntimeError(f"Foreign-key check failed: {violations}")

        print(
            "Migration completed: "
            f"groups_merged={groups_merged}, assets_deleted={assets_deleted}, "
            f"files_attached={files_attached}, skipped_missing_path={skipped_missing_path}"
        )
        return 0
    finally:
        connection.close()


if __name__ == "__main__":
    raise SystemExit(main())
