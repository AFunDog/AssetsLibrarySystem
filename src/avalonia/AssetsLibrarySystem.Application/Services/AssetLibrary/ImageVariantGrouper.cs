using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace AssetsLibrarySystem.Application.Services.AssetLibrary;

internal static class ImageVariantGrouper
{
    private static readonly Regex ScaleSuffixRegex = new(
        @"(?:_|@)(\d+)x$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static ImageVariantName Parse(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var match = ScaleSuffixRegex.Match(stem);
        if (!match.Success)
        {
            return new ImageVariantName(stem, ScaleX: 1, HasExplicitScale: false);
        }

        if (!int.TryParse(match.Groups[1].Value, out var scaleX) || scaleX <= 0)
        {
            return new ImageVariantName(stem, ScaleX: 1, HasExplicitScale: false);
        }

        var logicalName = stem[..^match.Length];
        return new ImageVariantName(logicalName, scaleX, HasExplicitScale: true);
    }

    public static IReadOnlyList<ImageVariantGroup> GroupImages(IEnumerable<ImageVariantCandidate> candidates)
    {
        var groups = candidates
            .Select(ToMember)
            .GroupBy(
                member => (
                    Directory: member.Directory,
                    LogicalName: member.LogicalName),
                new DirectoryLogicalNameComparer())
            .Select(BuildGroup)
            .OrderBy(group => group.Directory, StringComparer.OrdinalIgnoreCase)
            .ThenBy(group => group.LogicalName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return groups;
    }

    private static ImageVariantMember ToMember(ImageVariantCandidate candidate)
    {
        var fullPath = Path.GetFullPath(candidate.FullPath);
        var fileName = Path.GetFileName(fullPath);
        var parsed = Parse(fileName);
        var directory = Path.GetDirectoryName(fullPath) ?? string.Empty;
        return new ImageVariantMember(
            fullPath,
            directory,
            fileName,
            parsed.LogicalName,
            parsed.ScaleX,
            parsed.HasExplicitScale,
            candidate.FileSize);
    }

    private static ImageVariantGroup BuildGroup(IEnumerable<ImageVariantMember> members)
    {
        var list = members
            .OrderBy(item => item.FullPath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var sample = list[0];
        return new ImageVariantGroup(
            sample.Directory,
            sample.LogicalName,
            list,
            SelectPrimaryPath(list),
            SelectPreferredOpenPath(list));
    }

    internal static string SelectPrimaryPath(IReadOnlyList<ImageVariantMember> members)
    {
        var originals = members.Where(item => !item.HasExplicitScale).ToArray();
        if (originals.Length > 0)
        {
            return originals
                .OrderBy(item => item.FileSize)
                .ThenBy(item => item.FullPath, StringComparer.OrdinalIgnoreCase)
                .First()
                .FullPath;
        }

        var oneX = members.Where(item => item.ScaleX == 1).ToArray();
        if (oneX.Length > 0)
        {
            return oneX
                .OrderBy(item => item.FileSize)
                .ThenBy(item => item.FullPath, StringComparer.OrdinalIgnoreCase)
                .First()
                .FullPath;
        }

        return members
            .OrderBy(item => item.ScaleX)
            .ThenBy(item => item.FullPath, StringComparer.OrdinalIgnoreCase)
            .First()
            .FullPath;
    }

    internal static string SelectPreferredOpenPath(IReadOnlyList<ImageVariantMember> members)
    {
        return members
            .OrderByDescending(item => item.ScaleX)
            .ThenByDescending(item => item.FileSize)
            .ThenBy(item => item.FullPath, StringComparer.OrdinalIgnoreCase)
            .First()
            .FullPath;
    }

    private sealed class DirectoryLogicalNameComparer : IEqualityComparer<(string Directory, string LogicalName)>
    {
        public bool Equals((string Directory, string LogicalName) x, (string Directory, string LogicalName) y)
            => string.Equals(x.Directory, y.Directory, StringComparison.OrdinalIgnoreCase)
               && string.Equals(x.LogicalName, y.LogicalName, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Directory, string LogicalName) obj)
            => HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Directory),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.LogicalName));
    }
}

internal readonly record struct ImageVariantCandidate(string FullPath, long FileSize);

internal readonly record struct ImageVariantName(string LogicalName, int ScaleX, bool HasExplicitScale);

internal sealed record ImageVariantMember(
    string FullPath,
    string Directory,
    string FileName,
    string LogicalName,
    int ScaleX,
    bool HasExplicitScale,
    long FileSize);

internal sealed record ImageVariantGroup(
    string Directory,
    string LogicalName,
    IReadOnlyList<ImageVariantMember> Members,
    string PrimaryPath,
    string PreferredOpenPath);
