using AssetsLibrarySystem.Application.Services.AssetLibrary;
using Xunit;

namespace AssetsLibrarySystem.Application.Tests;

public sealed class ImageVariantGrouperTests
{
    [Theory]
    [InlineData("爱音的房间（黄昏）.png", "爱音的房间（黄昏）", 1, false)]
    [InlineData("爱音的房间（黄昏）_4x.png", "爱音的房间（黄昏）", 4, true)]
    [InlineData("爱音的房间（黄昏）_2x.png", "爱音的房间（黄昏）", 2, true)]
    [InlineData("cover@2x.webp", "cover", 2, true)]
    [InlineData("cover_4X.PNG", "cover", 4, true)]
    [InlineData("爱音的房间（黄昏）_监控.png", "爱音的房间（黄昏）_监控", 1, false)]
    [InlineData("睦家外景（黄昏）_2.png", "睦家外景（黄昏）_2", 1, false)]
    [InlineData("睦家外景（黄昏）_2_2x.png", "睦家外景（黄昏）_2", 2, true)]
    [InlineData("cover_0x.png", "cover_0x", 1, false)]
    [InlineData("cover_999999999999999999x.png", "cover_999999999999999999x", 1, false)]
    public void Parse_StripsOnlyTrailingScaleSuffix(string fileName, string logicalName, int scaleX, bool explicitScale)
    {
        var parsed = ImageVariantGrouper.Parse(fileName);

        Assert.Equal(logicalName, parsed.LogicalName);
        Assert.Equal(scaleX, parsed.ScaleX);
        Assert.Equal(explicitScale, parsed.HasExplicitScale);
    }

    [Fact]
    public void Group_MergesScaleVariantsAndKeepsSemanticSiblingsSeparate()
    {
        var directory = @"D:\bg\mygo";
        var groups = ImageVariantGrouper.GroupImages(
        [
            Candidate(directory, "爱音的房间（黄昏）.png", 276_903),
            Candidate(directory, "爱音的房间（黄昏）_4x.png", 13_504_104),
            Candidate(directory, "爱音的房间（黄昏）_监控.png", 583_345),
            Candidate(directory, "爱音的房间（黄昏）_监控_附加标记.png", 586_215),
        ]);

        Assert.Equal(3, groups.Count);

        var dusk = Assert.Single(groups, item => item.LogicalName == "爱音的房间（黄昏）");
        Assert.Equal(2, dusk.Members.Count);
        Assert.Equal(Path.Combine(directory, "爱音的房间（黄昏）.png"), dusk.PrimaryPath);
        Assert.Equal(Path.Combine(directory, "爱音的房间（黄昏）_4x.png"), dusk.PreferredOpenPath);

        Assert.Contains(groups, item => item.LogicalName == "爱音的房间（黄昏）_监控");
        Assert.Contains(groups, item => item.LogicalName == "爱音的房间（黄昏）_监控_附加标记");
    }

    [Fact]
    public void Group_KeepsVersionTwoWithItsOwnScale()
    {
        var directory = @"D:\bg";
        var groups = ImageVariantGrouper.GroupImages(
        [
            Candidate(directory, "睦家外景（黄昏）.png", 100),
            Candidate(directory, "睦家外景（黄昏）_2.png", 110),
            Candidate(directory, "睦家外景（黄昏）_2_2x.png", 400),
        ]);

        Assert.Equal(2, groups.Count);
        var versionTwo = Assert.Single(groups, item => item.LogicalName == "睦家外景（黄昏）_2");
        Assert.Equal(2, versionTwo.Members.Count);
        Assert.Equal(Path.Combine(directory, "睦家外景（黄昏）_2.png"), versionTwo.PrimaryPath);
        Assert.Equal(Path.Combine(directory, "睦家外景（黄昏）_2_2x.png"), versionTwo.PreferredOpenPath);
    }

    [Fact]
    public void Group_CrossExtensionPrefersSmallerOriginalAsPrimary()
    {
        var directory = @"D:\bg";
        var groups = ImageVariantGrouper.GroupImages(
        [
            Candidate(directory, "素世家门口.jpg", 800_000),
            Candidate(directory, "素世家门口_1x.png", 1_594_420),
            Candidate(directory, "素世家门口_4x.png", 8_000_000),
        ]);

        var group = Assert.Single(groups);
        Assert.Equal("素世家门口", group.LogicalName);
        Assert.Equal(3, group.Members.Count);
        Assert.Equal(Path.Combine(directory, "素世家门口.jpg"), group.PrimaryPath);
        Assert.Equal(Path.Combine(directory, "素世家门口_4x.png"), group.PreferredOpenPath);
    }

    [Fact]
    public void Group_DoesNotMergeFilesInDifferentDirectories()
    {
        var groups = ImageVariantGrouper.GroupImages(
        [
            Candidate(@"D:\a", "room.png", 10),
            Candidate(@"D:\b", "room_4x.png", 40),
        ]);

        Assert.Equal(2, groups.Count);
    }

    private static ImageVariantCandidate Candidate(string directory, string fileName, long fileSize)
        => new(Path.Combine(directory, fileName), fileSize);
}
