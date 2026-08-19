using AssetsLibrarySystem.Application.Models;
using AssetsLibrarySystem.Application.Services.AssetLibrary;
using AssetsLibrarySystem.Application.Services.Infrastructure;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AssetsLibrarySystem.Application.Tests;

public sealed class AssetLibraryScanTests : IAsyncDisposable
{
    private string DatabasePath { get; } = Path.Combine(Path.GetTempPath(), $"library-scan-{Guid.NewGuid():N}.db");
    private DatabaseWriteQueue WriteQueue { get; } = new();

    [Fact]
    public async Task Scan_NewFile_CreatesRecordWithoutSidecar()
    {
        await using var fixture = await CreateLibraryAsync("note.txt", "hello");
        var assets = await fixture.Service.ScanLibraryAsync(fixture.Library);
        var asset = Assert.Single(assets);

        Assert.StartsWith("asset_", asset.AssetUid, StringComparison.Ordinal);
        Assert.Equal("新素材", asset.Stage);
        Assert.False(File.Exists(fixture.AssetPath + ".uid"));
    }

    [Fact]
    public async Task Scan_SamePathUnchanged_ReusesUid()
    {
        await using var fixture = await CreateLibraryAsync("note.txt", "hello");
        var first = Assert.Single(await fixture.Service.ScanLibraryAsync(fixture.Library));
        var second = Assert.Single(await fixture.Service.ScanLibraryAsync(fixture.Library));

        Assert.Equal(first.AssetUid, second.AssetUid);
        Assert.Equal(first.DatabaseId, second.DatabaseId);
        Assert.Equal("已同步", second.Stage);
        Assert.False(File.Exists(fixture.AssetPath + ".uid"));
    }

    [Fact]
    public async Task Scan_RenameWhenOldPathGone_ReusesUid()
    {
        await using var fixture = await CreateLibraryAsync("old.txt", "same-bytes");
        var first = Assert.Single(await fixture.Service.ScanLibraryAsync(fixture.Library));

        var newPath = Path.Combine(fixture.RootPath, "renamed.txt");
        File.Move(fixture.AssetPath, newPath);

        var second = Assert.Single(await fixture.Service.ScanLibraryAsync(fixture.Library));
        Assert.Equal(first.AssetUid, second.AssetUid);
        Assert.Equal(first.DatabaseId, second.DatabaseId);
        Assert.Equal("renamed.txt", second.Name);
        Assert.Equal("已移动", second.Stage);
    }

    [Fact]
    public async Task Scan_DuplicateContentWhileOriginalExists_CreatesNewUid()
    {
        await using var fixture = await CreateLibraryAsync("a.txt", "duplicate-bytes");
        var first = Assert.Single(await fixture.Service.ScanLibraryAsync(fixture.Library));

        var copyPath = Path.Combine(fixture.RootPath, "b.txt");
        File.Copy(fixture.AssetPath, copyPath);

        var scanned = await fixture.Service.ScanLibraryAsync(fixture.Library);
        Assert.Equal(2, scanned.Count);
        Assert.Contains(scanned, item => item.AssetUid == first.AssetUid);
        Assert.Contains(scanned, item => item.AssetUid != first.AssetUid);
    }

    [Fact]
    public async Task Scan_SamePhysicalFileInTwoLibraries_CreatesIndependentAssets()
    {
        await using var fixture = await CreateLibraryAsync("anchor.txt", "anchor");
        var nestedRoot = Path.Combine(fixture.RootPath, "nested");
        Directory.CreateDirectory(nestedRoot);
        var sharedPath = Path.Combine(nestedRoot, "shared.txt");
        await File.WriteAllTextAsync(sharedPath, "shared-bytes");

        var outerAssets = await fixture.Service.ScanLibraryAsync(fixture.Library);
        var first = Assert.Single(outerAssets, asset => asset.LocalPath == sharedPath);
        var secondLibrary = await fixture.Service.AddLibraryAsync(nestedRoot, LibraryKind.Standard);

        var second = Assert.Single(await fixture.Service.ScanLibraryAsync(secondLibrary));

        Assert.NotEqual(first.DatabaseId, second.DatabaseId);
        Assert.NotEqual(first.AssetUid, second.AssetUid);
        Assert.Equal(first.LocalPath, second.LocalPath);
    }

    [Fact]
    public async Task Scan_SamePathContentChanged_KeepsUidAndInvalidatesDescription()
    {
        await using var fixture = await CreateLibraryAsync("clip.mp4", "aaaa");
        var first = Assert.Single(await fixture.Service.ScanLibraryAsync(fixture.Library));
        await SeedDescriptionAsync(fixture.Database, first.DatabaseId, first.Name, first.LocalPath);

        await File.WriteAllBytesAsync(fixture.AssetPath, "bbbbbbbb"u8.ToArray());

        var second = Assert.Single(await fixture.Service.ScanLibraryAsync(fixture.Library));
        Assert.Equal(first.AssetUid, second.AssetUid);
        Assert.Equal("changed", second.MetadataStatus);
        Assert.Equal("内容已变化", second.Stage);

        await using var connection = await fixture.Database.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT metadata_status FROM asset_descriptions WHERE asset_id = $id;";
        command.Parameters.AddWithValue("$id", first.DatabaseId);
        Assert.Equal("stale", await command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task Scan_LegacyOwnedSidecar_IsDeleted()
    {
        await using var fixture = await CreateLibraryAsync("note.txt", "hello");
        var sidecarPath = fixture.AssetPath + ".uid";
        await File.WriteAllTextAsync(sidecarPath, """
            {"uid":"asset_legacy","version":1,"createdBy":"AssetsLibrarySystem"}
            """);

        _ = await fixture.Service.ScanLibraryAsync(fixture.Library);
        Assert.False(File.Exists(sidecarPath));
    }

    [Fact]
    public async Task Scan_ImageScaleVariants_BecomeSingleAsset()
    {
        await using var fixture = await CreateLibraryAsync("room.png", "base-image");
        var scaledPath = Path.Combine(fixture.RootPath, "room_4x.png");
        await File.WriteAllTextAsync(scaledPath, "scaled-image-bytes");

        var scanned = await fixture.Service.ScanLibraryAsync(fixture.Library);
        var asset = Assert.Single(scanned);

        Assert.Equal("room.png", asset.Name);
        Assert.Equal(2, asset.VariantCount);
        Assert.Equal(asset.LocalPath, Assert.Single(asset.Variants, item => item.IsPrimary).FilePath);
        Assert.Equal(scaledPath, asset.PreferredOpenPath);
        Assert.False(File.Exists(scaledPath + ".uid"));

        await using var connection = await fixture.Database.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM assets;";
        Assert.Equal(1L, await command.ExecuteScalarAsync());
        await using var files = connection.CreateCommand();
        files.CommandText = "SELECT COUNT(*) FROM asset_files WHERE asset_id = $id;";
        files.Parameters.AddWithValue("$id", asset.DatabaseId);
        Assert.Equal(2L, await files.ExecuteScalarAsync());
    }

    [Fact]
    public async Task Scan_DoesNotMergeSemanticSiblingImages()
    {
        await using var fixture = await CreateLibraryAsync("room.png", "base");
        await File.WriteAllTextAsync(Path.Combine(fixture.RootPath, "room_4x.png"), "scaled");
        await File.WriteAllTextAsync(Path.Combine(fixture.RootPath, "room_监控.png"), "overlay");

        var scanned = await fixture.Service.ScanLibraryAsync(fixture.Library);
        Assert.Equal(2, scanned.Count);
        Assert.Contains(scanned, item => item.Name == "room.png" && item.VariantCount == 2);
        Assert.Contains(scanned, item => item.Name == "room_监控.png" && item.VariantCount == 1);
    }

    [Fact]
    public async Task Scan_MergesPreviouslySeparateScaleAssets()
    {
        await using var fixture = await CreateLibraryAsync("room.png", "base");
        var first = Assert.Single(await fixture.Service.ScanLibraryAsync(fixture.Library));

        var scaledPath = Path.Combine(fixture.RootPath, "room_4x.png");
        await File.WriteAllTextAsync(scaledPath, "scaled");
        await using (var connection = await fixture.Database.OpenConnectionAsync())
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                INSERT INTO assets (
                    asset_uid, library_id, asset_name, asset_type, current_path,
                    content_hash, observed_hash, file_size, modified_time_utc, status,
                    created_at, updated_at, created_by)
                VALUES (
                    'asset_scaled', $library_id, 'room_4x.png', '图片', $path,
                    'hash-scaled', 'hash-scaled', 6, $mtime, 'ok',
                    $now, $now, 'test');
                """;
            command.Parameters.AddWithValue("$library_id", fixture.Library.Id);
            command.Parameters.AddWithValue("$path", scaledPath);
            command.Parameters.AddWithValue("$mtime", File.GetLastWriteTimeUtc(scaledPath).ToString("O"));
            command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            await command.ExecuteNonQueryAsync();
        }

        var merged = Assert.Single(await fixture.Service.ScanLibraryAsync(fixture.Library));
        Assert.Equal(first.AssetUid, merged.AssetUid);
        Assert.Equal(2, merged.VariantCount);
        Assert.True(File.Exists(fixture.AssetPath));
        Assert.True(File.Exists(scaledPath));
    }

    [Fact]
    public async Task Scan_PrimaryChangeInvalidatesDescription_VariantChangeDoesNot()
    {
        await using var fixture = await CreateLibraryAsync("room.png", "aaaa");
        await File.WriteAllTextAsync(Path.Combine(fixture.RootPath, "room_4x.png"), "xxxx");
        var first = Assert.Single(await fixture.Service.ScanLibraryAsync(fixture.Library));
        await SeedDescriptionAsync(fixture.Database, first.DatabaseId, first.Name, first.LocalPath);

        await File.WriteAllTextAsync(Path.Combine(fixture.RootPath, "room_4x.png"), "yyyyyyyy");
        var afterVariant = Assert.Single(await fixture.Service.ScanLibraryAsync(fixture.Library));
        Assert.Equal(first.AssetUid, afterVariant.AssetUid);
        Assert.NotEqual("changed", afterVariant.MetadataStatus);

        await using (var connection = await fixture.Database.OpenConnectionAsync())
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT metadata_status FROM asset_descriptions WHERE asset_id = $id;";
            command.Parameters.AddWithValue("$id", first.DatabaseId);
            Assert.Equal("ready", await command.ExecuteScalarAsync());
        }

        await File.WriteAllTextAsync(fixture.AssetPath, "bbbbbbbb");
        var afterPrimary = Assert.Single(await fixture.Service.ScanLibraryAsync(fixture.Library));
        Assert.Equal("changed", afterPrimary.MetadataStatus);
    }

    [Fact]
    public async Task Scan_ForeignSidecar_IsPreserved()
    {
        await using var fixture = await CreateLibraryAsync("note.txt", "hello");
        var sidecarPath = fixture.AssetPath + ".uid";
        await File.WriteAllTextAsync(sidecarPath, """
            {"uid":"other","createdBy":"SomeoneElse"}
            """);

        _ = await fixture.Service.ScanLibraryAsync(fixture.Library);
        Assert.True(File.Exists(sidecarPath));
    }

    [Fact]
    public async Task Scan_SystemMarkerWithoutValidAssetUid_IsPreserved()
    {
        await using var fixture = await CreateLibraryAsync("note.txt", "hello");
        var sidecarPath = fixture.AssetPath + ".uid";
        await File.WriteAllTextAsync(sidecarPath, """
            {"uid":"not-an-asset-id","createdBy":"AssetsLibrarySystem"}
            """);

        _ = await fixture.Service.ScanLibraryAsync(fixture.Library);

        Assert.True(File.Exists(sidecarPath));
    }

    public async ValueTask DisposeAsync()
    {
        await WriteQueue.DisposeAsync();
        SqliteConnection.ClearAllPools();
        File.Delete(DatabasePath);
    }

    private async Task<ScanFixture> CreateLibraryAsync(string fileName, string content)
    {
        var database = new ScanTestDatabase(DatabasePath);
        await database.EnsureSchemaAsync();
        var rootPath = Path.Combine(Path.GetTempPath(), $"scan-lib-{Guid.NewGuid():N}");
        Directory.CreateDirectory(rootPath);
        var assetPath = Path.Combine(rootPath, fileName);
        await File.WriteAllTextAsync(assetPath, content);

        var service = new AssetLibraryService(WriteQueue, database);
        var library = await service.AddLibraryAsync(rootPath, LibraryKind.Standard);
        return new ScanFixture(database, service, library, rootPath, assetPath);
    }

    private static async Task SeedDescriptionAsync(IAssetDatabase database, long assetId, string name, string path)
    {
        await using var connection = await database.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO asset_descriptions (
                asset_id, asset_name, asset_type, asset_path,
                description, backend_endpoint, mode, generated_at, metadata_status)
            VALUES (
                $asset_id, $name, '视频', $path,
                '旧描述', 'in-process', 'test', $generated_at, 'ready');
            """;
        command.Parameters.AddWithValue("$asset_id", assetId);
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$path", path);
        command.Parameters.AddWithValue("$generated_at", DateTimeOffset.UtcNow.ToString("O"));
        await command.ExecuteNonQueryAsync();
    }

    private sealed class ScanFixture(
        IAssetDatabase database,
        AssetLibraryService service,
        LibraryWorkspace library,
        string rootPath,
        string assetPath) : IAsyncDisposable
    {
        public IAssetDatabase Database { get; } = database;
        public AssetLibraryService Service { get; } = service;
        public LibraryWorkspace Library { get; } = library;
        public string RootPath { get; } = rootPath;
        public string AssetPath { get; } = assetPath;

        public ValueTask DisposeAsync()
        {
            if (Directory.Exists(RootPath))
            {
                Directory.Delete(RootPath, recursive: true);
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class ScanTestDatabase(string databasePath) : IAssetDatabase
    {
        public string DatabasePath { get; } = databasePath;

        public async Task EnsureSchemaAsync(CancellationToken ct = default)
        {
            await using var connection = await OpenConnectionCoreAsync(ct);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                PRAGMA foreign_keys = ON;
                CREATE TABLE IF NOT EXISTS libraries (
                    id INTEGER PRIMARY KEY,
                    name TEXT NOT NULL,
                    root_path TEXT NOT NULL,
                    kind TEXT NOT NULL DEFAULT 'standard',
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS assets (
                    id INTEGER PRIMARY KEY,
                    asset_uid TEXT NOT NULL UNIQUE,
                    library_id INTEGER NOT NULL REFERENCES libraries(id) ON DELETE CASCADE,
                    asset_name TEXT NOT NULL,
                    asset_type TEXT NOT NULL,
                    current_path TEXT NOT NULL,
                    content_hash TEXT NOT NULL,
                    observed_hash TEXT NOT NULL,
                    file_size INTEGER NOT NULL,
                    modified_time_utc TEXT NOT NULL,
                    status TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL,
                    created_by TEXT NOT NULL,
                    uid_version INTEGER NOT NULL DEFAULT 1
                );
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
                    updated_at TEXT NOT NULL,
                    UNIQUE(asset_id, file_path)
                );
                CREATE TABLE IF NOT EXISTS asset_metadata (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    asset_id INTEGER NOT NULL REFERENCES assets(id) ON DELETE CASCADE,
                    tags_json TEXT NOT NULL DEFAULT '[]',
                    metadata_status TEXT NOT NULL,
                    vector_state TEXT NOT NULL DEFAULT 'pending',
                    subtype TEXT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL,
                    UNIQUE(asset_id)
                );
                CREATE TABLE IF NOT EXISTS asset_descriptions (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    asset_id INTEGER NOT NULL REFERENCES assets(id) ON DELETE CASCADE,
                    asset_name TEXT NOT NULL,
                    asset_type TEXT NOT NULL,
                    asset_path TEXT NOT NULL,
                    description TEXT NOT NULL,
                    backend_endpoint TEXT NOT NULL,
                    mode TEXT NOT NULL,
                    generated_at TEXT NOT NULL,
                    metadata_status TEXT NOT NULL DEFAULT 'ready',
                    UNIQUE(asset_id)
                );
                CREATE TABLE IF NOT EXISTS asset_description_vectors (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    asset_id INTEGER NOT NULL REFERENCES assets(id) ON DELETE CASCADE,
                    angle_type TEXT NOT NULL DEFAULT '整体',
                    embedding_model TEXT NOT NULL,
                    vector_dim INTEGER NOT NULL,
                    vector_blob BLOB NOT NULL,
                    vectorized_at TEXT NOT NULL,
                    UNIQUE(asset_id, angle_type, embedding_model)
                );
                """;
            await command.ExecuteNonQueryAsync(ct);
        }

        public async Task<SqliteConnection> OpenConnectionAsync(CancellationToken ct = default)
        {
            await EnsureSchemaAsync(ct);
            return await OpenConnectionCoreAsync(ct);
        }

        public SqliteConnection OpenConnection()
        {
            EnsureSchemaAsync().GetAwaiter().GetResult();
            var connection = new SqliteConnection($"Data Source={DatabasePath}");
            connection.Open();
            return connection;
        }

        public Task UpdateSubtypeAsync(long assetId, string subtype, CancellationToken ct = default)
            => Task.CompletedTask;

        private static async Task<SqliteConnection> OpenConnectionCoreAsync(string databasePath, CancellationToken ct)
        {
            var connection = new SqliteConnection($"Data Source={databasePath}");
            await connection.OpenAsync(ct);
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA foreign_keys = ON;";
            await command.ExecuteNonQueryAsync(ct);
            return connection;
        }

        private Task<SqliteConnection> OpenConnectionCoreAsync(CancellationToken ct)
            => OpenConnectionCoreAsync(DatabasePath, ct);
    }
}
