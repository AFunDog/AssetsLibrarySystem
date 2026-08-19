using AssetsLibrarySystem.Application.Models;
using AssetsLibrarySystem.Application.Services.AssetLibrary;
using AssetsLibrarySystem.Application.Services.Infrastructure;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AssetsLibrarySystem.Application.Tests;

public sealed class AssetFileLookupTests : IAsyncDisposable
{
    private string DatabasePath { get; } = Path.Combine(Path.GetTempPath(), $"lookup-{Guid.NewGuid():N}.db");

    [Fact]
    public async Task ApplyToAsync_SetsOpenPathToLargestScale()
    {
        var database = new LookupTestDatabase(DatabasePath);
        await database.EnsureSchemaAsync();
        await using (var connection = await database.OpenConnectionAsync())
        {
            await using var seed = connection.CreateCommand();
            seed.CommandText = """
                INSERT INTO libraries (id, name, root_path, created_at, updated_at)
                VALUES (1, 'lib', 'C:\lib', '2024-01-01T00:00:00Z', '2024-01-01T00:00:00Z');
                INSERT INTO assets (id, asset_uid, library_id, asset_name, asset_type, current_path,
                    content_hash, observed_hash, file_size, modified_time_utc, status, created_at, updated_at, created_by)
                VALUES (1, 'asset_room', 1, 'room.png', '图片', 'C:\lib\room.png',
                    'h', 'h', 10, '2024-01-01T00:00:00Z', 'ok', '2024-01-01T00:00:00Z', '2024-01-01T00:00:00Z', 'test');
                INSERT INTO asset_files (asset_id, file_path, file_name, scale_x, file_size, content_hash,
                    modified_time_utc, is_primary, created_at, updated_at)
                VALUES
                    (1, 'C:\lib\room.png', 'room.png', 1, 10, 'h', '2024-01-01T00:00:00Z', 1, '2024-01-01T00:00:00Z', '2024-01-01T00:00:00Z'),
                    (1, 'C:\lib\room_4x.png', 'room_4x.png', 4, 40, 'h4', '2024-01-01T00:00:00Z', 0, '2024-01-01T00:00:00Z', '2024-01-01T00:00:00Z');
                """;
            await seed.ExecuteNonQueryAsync();
        }

        var lookup = new AssetFileLookup(database);
        var result = new AssetSearchDocument
        {
            AssetUid = "asset_room",
            CurrentPath = @"C:\lib\room.png"
        };
        await lookup.ApplyToAsync([result]);

        Assert.Equal(@"C:\lib\room_4x.png", result.OpenPath);
        Assert.Equal(2, result.FileVariants.Length);
    }

    public async ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(DatabasePath);
        await Task.CompletedTask;
    }

    private sealed class LookupTestDatabase(string databasePath) : IAssetDatabase
    {
        public string DatabasePath { get; } = databasePath;

        public async Task EnsureSchemaAsync(CancellationToken ct = default)
        {
            await using var connection = await OpenConnectionCoreAsync(ct);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS libraries (
                    id INTEGER PRIMARY KEY, name TEXT NOT NULL, root_path TEXT NOT NULL,
                    created_at TEXT NOT NULL, updated_at TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS assets (
                    id INTEGER PRIMARY KEY, asset_uid TEXT NOT NULL UNIQUE, library_id INTEGER NOT NULL,
                    asset_name TEXT NOT NULL, asset_type TEXT NOT NULL, current_path TEXT NOT NULL,
                    content_hash TEXT NOT NULL, observed_hash TEXT NOT NULL, file_size INTEGER NOT NULL,
                    modified_time_utc TEXT NOT NULL, status TEXT NOT NULL, created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL, created_by TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS asset_files (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    asset_id INTEGER NOT NULL REFERENCES assets(id) ON DELETE CASCADE,
                    file_path TEXT NOT NULL, file_name TEXT NOT NULL, scale_x INTEGER NOT NULL DEFAULT 1,
                    width INTEGER NULL, height INTEGER NULL, file_size INTEGER NOT NULL,
                    content_hash TEXT NOT NULL, modified_time_utc TEXT NOT NULL,
                    is_primary INTEGER NOT NULL DEFAULT 0, created_at TEXT NOT NULL, updated_at TEXT NOT NULL);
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

        private async Task<SqliteConnection> OpenConnectionCoreAsync(CancellationToken ct)
        {
            var connection = new SqliteConnection($"Data Source={DatabasePath}");
            await connection.OpenAsync(ct);
            return connection;
        }
    }
}
