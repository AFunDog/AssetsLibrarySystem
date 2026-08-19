using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace AssetsLibrarySystem.Application.Models;

public sealed record DashboardMetric(string Label, string Value, string Hint);

/// <summary>素材库类型：standard=普通素材库，clip=视频剪辑库（只收视频，描述/检索基于片段）</summary>
public enum LibraryKind
{
    Standard,
    Clip,
}

public sealed class LibraryWorkspace : ObservableModel
{
    public LibraryWorkspace()
    {
    }

    public LibraryWorkspace(long id, string name, string rootPath, string summary, string syncMode, int assetCount, LibraryKind kind = LibraryKind.Standard)
    {
        Id = id;
        Name = name;
        RootPath = rootPath;
        Summary = summary;
        SyncMode = syncMode;
        AssetCount = assetCount;
        Kind = kind;
    }

    public long Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string RootPath { get; init; } = string.Empty;

    /// <summary>素材库类型（standard/clip），clip 库只收视频并按片段描述</summary>
    public LibraryKind Kind { get; init; } = LibraryKind.Standard;

    public string Summary
    {
        get => field;
        set => SetProperty(ref field, value);
    } = string.Empty;

    public string SyncMode
    {
        get => field;
        set => SetProperty(ref field, value);
    } = string.Empty;

    public int AssetCount
    {
        get => field;
        set => SetProperty(ref field, value);
    }
}

public sealed class ManagedAssetRecord : ObservableModel
{
    public long DatabaseId { get; init; }
    public string AssetUid { get; init; } = string.Empty;
    public string Id => AssetUid;
    public string Name { get; init; } = string.Empty;

    /// <summary>所属素材库 ID（同名库可能重复，按 ID 区分归属）</summary>
    public long LibraryId { get; init; }
    public string LibraryName { get; init; } = string.Empty;

    /// <summary>素材类型（文本/图片/视频/音频/视频剪辑），可写以便类型转换后刷新</summary>
    public string AssetType
    {
        get => field;
        set => SetProperty(ref field, value);
    } = string.Empty;
    public string RelativePath { get; init; } = string.Empty;
    public string LocalPath { get; init; } = string.Empty;
    public string CurrentPath => LocalPath;

    /// <summary>同一素材的全部文件（含主文件）。旧记录可能为空。</summary>
    public IReadOnlyList<AssetFileVariant> Variants { get; init; } = [];

    public int VariantCount => Variants.Count > 0 ? Variants.Count : 1;

    /// <summary>打开/定位默认用最大倍率文件；无线索时回退主路径。</summary>
    public string PreferredOpenPath
    {
        get
        {
            if (Variants.Count == 0)
            {
                return LocalPath;
            }

            return Variants
                .OrderByDescending(item => item.ScaleX)
                .ThenByDescending(item => item.FileSize)
                .Select(item => item.FilePath)
                .First();
        }
    }

    public string ContentHash { get; init; } = string.Empty;
    public string ObservedHash { get; init; } = string.Empty;
    public string MetadataStatus { get; init; } = string.Empty;
    public long FileSize { get; init; }
    public DateTimeOffset ModifiedTimeUtc { get; init; }
    public bool IsDescribed
    {
        get => field;
        set => SetProperty(ref field, value);
    }

    public bool IsVectorized
    {
        get => field;
        set => SetProperty(ref field, value);
    }
    public string Summary { get; init; } = string.Empty;
    public string Subtype { get; init; } = string.Empty;
    public ObservableCollection<string> Tags { get; init; } = new();
    public string DescriptionStatusLabel => IsDescribed ? "已描述" : "未描述";
    public string FileSizeLabel => FormatFileSize(FileSize);

    public string Stage
    {
        get => field;
        set => SetProperty(ref field, value);
    } = string.Empty;

    public string AiState
    {
        get => field;
        set => SetProperty(ref field, value);
    } = string.Empty;

    private static string FormatFileSize(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        if (bytes < 1024 * 1024)
        {
            return $"{bytes / 1024d:F1} KB";
        }

        if (bytes < 1024L * 1024 * 1024)
        {
            return $"{bytes / 1024d / 1024:F1} MB";
        }

        return $"{bytes / 1024d / 1024 / 1024:F1} GB";
    }
}

public sealed class AssetFileVariant
{
    public string FilePath { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public int ScaleX { get; init; } = 1;
    public int? Width { get; init; }
    public int? Height { get; init; }
    public long FileSize { get; init; }
    public bool IsPrimary { get; init; }
    public bool IsPreferredOpen { get; init; }

    public string ScaleLabel => $"{ScaleX}×";

    public string DimensionLabel => Width is > 0 && Height is > 0 ? $"{Width}×{Height}" : string.Empty;

    public string FileSizeLabel => FormatFileSize(FileSize);

    public string RoleLabel
    {
        get
        {
            if (IsPrimary && IsPreferredOpen)
            {
                return "描述/打开";
            }

            if (IsPrimary)
            {
                return "描述用";
            }

            return IsPreferredOpen ? "打开用" : string.Empty;
        }
    }

    private static string FormatFileSize(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        if (bytes < 1024 * 1024)
        {
            return $"{bytes / 1024d:F1} KB";
        }

        if (bytes < 1024L * 1024 * 1024)
        {
            return $"{bytes / 1024d / 1024:F1} MB";
        }

        return $"{bytes / 1024d / 1024 / 1024:F1} GB";
    }
}

public sealed record AiCapabilityRecord(string Name, string Endpoint, string Summary);
