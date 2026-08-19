using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AssetsLibrarySystem.Application.Models;
using AssetsLibrarySystem.Application.Services.Infrastructure;

namespace AssetsLibrarySystem.Application.Services.AssetLibrary;

public sealed class AssetFileLookup
{
    private IAssetDatabase AssetDatabase { get; }

    public AssetFileLookup(IAssetDatabase assetDatabase)
    {
        AssetDatabase = assetDatabase;
    }

    public async Task ApplyToAsync(IReadOnlyList<AssetSearchDocument> results, CancellationToken ct = default)
    {
        if (results.Count == 0)
        {
            return;
        }

        var filesByUid = await LoadAsync(results.Select(item => item.AssetUid), ct).ConfigureAwait(false);
        foreach (var result in results)
        {
            if (filesByUid.TryGetValue(result.AssetUid, out var files) && files.Length > 0)
            {
                result.FileVariants = files;
                result.OpenPath = files
                    .OrderByDescending(item => item.ScaleX)
                    .ThenByDescending(item => item.FileSize)
                    .Select(item => item.Path)
                    .First();
            }
            else if (string.IsNullOrWhiteSpace(result.OpenPath))
            {
                result.OpenPath = result.CurrentPath;
            }
        }
    }

    private async Task<Dictionary<string, SearchAssetFileVariant[]>> LoadAsync(
        IEnumerable<string> assetUids,
        CancellationToken ct)
    {
        var uids = assetUids
            .Where(uid => !string.IsNullOrWhiteSpace(uid))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var map = new Dictionary<string, SearchAssetFileVariant[]>(StringComparer.Ordinal);
        if (uids.Length == 0)
        {
            return map;
        }

        await using var connection = await AssetDatabase.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var exists = connection.CreateCommand();
        exists.CommandText = """
            SELECT 1 FROM sqlite_master
            WHERE type = 'table' AND name = 'asset_files'
            LIMIT 1;
            """;
        if (await exists.ExecuteScalarAsync(ct).ConfigureAwait(false) is null)
        {
            return map;
        }

        await using var command = connection.CreateCommand();
        var names = new List<string>(uids.Length);
        for (var i = 0; i < uids.Length; i++)
        {
            var name = $"$uid{i}";
            names.Add(name);
            command.Parameters.AddWithValue(name, uids[i]);
        }

        command.CommandText = $"""
            SELECT a.asset_uid, f.file_path, f.scale_x, f.file_size
            FROM asset_files AS f
            INNER JOIN assets AS a ON a.id = f.asset_id
            WHERE a.asset_uid IN ({string.Join(", ", names)});
            """;

        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var buckets = new Dictionary<string, List<SearchAssetFileVariant>>(StringComparer.Ordinal);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var uid = reader.GetString(0);
            if (!buckets.TryGetValue(uid, out var list))
            {
                list = [];
                buckets[uid] = list;
            }

            list.Add(new SearchAssetFileVariant
            {
                Path = reader.GetString(1),
                ScaleX = reader.GetInt32(2),
                FileSize = reader.GetInt64(3)
            });
        }

        foreach (var pair in buckets)
        {
            map[pair.Key] = pair.Value.ToArray();
        }

        return map;
    }
}
