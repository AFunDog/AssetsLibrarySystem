using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AssetsLibrarySystem.Application.Infrastructure;
using AssetsLibrarySystem.Application.Models;
using AssetsLibrarySystem.Application.Services.Infrastructure;
using Microsoft.Data.Sqlite;
using Serilog;

namespace AssetsLibrarySystem.Application.Services.AssetLibrary;

public sealed class AssetLibraryService : IAssetLibraryService
{
    private const string SystemCreatedBy = "AssetsLibrarySystem";
    private const long MaxLegacyUidSidecarBytes = 8 * 1024;

    private IDatabaseWriteQueue WriteQueue { get; }
    private IAssetDatabase AssetDatabase { get; }
    private ISearchModelOptionsProvider? SearchModelOptionsProvider { get; }
    private JsonSerializerOptions JsonOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };
    private AssetFileScanner FileScanner { get; } = new();
    private AssetContentHasher ContentHasher { get; } = new();

    public AssetLibraryService(
        IDatabaseWriteQueue writeQueue,
        IAssetDatabase assetDatabase,
        ISearchModelOptionsProvider? searchModelOptionsProvider = null)
    {
        WriteQueue = writeQueue;
        AssetDatabase = assetDatabase;
        SearchModelOptionsProvider = searchModelOptionsProvider;
    }

    public async Task<IReadOnlyList<LibraryWorkspace>> GetLibrariesAsync(CancellationToken ct = default)
    {
        await using var connection = await AssetDatabase.OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT l.id, l.name, l.root_path, l.kind, COUNT(a.id)
            FROM libraries AS l
            LEFT JOIN assets AS a ON a.library_id = l.id
            GROUP BY l.id, l.name, l.root_path, l.kind
            ORDER BY l.name;
            """;
        await using var reader = await command.ExecuteReaderAsync(ct);
        var items = new List<LibraryWorkspace>();
        while (await reader.ReadAsync(ct))
        {
            items.Add(new LibraryWorkspace(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                "素材库信息已存储在数据库中。", "已登记目录", reader.GetInt32(4), ParseLibraryKind(reader.GetString(3))));
        }
        return items;
    }

    public async Task<LibraryWorkspace> AddLibraryAsync(string folderPath, CancellationToken ct = default)
        => await AddLibraryAsync(folderPath, LibraryKind.Standard, ct);

    public async Task<LibraryWorkspace> AddLibraryAsync(string folderPath, LibraryKind kind, CancellationToken ct = default)
    {
        var normalizedPath = Path.GetFullPath(folderPath);
        if (!Directory.Exists(normalizedPath))
        {
            throw new DirectoryNotFoundException($"目录不存在：{normalizedPath}");
        }

        var items = await GetLibrariesAsync(ct);
        var existing = items.FirstOrDefault(item =>
            string.Equals(item.RootPath, normalizedPath, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            return new LibraryWorkspace(
                existing.Id,
                existing.Name,
                existing.RootPath,
                "目录已存在，可直接扫描。",
                "已登记目录",
                0,
                existing.Kind);
        }

        var name = BuildLibraryName(normalizedPath, items);
        var now = DateTimeOffset.UtcNow.ToString("O");
        var id = await WriteQueue.EnqueueAsync(async token =>
        {
            await using var connection = await AssetDatabase.OpenConnectionAsync(token);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO libraries (name, root_path, kind, created_at, updated_at)
                VALUES ($name, $root_path, $kind, $created_at, $updated_at);
                SELECT last_insert_rowid();
                """;
            AddParameter(command, "$name", name);
            AddParameter(command, "$root_path", normalizedPath);
            AddParameter(command, "$kind", FormatLibraryKind(kind));
            AddParameter(command, "$created_at", now);
            AddParameter(command, "$updated_at", now);
            return Convert.ToInt64(await command.ExecuteScalarAsync(token), CultureInfo.InvariantCulture);
        }, ct);
        return new LibraryWorkspace(id, name, normalizedPath, "目录已登记，等待首次扫描。", "已登记目录", 0, kind);
    }

    public Task<IReadOnlyList<ManagedAssetRecord>> ScanLibraryAsync(LibraryWorkspace library, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.Run<IReadOnlyList<ManagedAssetRecord>>(async () => await BuildRecordsForDirectoryAsync(library, ct), ct);
    }

    private async Task<List<ManagedAssetRecord>> BuildRecordsForDirectoryAsync(LibraryWorkspace library, CancellationToken ct)
    {
        await AssetDatabase.EnsureSchemaAsync(ct);

        var stats = new ScanHashStats();
        var scanAt = DateTimeOffset.UtcNow;
        var descriptionTableExists = DescriptionTableExists();
        var records = new ConcurrentBag<ManagedAssetRecord>();
        var isClipLibrary = library.Kind == LibraryKind.Clip;
        var paths = FileScanner.EnumerateSupportedFiles(library.RootPath, videosOnly: isClipLibrary)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var imageCandidates = new List<ImageVariantCandidate>();
        var otherPaths = new List<string>();
        foreach (var path in paths)
        {
            if (!isClipLibrary && FileScanner.Classify(path) == "图片")
            {
                imageCandidates.Add(new ImageVariantCandidate(path, new FileInfo(path).Length));
            }
            else
            {
                otherPaths.Add(path);
            }
        }

        var groups = new List<(string PrimaryPath, IReadOnlyList<ImageVariantMember> Members)>(
            otherPaths.Count + imageCandidates.Count);
        foreach (var imageGroup in ImageVariantGrouper.GroupImages(imageCandidates))
        {
            groups.Add((imageGroup.PrimaryPath, imageGroup.Members));
        }

        foreach (var path in otherPaths)
        {
            var fileName = Path.GetFileName(path);
            var parsed = ImageVariantGrouper.Parse(fileName);
            var member = new ImageVariantMember(
                Path.GetFullPath(path),
                Path.GetDirectoryName(Path.GetFullPath(path)) ?? string.Empty,
                fileName,
                parsed.LogicalName,
                parsed.ScaleX,
                parsed.HasExplicitScale,
                new FileInfo(path).Length);
            groups.Add((member.FullPath, [member]));
        }

        await Parallel.ForEachAsync(groups, new ParallelOptions
        {
            CancellationToken = ct,
            MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount)
        }, async (group, token) =>
        {
            var record = await ImportOrRefreshAssetAsync(
                library, group.PrimaryPath, group.Members, scanAt, descriptionTableExists, stats, token);
            records.Add(record);
        });

        var orderedRecords = records
            .OrderBy(item => item.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        Log.Debug(
            "素材库扫描 hash 统计: libraryId={LibraryId}, libraryName={LibraryName}, totalFiles={TotalFiles}, recomputedHashCount={RecomputedHashCount}, reusedHashCount={ReusedHashCount}, skippedPersistCount={SkippedPersistCount}",
            library.Id,
            library.Name,
            orderedRecords.Count,
            stats.RecomputedHashCount,
            stats.ReusedHashCount,
            stats.SkippedPersistCount);

        return orderedRecords;
    }

    private async Task<ManagedAssetRecord> ImportOrRefreshAssetAsync(
        LibraryWorkspace library,
        string fullPath,
        IReadOnlyList<ImageVariantMember> members,
        DateTimeOffset scanAt,
        bool descriptionTableExists,
        ScanHashStats stats,
        CancellationToken ct)
    {
        var normalizedPath = Path.GetFullPath(fullPath);
        var relativePath = Path.GetRelativePath(library.RootPath, normalizedPath);
        var fileInfo = new FileInfo(normalizedPath);
        foreach (var member in members)
        {
            TryDeleteLegacyUidSidecar(member.FullPath);
        }
        var assetType = library.Kind == LibraryKind.Clip
            ? FileScanner.ClassifyForClipLibrary(normalizedPath)
            : FileScanner.Classify(normalizedPath);
        var extension = fileInfo.Extension.TrimStart('.').ToLowerInvariant();

        var currentHash = string.Empty;
        var stage = "已识别";
        var aiState = "身份已确认";
        await using var connection = await AssetDatabase.OpenConnectionAsync(ct);

        var memberPaths = members.Count == 0
            ? [normalizedPath]
            : members.Select(item => item.FullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var matches = FindAssetsTouchingPaths(connection, library.Id, memberPaths);
        AssetDbRecord? assetRecord;
        if (matches.Count > 1)
        {
            assetRecord = PickSurvivor(connection, matches, normalizedPath);
            var losers = matches.Where(item => item.Id != assetRecord.Id).ToList();
            await MergeDuplicateAssetsAsync(assetRecord, losers, ct);
        }
        else
        {
            assetRecord = matches.Count == 1 ? matches[0] : TryGetAssetByPath(connection, library.Id, normalizedPath);
        }
        if (assetRecord is not null)
        {
            assetType = PreserveManualVideoType(assetRecord, assetType);
            if (AssetContentHasher.CanReuseStoredHash(assetRecord.FileSize, assetRecord.ModifiedTimeUtc, fileInfo))
            {
                currentHash = assetRecord.ContentHash;
                stats.IncrementReusedHashCount();
                ContentHasher.CacheHash(normalizedPath, fileInfo, currentHash);
                assetRecord = await PersistIfSnapshotChangedAsync(
                    library, assetRecord, fileInfo, normalizedPath, assetType,
                    contentHash: currentHash, observedHash: currentHash, status: "ok",
                    scanAt, stats, ct);
                stage = "已同步";
                aiState = "身份已确认";
            }
            else
            {
                currentHash = ContentHasher.GetHash(normalizedPath, fileInfo, stats);
                if (string.Equals(assetRecord.ContentHash, currentHash, StringComparison.OrdinalIgnoreCase))
                {
                    assetRecord = await PersistIfSnapshotChangedAsync(
                        library, assetRecord, fileInfo, normalizedPath, assetType,
                        contentHash: assetRecord.ContentHash, observedHash: currentHash, status: "ok",
                        scanAt, stats, ct);
                    stage = "已同步";
                    aiState = "身份已确认";
                }
                else
                {
                    assetRecord = await CreateOrUpdateAssetAsync(
                        library,
                        assetUid: assetRecord.AssetUid,
                        assetName: fileInfo.Name,
                        assetType: assetType,
                        currentPath: normalizedPath,
                        contentHash: currentHash,
                        observedHash: currentHash,
                        fileSize: fileInfo.Length,
                        modifiedTimeUtc: fileInfo.LastWriteTimeUtc,
                        status: "changed",
                        scanAt: scanAt,
                        createdAt: assetRecord.CreatedAt,
                        createdBy: assetRecord.CreatedBy,
                        uidVersion: assetRecord.UidVersion);
                    await InvalidateStaleDescriptionAndVectorsAsync(assetRecord.Id, scanAt, ct);
                    stage = "内容已变化";
                    aiState = "描述已过期，需重新生成";
                }
            }
        }
        else
        {
            currentHash = ContentHasher.GetHash(normalizedPath, fileInfo, stats);
            assetRecord = TryGetAssetByContentHash(connection, library.Id, currentHash, normalizedPath);
            if (assetRecord is not null)
            {
                assetType = PreserveManualVideoType(assetRecord, assetType);
                assetRecord = await PersistIfSnapshotChangedAsync(
                    library, assetRecord, fileInfo, normalizedPath, assetType,
                    contentHash: assetRecord.ContentHash, observedHash: currentHash, status: "ok",
                    scanAt, stats, ct);
                stage = "已移动";
                aiState = "身份已确认";
            }
            else
            {
                assetRecord = await CreateOrUpdateAssetAsync(
                    library,
                    assetUid: GenerateAssetUid(),
                    assetName: fileInfo.Name,
                    assetType: assetType,
                    currentPath: normalizedPath,
                    contentHash: currentHash,
                    observedHash: currentHash,
                    fileSize: fileInfo.Length,
                    modifiedTimeUtc: fileInfo.LastWriteTimeUtc,
                    status: "ok",
                    scanAt: scanAt);
                await EnsureAssetMetadataAsync(assetRecord.Id, "pending", scanAt, ct);
                stage = "新素材";
                aiState = "待生成描述与向量";
            }
        }

        var variants = await ReplaceAssetFilesAsync(assetRecord.Id, members, normalizedPath, scanAt, stats, ct);

        var descriptionMetaStatus = descriptionTableExists
            ? ReadDescriptionMetadataStatus(connection, assetRecord.Id)
            : null;
        var isDescribed = descriptionTableExists && HasDescription(connection, assetRecord.Id);
        var isDescriptionStale = string.Equals(descriptionMetaStatus, "stale", StringComparison.OrdinalIgnoreCase)
            || string.Equals(assetRecord.Status, "changed", StringComparison.OrdinalIgnoreCase);
        var isVectorized = HasVector(connection, assetRecord.Id) && !isDescriptionStale;
        var metadataTags = ReadMetadataTags(connection, assetRecord.Id);
        var subtype = ReadMetadataSubtype(connection, assetRecord.Id);
        var tags = AssetRecordFormatter.BuildTags(assetType, extension, metadataTags);
        var summary = AssetRecordFormatter.BuildSummary(assetType, fileInfo.Length, fileInfo.LastWriteTime, assetRecord.AssetUid, assetRecord.Status);

        if (isDescribed && isDescriptionStale)
        {
            stage = string.IsNullOrWhiteSpace(stage) || stage is "已同步" or "已识别" or "已移动" ? "内容已变化" : stage;
            aiState = "描述已过期，需重新生成";
        }
        else if (isDescribed)
        {
            aiState = "已生成描述";
        }

        return new ManagedAssetRecord
        {
            DatabaseId = assetRecord.Id,
            AssetUid = assetRecord.AssetUid,
            Name = fileInfo.Name,
            LibraryId = library.Id,
            LibraryName = library.Name,
            AssetType = assetType,
            RelativePath = relativePath,
            LocalPath = normalizedPath,
            Variants = variants,
            ContentHash = assetRecord.ContentHash,
            ObservedHash = assetRecord.ObservedHash,
            MetadataStatus = assetRecord.Status,
            FileSize = fileInfo.Length,
            ModifiedTimeUtc = fileInfo.LastWriteTimeUtc,
            IsDescribed = isDescribed,
            IsVectorized = isVectorized,
            Summary = summary,
            Subtype = subtype,
            Tags = new(tags),
            Stage = stage,
            AiState = aiState
        };
    }

    private async Task<AssetDbRecord> PersistIfSnapshotChangedAsync(
        LibraryWorkspace library,
        AssetDbRecord assetRecord,
        FileInfo fileInfo,
        string normalizedPath,
        string assetType,
        string contentHash,
        string observedHash,
        string status,
        DateTimeOffset scanAt,
        ScanHashStats stats,
        CancellationToken ct)
    {
        if (IsSameAssetSnapshot(
                assetRecord,
                library.Id,
                fileInfo.Name,
                assetType,
                normalizedPath,
                contentHash,
                observedHash,
                fileInfo.Length,
                fileInfo.LastWriteTimeUtc,
                status))
        {
            stats.IncrementSkippedPersistCount();
            return assetRecord;
        }

        var updated = await CreateOrUpdateAssetAsync(
            library,
            assetUid: assetRecord.AssetUid,
            assetName: fileInfo.Name,
            assetType: assetType,
            currentPath: normalizedPath,
            contentHash: contentHash,
            observedHash: observedHash,
            fileSize: fileInfo.Length,
            modifiedTimeUtc: fileInfo.LastWriteTimeUtc,
            status: status,
            scanAt: scanAt,
            createdAt: assetRecord.CreatedAt,
            createdBy: assetRecord.CreatedBy,
            uidVersion: assetRecord.UidVersion);
        await EnsureAssetMetadataAsync(updated.Id, "ready", scanAt, ct);
        return updated;
    }

    private Task<AssetDbRecord> CreateOrUpdateAssetAsync(
        LibraryWorkspace library,
        string assetUid,
        string assetName,
        string assetType,
        string currentPath,
        string contentHash,
        string observedHash,
        long fileSize,
        DateTime modifiedTimeUtc,
        string status,
        DateTimeOffset scanAt,
        DateTimeOffset? createdAt = null,
        string? createdBy = null,
        int uidVersion = 1,
        CancellationToken ct = default)
    {
        return WriteQueue.EnqueueAsync(async token =>
        {
            var actualCreatedAt = createdAt ?? scanAt;
            var actualCreatedBy = string.IsNullOrWhiteSpace(createdBy) ? SystemCreatedBy : createdBy;

            await using var connection = await AssetDatabase.OpenConnectionAsync(token);

            await using var command = connection.CreateCommand();
            command.CommandText = """
            INSERT INTO assets (
                asset_uid,
                library_id,
                asset_name,
                asset_type,
                current_path,
                content_hash,
                observed_hash,
                file_size,
                modified_time_utc,
                status,
                created_at,
                updated_at,
                created_by,
                uid_version
            )
            VALUES (
                $asset_uid,
                $library_id,
                $asset_name,
                $asset_type,
                $current_path,
                $content_hash,
                $observed_hash,
                $file_size,
                $modified_time_utc,
                $status,
                $created_at,
                $updated_at,
                $created_by,
                $uid_version
            )
            ON CONFLICT(asset_uid) DO UPDATE SET
                library_id = excluded.library_id,
                asset_name = excluded.asset_name,
                asset_type = excluded.asset_type,
                current_path = excluded.current_path,
                content_hash = excluded.content_hash,
                observed_hash = excluded.observed_hash,
                file_size = excluded.file_size,
                modified_time_utc = excluded.modified_time_utc,
                status = excluded.status,
                updated_at = excluded.updated_at,
                uid_version = excluded.uid_version;
            """;

            AddParameter(command, "$asset_uid", assetUid);
            AddParameter(command, "$library_id", library.Id);
            AddParameter(command, "$asset_name", assetName);
            AddParameter(command, "$asset_type", assetType);
            AddParameter(command, "$current_path", currentPath);
            AddParameter(command, "$content_hash", contentHash);
            AddParameter(command, "$observed_hash", observedHash);
            AddParameter(command, "$file_size", fileSize);
            AddParameter(command, "$modified_time_utc", modifiedTimeUtc.ToString("O"));
            AddParameter(command, "$status", status);
            AddParameter(command, "$created_at", actualCreatedAt.ToString("O"));
            AddParameter(command, "$updated_at", scanAt.ToString("O"));
            AddParameter(command, "$created_by", actualCreatedBy);
            AddParameter(command, "$uid_version", uidVersion);
            await command.ExecuteNonQueryAsync(token);

            await using var idCommand = connection.CreateCommand();
            idCommand.CommandText = "SELECT id FROM assets WHERE asset_uid = $asset_uid LIMIT 1;";
            AddParameter(idCommand, "$asset_uid", assetUid);
            var id = Convert.ToInt64(await idCommand.ExecuteScalarAsync(token), CultureInfo.InvariantCulture);

            return new AssetDbRecord(
                id,
                assetUid,
                library.Id,
                assetName,
                assetType,
                currentPath,
                contentHash,
                observedHash,
                fileSize,
                modifiedTimeUtc,
                status,
                actualCreatedAt,
                scanAt,
                actualCreatedBy,
                uidVersion);
        }, ct).AsTask();
    }

    private Task EnsureAssetMetadataAsync(long assetId, string metadataStatus, DateTimeOffset scanAt, CancellationToken ct)
    {
        return WriteQueue.EnqueueAsync(async token =>
        {
            await using var connection = await AssetDatabase.OpenConnectionAsync(token);

            await using var command = connection.CreateCommand();
            command.CommandText = """
            INSERT INTO asset_metadata (
                asset_id,
                tags_json,
                metadata_status,
                vector_state,
                created_at,
                updated_at
            )
            VALUES (
                $asset_id,
                '[]',
                $metadata_status,
                'pending',
                $created_at,
                $updated_at
            )
            ON CONFLICT(asset_id) DO UPDATE SET
                metadata_status = excluded.metadata_status,
                updated_at = excluded.updated_at;
            """;

            AddParameter(command, "$asset_id", assetId);
            AddParameter(command, "$metadata_status", metadataStatus);
            AddParameter(command, "$created_at", scanAt.ToString("O"));
            AddParameter(command, "$updated_at", scanAt.ToString("O"));
            await command.ExecuteNonQueryAsync(token);
        }, ct).AsTask();
    }

    /// <summary>
    /// 文件内容变化后：标记描述过期、向量 pending 并删除旧向量，避免检索命中过时语义。
    /// </summary>
    private Task InvalidateStaleDescriptionAndVectorsAsync(long assetId, DateTimeOffset scanAt, CancellationToken ct)
    {
        return WriteQueue.EnqueueAsync(async token =>
        {
            await using var connection = await AssetDatabase.OpenConnectionAsync(token);
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(token).ConfigureAwait(false);
            var updatedAt = scanAt.ToString("O");

            await using (var descCmd = connection.CreateCommand())
            {
                descCmd.Transaction = transaction;
                descCmd.CommandText = """
                    UPDATE asset_descriptions
                    SET metadata_status = 'stale'
                    WHERE asset_id = $asset_id;
                    """;
                AddParameter(descCmd, "$asset_id", assetId);
                await descCmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }

            await using (var metaCmd = connection.CreateCommand())
            {
                metaCmd.Transaction = transaction;
                metaCmd.CommandText = """
                    INSERT INTO asset_metadata (
                        asset_id,
                        tags_json,
                        metadata_status,
                        vector_state,
                        created_at,
                        updated_at
                    )
                    VALUES (
                        $asset_id,
                        '[]',
                        'stale',
                        'pending',
                        $updated_at,
                        $updated_at
                    )
                    ON CONFLICT(asset_id) DO UPDATE SET
                        metadata_status = 'stale',
                        vector_state = 'pending',
                        updated_at = excluded.updated_at;
                    """;
                AddParameter(metaCmd, "$asset_id", assetId);
                AddParameter(metaCmd, "$updated_at", updatedAt);
                await metaCmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }

            await using (var vectorCmd = connection.CreateCommand())
            {
                vectorCmd.Transaction = transaction;
                vectorCmd.CommandText = """
                    DELETE FROM asset_description_vectors
                    WHERE asset_id = $asset_id;
                    """;
                AddParameter(vectorCmd, "$asset_id", assetId);
                await vectorCmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }

            await transaction.CommitAsync(token).ConfigureAwait(false);
            Log.Information("素材内容变化，已失效描述与向量: assetId={AssetId}", assetId);
        }, ct).AsTask();
    }

    private static bool IsSameAssetSnapshot(
        AssetDbRecord assetRecord,
        long libraryId,
        string assetName,
        string assetType,
        string currentPath,
        string contentHash,
        string observedHash,
        long fileSize,
        DateTime modifiedTimeUtc,
        string status)
    {
        return assetRecord.LibraryId == libraryId &&
               string.Equals(assetRecord.AssetName, assetName, StringComparison.Ordinal) &&
               string.Equals(assetRecord.AssetType, assetType, StringComparison.Ordinal) &&
               string.Equals(assetRecord.CurrentPath, currentPath, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(assetRecord.ContentHash, contentHash, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(assetRecord.ObservedHash, observedHash, StringComparison.OrdinalIgnoreCase) &&
               assetRecord.FileSize == fileSize &&
               assetRecord.ModifiedTimeUtc == modifiedTimeUtc &&
               string.Equals(assetRecord.Status, status, StringComparison.OrdinalIgnoreCase);
    }

    private string[] ReadMetadataTags(SqliteConnection connection, long assetId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT tags_json
            FROM asset_metadata
            WHERE asset_id = $asset_id
            LIMIT 1;
            """;
        AddParameter(command, "$asset_id", assetId);

        var tagsJson = command.ExecuteScalar() as string;
        if (string.IsNullOrWhiteSpace(tagsJson))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<string[]>(tagsJson, JsonOptions) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static string ReadMetadataSubtype(SqliteConnection connection, long assetId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT subtype
            FROM asset_metadata
            WHERE asset_id = $asset_id
            LIMIT 1;
            """;
        AddParameter(command, "$asset_id", assetId);
        var value = command.ExecuteScalar() as string;
        return string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();
    }

    private static string? ReadDescriptionMetadataStatus(SqliteConnection connection, long assetId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT metadata_status
            FROM asset_descriptions
            WHERE asset_id = $asset_id
            LIMIT 1;
            """;
        AddParameter(command, "$asset_id", assetId);
        return command.ExecuteScalar() as string;
    }

    private const string AssetSelectSql = """
        SELECT
            id,
            asset_uid,
            library_id,
            asset_name,
            asset_type,
            current_path,
            content_hash,
            observed_hash,
            file_size,
            modified_time_utc,
            status,
            created_at,
            updated_at,
            created_by,
            uid_version
        FROM assets
        """;

    private AssetDbRecord? TryGetAssetByPath(SqliteConnection connection, long libraryId, string currentPath)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            {AssetSelectSql}
            WHERE library_id = $library_id
              AND current_path = $current_path COLLATE NOCASE
            LIMIT 1;
            """;
        AddParameter(command, "$library_id", libraryId);
        AddParameter(command, "$current_path", currentPath);

        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadAssetDbRecord(reader) : null;
    }

    private List<AssetDbRecord> FindAssetsTouchingPaths(
        SqliteConnection connection,
        long libraryId,
        IReadOnlyList<string> paths)
    {
        var found = new Dictionary<long, AssetDbRecord>();
        var filesTableExists = TableExists(connection, "asset_files");
        foreach (var path in paths)
        {
            var byCurrent = TryGetAssetByPath(connection, libraryId, path);
            if (byCurrent is not null)
            {
                found[byCurrent.Id] = byCurrent;
            }

            if (!filesTableExists)
            {
                continue;
            }

            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT
                    a.id,
                    a.asset_uid,
                    a.library_id,
                    a.asset_name,
                    a.asset_type,
                    a.current_path,
                    a.content_hash,
                    a.observed_hash,
                    a.file_size,
                    a.modified_time_utc,
                    a.status,
                    a.created_at,
                    a.updated_at,
                    a.created_by,
                    a.uid_version
                FROM assets AS a
                INNER JOIN asset_files AS f ON f.asset_id = a.id
                WHERE a.library_id = $library_id
                  AND f.file_path = $file_path COLLATE NOCASE
                LIMIT 1;
                """;
            AddParameter(command, "$library_id", libraryId);
            AddParameter(command, "$file_path", path);
            using var reader = command.ExecuteReader();
            if (reader.Read())
            {
                var record = ReadAssetDbRecord(reader);
                found[record.Id] = record;
            }
        }

        return found.Values.OrderBy(item => item.Id).ToList();
    }

    private static AssetDbRecord PickSurvivor(
        SqliteConnection connection,
        IReadOnlyList<AssetDbRecord> matches,
        string primaryPath)
    {
        var byPrimary = matches.FirstOrDefault(item =>
            string.Equals(item.CurrentPath, primaryPath, StringComparison.OrdinalIgnoreCase));
        if (byPrimary is not null)
        {
            return byPrimary;
        }

        var described = matches.FirstOrDefault(item => HasDescription(connection, item.Id));
        return described ?? matches.OrderBy(item => item.Id).First();
    }

    private Task MergeDuplicateAssetsAsync(
        AssetDbRecord survivor,
        IReadOnlyList<AssetDbRecord> losers,
        CancellationToken ct)
    {
        if (losers.Count == 0)
        {
            return Task.CompletedTask;
        }

        return WriteQueue.EnqueueAsync(async token =>
        {
            await using var connection = await AssetDatabase.OpenConnectionAsync(token);
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(token).ConfigureAwait(false);

            foreach (var loser in losers)
            {
                await using (var moveDesc = connection.CreateCommand())
                {
                    moveDesc.Transaction = transaction;
                    moveDesc.CommandText = """
                        UPDATE asset_descriptions
                        SET asset_id = $survivor_id
                        WHERE asset_id = $loser_id
                          AND NOT EXISTS (
                              SELECT 1 FROM asset_descriptions WHERE asset_id = $survivor_id);
                        """;
                    AddParameter(moveDesc, "$survivor_id", survivor.Id);
                    AddParameter(moveDesc, "$loser_id", loser.Id);
                    await moveDesc.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }

                await using (var moveVectors = connection.CreateCommand())
                {
                    moveVectors.Transaction = transaction;
                    moveVectors.CommandText = """
                        UPDATE asset_description_vectors
                        SET asset_id = $survivor_id
                        WHERE asset_id = $loser_id
                          AND NOT EXISTS (
                              SELECT 1
                              FROM asset_description_vectors AS existing
                              WHERE existing.asset_id = $survivor_id
                                AND existing.angle_type = asset_description_vectors.angle_type
                                AND existing.embedding_model = asset_description_vectors.embedding_model);
                        """;
                    AddParameter(moveVectors, "$survivor_id", survivor.Id);
                    AddParameter(moveVectors, "$loser_id", loser.Id);
                    await moveVectors.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }

                await using (var copyTags = connection.CreateCommand())
                {
                    copyTags.Transaction = transaction;
                    copyTags.CommandText = """
                        UPDATE asset_metadata
                        SET tags_json = (
                                SELECT tags_json FROM asset_metadata WHERE asset_id = $loser_id)
                        WHERE asset_id = $survivor_id
                          AND tags_json IN ('[]', '')
                          AND EXISTS (
                              SELECT 1 FROM asset_metadata
                              WHERE asset_id = $loser_id
                                AND tags_json NOT IN ('[]', ''));
                        """;
                    AddParameter(copyTags, "$survivor_id", survivor.Id);
                    AddParameter(copyTags, "$loser_id", loser.Id);
                    await copyTags.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }

                await using (var deleteLoser = connection.CreateCommand())
                {
                    deleteLoser.Transaction = transaction;
                    deleteLoser.CommandText = "DELETE FROM assets WHERE id = $loser_id;";
                    AddParameter(deleteLoser, "$loser_id", loser.Id);
                    await deleteLoser.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }

                Log.Information(
                    "已合并图片分辨率变体: survivorId={SurvivorId}, loserId={LoserId}",
                    survivor.Id,
                    loser.Id);
            }

            await transaction.CommitAsync(token).ConfigureAwait(false);
        }, ct).AsTask();
    }

    private Task<IReadOnlyList<AssetFileVariant>> ReplaceAssetFilesAsync(
        long assetId,
        IReadOnlyList<ImageVariantMember> members,
        string primaryPath,
        DateTimeOffset scanAt,
        ScanHashStats stats,
        CancellationToken ct)
    {
        var sourceMembers = members.Count > 0
            ? members
            : [new ImageVariantMember(
                primaryPath,
                Path.GetDirectoryName(primaryPath) ?? string.Empty,
                Path.GetFileName(primaryPath),
                ImageVariantGrouper.Parse(Path.GetFileName(primaryPath)).LogicalName,
                ImageVariantGrouper.Parse(Path.GetFileName(primaryPath)).ScaleX,
                ImageVariantGrouper.Parse(Path.GetFileName(primaryPath)).HasExplicitScale,
                new FileInfo(primaryPath).Length)];

        var variants = new List<AssetFileVariant>(sourceMembers.Count);
        foreach (var member in sourceMembers)
        {
            var info = new FileInfo(member.FullPath);
            if (!info.Exists)
            {
                continue;
            }

            var hash = ContentHasher.GetHash(member.FullPath, info, stats);
            var dimensions = ImageDimensionReader.TryRead(member.FullPath);
            variants.Add(new AssetFileVariant
            {
                FilePath = member.FullPath,
                FileName = member.FileName,
                ScaleX = member.ScaleX,
                Width = dimensions?.Width,
                Height = dimensions?.Height,
                FileSize = info.Length,
                IsPrimary = string.Equals(member.FullPath, primaryPath, StringComparison.OrdinalIgnoreCase)
            });
        }

        if (variants.Count > 0)
        {
            var preferredPath = variants
                .OrderByDescending(item => item.ScaleX)
                .ThenByDescending(item => item.FileSize)
                .First()
                .FilePath;
            variants = variants
                .Select(item => new AssetFileVariant
                {
                    FilePath = item.FilePath,
                    FileName = item.FileName,
                    ScaleX = item.ScaleX,
                    Width = item.Width,
                    Height = item.Height,
                    FileSize = item.FileSize,
                    IsPrimary = item.IsPrimary,
                    IsPreferredOpen = string.Equals(item.FilePath, preferredPath, StringComparison.OrdinalIgnoreCase)
                })
                .ToList();
        }

        if (variants.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<AssetFileVariant>>(variants);
        }

        return WriteQueue.EnqueueAsync(async token =>
        {
            await using var connection = await AssetDatabase.OpenConnectionAsync(token);
            if (!TableExists(connection, "asset_files"))
            {
                return (IReadOnlyList<AssetFileVariant>)variants;
            }

            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(token).ConfigureAwait(false);
            await using (var delete = connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = "DELETE FROM asset_files WHERE asset_id = $asset_id;";
                AddParameter(delete, "$asset_id", assetId);
                await delete.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }

            foreach (var variant in variants)
            {
                await using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO asset_files (
                        asset_id, file_path, file_name, scale_x, width, height,
                        file_size, content_hash, modified_time_utc, is_primary, created_at, updated_at)
                    VALUES (
                        $asset_id, $file_path, $file_name, $scale_x, $width, $height,
                        $file_size, $content_hash, $modified_time_utc, $is_primary, $created_at, $updated_at);
                    """;
                AddParameter(insert, "$asset_id", assetId);
                AddParameter(insert, "$file_path", variant.FilePath);
                AddParameter(insert, "$file_name", variant.FileName);
                AddParameter(insert, "$scale_x", variant.ScaleX);
                AddParameter(insert, "$width", variant.Width.HasValue ? variant.Width.Value : DBNull.Value);
                AddParameter(insert, "$height", variant.Height.HasValue ? variant.Height.Value : DBNull.Value);
                AddParameter(insert, "$file_size", variant.FileSize);
                AddParameter(insert, "$content_hash", ContentHasher.GetHash(
                    variant.FilePath, new FileInfo(variant.FilePath), stats));
                AddParameter(insert, "$modified_time_utc", new FileInfo(variant.FilePath).LastWriteTimeUtc.ToString("O"));
                AddParameter(insert, "$is_primary", variant.IsPrimary ? 1 : 0);
                AddParameter(insert, "$created_at", scanAt.ToString("O"));
                AddParameter(insert, "$updated_at", scanAt.ToString("O"));
                await insert.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }

            await transaction.CommitAsync(token).ConfigureAwait(false);
            return (IReadOnlyList<AssetFileVariant>)variants;
        }, ct).AsTask();
    }

    private AssetDbRecord? TryGetAssetByContentHash(
        SqliteConnection connection,
        long libraryId,
        string contentHash,
        string currentPath)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            {AssetSelectSql}
            WHERE library_id = $library_id
              AND (content_hash = $content_hash OR observed_hash = $content_hash)
            ORDER BY updated_at DESC;
            """;
        AddParameter(command, "$library_id", libraryId);
        AddParameter(command, "$content_hash", contentHash);

        using var reader = command.ExecuteReader();
        AssetDbRecord? missingPathMatch = null;
        while (reader.Read())
        {
            var record = ReadAssetDbRecord(reader);
            if (string.Equals(record.CurrentPath, currentPath, StringComparison.OrdinalIgnoreCase))
            {
                return record;
            }

            // 同内容但路径不同：原文件还在视为独立副本；原文件没了视为移动/重命名。
            // 有多条失踪路径时取最近更新的一条（查询已按 updated_at DESC）。
            if (missingPathMatch is null && !File.Exists(record.CurrentPath))
            {
                missingPathMatch = record;
            }
        }

        return missingPathMatch;
    }

    private static string PreserveManualVideoType(AssetDbRecord assetRecord, string scannedType)
    {
        if (IsVideoLikeType(assetRecord.AssetType)
            && IsVideoLikeType(scannedType)
            && !string.Equals(assetRecord.AssetType, scannedType, StringComparison.Ordinal))
        {
            return assetRecord.AssetType;
        }

        return scannedType;
    }

    private static string GenerateAssetUid() => $"asset_{Guid.NewGuid():N}";

    /// <summary>
    /// 扫描时清理本程序历史写入的 <c>*.uid</c> 侧写；无法确认来源则保留。
    /// </summary>
    private static void TryDeleteLegacyUidSidecar(string assetPath)
    {
        var sidecarPath = assetPath + ".uid";
        if (!File.Exists(sidecarPath))
        {
            return;
        }

        var ownedBySystem = false;
        try
        {
            var sidecarInfo = new FileInfo(sidecarPath);
            if (sidecarInfo.Length is <= 0 or > MaxLegacyUidSidecarBytes)
            {
                return;
            }

            using var stream = File.Open(sidecarPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var document = JsonDocument.Parse(stream);
            ownedBySystem = document.RootElement.TryGetProperty("createdBy", out var createdBy)
                && createdBy.ValueKind == JsonValueKind.String
                && string.Equals(createdBy.GetString(), SystemCreatedBy, StringComparison.Ordinal)
                && document.RootElement.TryGetProperty("uid", out var uid)
                && uid.ValueKind == JsonValueKind.String
                && uid.GetString() is { } uidText
                && uidText.StartsWith("asset_", StringComparison.Ordinal);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "跳过无法确认来源的遗留 uid 侧写: {SidecarPath}", sidecarPath);
            return;
        }

        if (!ownedBySystem)
        {
            return;
        }

        try
        {
            File.Delete(sidecarPath);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "删除遗留 uid 侧写失败: {SidecarPath}", sidecarPath);
        }
    }

    private static AssetDbRecord ReadAssetDbRecord(SqliteDataReader reader)
    {
        return new AssetDbRecord(
            reader.GetInt64(0),
            reader.GetString(1),
            reader.GetInt64(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.GetInt64(8),
            DateTimeOffset.Parse(reader.GetString(9), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).UtcDateTime,
            reader.GetString(10),
            DateTimeOffset.Parse(reader.GetString(11)),
            DateTimeOffset.Parse(reader.GetString(12)),
            reader.GetString(13),
            reader.GetInt32(14));
    }

    private static bool HasDescription(SqliteConnection connection, long assetId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT 1
            FROM asset_descriptions
            WHERE asset_id = $asset_id
            LIMIT 1;
            """;
        AddParameter(command, "$asset_id", assetId);

        return command.ExecuteScalar() is not null;
    }

    private bool HasVector(SqliteConnection connection, long assetId)
    {
        // 区分 embedding 模型：只有旧模型向量的素材不应显示为“已向量化”
        var embeddingModel = SearchModelOptionsProvider?.Current.EmbeddingModelKey;
        using var command = connection.CreateCommand();
        command.CommandText = embeddingModel is null
            ? """
                SELECT 1
                FROM asset_description_vectors
                WHERE asset_id = $asset_id
                LIMIT 1;
                """
            : """
                SELECT 1
                FROM asset_description_vectors
                WHERE asset_id = $asset_id
                  AND embedding_model = $embedding_model
                LIMIT 1;
                """;
        AddParameter(command, "$asset_id", assetId);
        if (embeddingModel is not null)
        {
            AddParameter(command, "$embedding_model", embeddingModel);
        }

        return command.ExecuteScalar() is not null;
    }

    private bool DescriptionTableExists()
    {
        using var connection = AssetDatabase.OpenConnection();
        return TableExists(connection, "asset_descriptions");
    }

    private static bool TableExists(SqliteConnection connection, string tableName)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT 1
            FROM sqlite_master
            WHERE type = 'table'
              AND name = $table_name
            LIMIT 1;
            """;
        AddParameter(command, "$table_name", tableName);
        return command.ExecuteScalar() is not null;
    }

    private static string BuildLibraryName(string normalizedPath, IEnumerable<LibraryWorkspace> existing)
    {
        var baseName = Path.GetFileName(normalizedPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(baseName))
        {
            baseName = normalizedPath;
        }

        var used = new HashSet<string>(existing.Select(item => item.Name), StringComparer.OrdinalIgnoreCase);
        if (!used.Contains(baseName))
        {
            return baseName;
        }

        var index = 2;
        while (used.Contains($"{baseName} {index}"))
        {
            index++;
        }

        return $"{baseName} {index}";
    }

    private static void AddParameter(SqliteCommand command, string name, object? value)
    {
        command.Parameters.AddWithValue(name, value ?? DBNull.Value);
    }

    // ===== CRUD Operations =====

    public Task DeleteLibraryAsync(long libraryId, CancellationToken ct = default)
    {
        return WriteQueue.EnqueueAsync(async token =>
        {
            await using var connection = await AssetDatabase.OpenConnectionAsync(token);
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM libraries WHERE id = $id;";
            AddParameter(command, "$id", libraryId);
            var affected = await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            if (affected == 0)
                throw new InvalidOperationException($"素材库 (id={libraryId}) 不存在。");
        }, ct).AsTask();
    }

    public Task UpdateLibraryAsync(long libraryId, string newName, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);
        return WriteQueue.EnqueueAsync(async token =>
        {
            await using var connection = await AssetDatabase.OpenConnectionAsync(token);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE libraries
                SET name = $name, updated_at = $updated_at
                WHERE id = $id;
                """;
            AddParameter(command, "$id", libraryId);
            AddParameter(command, "$name", newName.Trim());
            AddParameter(command, "$updated_at", DateTimeOffset.UtcNow.ToString("O"));
            var affected = await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            if (affected == 0)
                throw new InvalidOperationException($"素材库 (id={libraryId}) 不存在。");
        }, ct).AsTask();
    }

    public Task DeleteAssetAsync(long assetId, CancellationToken ct = default)
    {
        return WriteQueue.EnqueueAsync(async token =>
        {
            await using var connection = await AssetDatabase.OpenConnectionAsync(token);
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM assets WHERE id = $id;";
            AddParameter(command, "$id", assetId);
            var affected = await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            if (affected == 0)
                throw new InvalidOperationException($"素材 (id={assetId}) 不存在。");
        }, ct).AsTask();
    }

    public Task UpdateAssetTagsAsync(long assetId, string[] tags, CancellationToken ct = default)
    {
        var tagsJson = JsonSerializer.Serialize(tags ?? [], JsonOptions);
        return WriteQueue.EnqueueAsync(async token =>
        {
            await using var connection = await AssetDatabase.OpenConnectionAsync(token);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE asset_metadata
                SET tags_json = $tags_json, updated_at = $updated_at
                WHERE asset_id = $asset_id;
                """;
            AddParameter(command, "$asset_id", assetId);
            AddParameter(command, "$tags_json", tagsJson);
            AddParameter(command, "$updated_at", DateTimeOffset.UtcNow.ToString("O"));
            var affected = await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            if (affected == 0)
                throw new InvalidOperationException($"素材元数据 (asset_id={assetId}) 不存在。");
        }, ct).AsTask();
    }

    public Task UpdateAssetNameAsync(long assetId, string newName, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);
        var trimmedName = newName.Trim();
        return WriteQueue.EnqueueAsync(async token =>
        {
            await using var connection = await AssetDatabase.OpenConnectionAsync(token);
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(token).ConfigureAwait(false);

            // 更新 assets 表
            await using var cmd1 = connection.CreateCommand();
            cmd1.Transaction = transaction;
            cmd1.CommandText = """
                UPDATE assets
                SET asset_name = $name, updated_at = $updated_at
                WHERE id = $id;
                """;
            AddParameter(cmd1, "$id", assetId);
            AddParameter(cmd1, "$name", trimmedName);
            AddParameter(cmd1, "$updated_at", DateTimeOffset.UtcNow.ToString("O"));
            var affected = await cmd1.ExecuteNonQueryAsync(token).ConfigureAwait(false);

            if (affected == 0)
            {
                await transaction.RollbackAsync(token).ConfigureAwait(false);
                throw new InvalidOperationException($"素材 (id={assetId}) 不存在。");
            }

            // 同步更新 asset_descriptions 表
            await using var cmd2 = connection.CreateCommand();
            cmd2.Transaction = transaction;
            cmd2.CommandText = "UPDATE asset_descriptions SET asset_name = $name WHERE asset_id = $asset_id;";
            AddParameter(cmd2, "$asset_id", assetId);
            AddParameter(cmd2, "$name", trimmedName);
            await cmd2.ExecuteNonQueryAsync(token).ConfigureAwait(false);

            await transaction.CommitAsync(token).ConfigureAwait(false);
        }, ct).AsTask();
    }

    public Task UpdateAssetTypeAsync(long assetId, string newType, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(newType))
        {
            throw new ArgumentException("素材类型不能为空。", nameof(newType));
        }

        var trimmedType = newType.Trim();
        return WriteQueue.EnqueueAsync(async token =>
        {
            await using var connection = await AssetDatabase.OpenConnectionAsync(token);
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(token).ConfigureAwait(false);
            var updatedAt = DateTimeOffset.UtcNow.ToString("O");

            // 读取当前类型并校验互转
            await using var readCmd = connection.CreateCommand();
            readCmd.Transaction = transaction;
            readCmd.CommandText = "SELECT asset_type FROM assets WHERE id = $id;";
            AddParameter(readCmd, "$id", assetId);
            var currentType = await readCmd.ExecuteScalarAsync(token).ConfigureAwait(false) as string;
            if (currentType is null)
            {
                await transaction.RollbackAsync(token).ConfigureAwait(false);
                throw new InvalidOperationException($"素材 (id={assetId}) 不存在。");
            }

            if (!IsVideoLikeType(currentType) || !IsVideoLikeType(trimmedType))
            {
                await transaction.RollbackAsync(token).ConfigureAwait(false);
                throw new ArgumentException(
                    $"素材类型仅支持「视频」与「视频剪辑」互转：当前 {currentType}，目标 {trimmedType}。");
            }

            if (string.Equals(currentType, trimmedType, StringComparison.Ordinal))
            {
                await transaction.RollbackAsync(token).ConfigureAwait(false);
                throw new ArgumentException($"素材已是「{trimmedType}」类型，无需修改。");
            }

            // 1. 更新 assets 表
            await using var cmd1 = connection.CreateCommand();
            cmd1.Transaction = transaction;
            cmd1.CommandText = """
                UPDATE assets
                SET asset_type = $type, updated_at = $updated_at
                WHERE id = $id;
                """;
            AddParameter(cmd1, "$id", assetId);
            AddParameter(cmd1, "$type", trimmedType);
            AddParameter(cmd1, "$updated_at", updatedAt);
            await cmd1.ExecuteNonQueryAsync(token).ConfigureAwait(false);

            // 2. 同步 asset_descriptions 的类型冗余字段
            await using var cmd2 = connection.CreateCommand();
            cmd2.Transaction = transaction;
            cmd2.CommandText = "UPDATE asset_descriptions SET asset_type = $type WHERE asset_id = $asset_id;";
            AddParameter(cmd2, "$asset_id", assetId);
            AddParameter(cmd2, "$type", trimmedType);
            await cmd2.ExecuteNonQueryAsync(token).ConfigureAwait(false);

            // 3. 类型变化后旧描述/向量失效（与 InvalidateStaleDescriptionAndVectorsAsync 同语义，单事务内完成）
            await using (var descCmd = connection.CreateCommand())
            {
                descCmd.Transaction = transaction;
                descCmd.CommandText = """
                    UPDATE asset_descriptions
                    SET metadata_status = 'stale'
                    WHERE asset_id = $asset_id;
                    """;
                AddParameter(descCmd, "$asset_id", assetId);
                await descCmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }

            await using (var metaCmd = connection.CreateCommand())
            {
                metaCmd.Transaction = transaction;
                metaCmd.CommandText = """
                    INSERT INTO asset_metadata (
                        asset_id,
                        tags_json,
                        metadata_status,
                        vector_state,
                        created_at,
                        updated_at
                    )
                    VALUES (
                        $asset_id,
                        '[]',
                        'stale',
                        'pending',
                        $updated_at,
                        $updated_at
                    )
                    ON CONFLICT(asset_id) DO UPDATE SET
                        metadata_status = 'stale',
                        vector_state = 'pending',
                        updated_at = excluded.updated_at;
                    """;
                AddParameter(metaCmd, "$asset_id", assetId);
                AddParameter(metaCmd, "$updated_at", updatedAt);
                await metaCmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }

            await using (var vectorCmd = connection.CreateCommand())
            {
                vectorCmd.Transaction = transaction;
                vectorCmd.CommandText = """
                    DELETE FROM asset_description_vectors
                    WHERE asset_id = $asset_id;
                    """;
                AddParameter(vectorCmd, "$asset_id", assetId);
                await vectorCmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }

            await transaction.CommitAsync(token).ConfigureAwait(false);
            Log.Information("素材类型已修改并失效旧描述: assetId={AssetId}, oldType={OldType}, newType={NewType}",
                assetId, currentType, trimmedType);
        }, ct).AsTask();
    }

    private static bool IsVideoLikeType(string assetType) =>
        string.Equals(assetType, "视频", StringComparison.Ordinal)
        || string.Equals(assetType, "视频剪辑", StringComparison.Ordinal);

    private sealed record AssetDbRecord(
        long Id,
        string AssetUid,
        long LibraryId,
        string AssetName,
        string AssetType,
        string CurrentPath,
        string ContentHash,
        string ObservedHash,
        long FileSize,
        DateTime ModifiedTimeUtc,
        string Status,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt,
        string CreatedBy,
        int UidVersion);

    private static LibraryKind ParseLibraryKind(string kind) =>
        string.Equals(kind, "clip", StringComparison.OrdinalIgnoreCase) ? LibraryKind.Clip : LibraryKind.Standard;

    private static string FormatLibraryKind(LibraryKind kind) => kind == LibraryKind.Clip ? "clip" : "standard";
}
