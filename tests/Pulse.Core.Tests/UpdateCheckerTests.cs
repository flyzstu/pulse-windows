using Pulse.Core.Updates;
using Xunit;

namespace Pulse.Core.Tests;

public sealed class UpdateCheckerTests
{
    [Theory]
    [InlineData("0.1.7", "v0.1.8", true)]
    [InlineData("v0.1.7", "v0.2.0", true)]
    [InlineData("0.1.8", "v0.1.8", false)]
    [InlineData("0.2.0", "v0.1.9", false)]
    [InlineData("0.1.7.0", "v0.1.8", true)]
    public void IsNewerVersion_ComparesSemVerCorrectly(string current, string latest, bool expected)
    {
        Assert.Equal(expected, UpdateChecker.IsNewerVersion(current, latest));
    }

    [Fact]
    public void EvaluateRelease_PicksMatchingMsiForStandaloneAndLite()
    {
        var release = new GitHubRelease(
            TagName: "v0.1.8",
            HtmlUrl: "https://github.com/flyzstu/pulse-windows/releases/tag/v0.1.8",
            Assets: new List<ReleaseAsset>
            {
                new("PulseWindows-win-x64-lite.msi", "https://example.com/lite.msi", 25_000_000),
                new("PulseWindows-win-x64-standalone.msi", "https://example.com/standalone.msi", 75_000_000),
                new("SHA256SUMS.txt", "https://example.com/SHA256SUMS.txt", 300),
            });

        var standalone = UpdateChecker.EvaluateRelease("0.1.7", release, isStandaloneBuild: true);
        Assert.True(standalone.HasUpdate);
        Assert.Equal("PulseWindows-win-x64-standalone.msi", standalone.MsiFileName);
        Assert.Equal("https://example.com/standalone.msi", standalone.MsiDownloadUrl);
        Assert.Equal("https://example.com/SHA256SUMS.txt", standalone.ChecksumsDownloadUrl);

        var lite = UpdateChecker.EvaluateRelease("0.1.7", release, isStandaloneBuild: false);
        Assert.True(lite.HasUpdate);
        Assert.Equal("PulseWindows-win-x64-lite.msi", lite.MsiFileName);
        Assert.Equal("https://example.com/lite.msi", lite.MsiDownloadUrl);
    }

    [Fact]
    public void ParseExpectedSha256_ExtractsMatchingFilenameHash()
    {
        const string sums = """
        aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  PulseWindows-win-x64-lite.msi
        bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb  PulseWindows-win-x64-standalone.msi
        """;

        Assert.Equal(
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            UpdateChecker.ParseExpectedSha256(sums, "PulseWindows-win-x64-lite.msi"));
        Assert.Equal(
            "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            UpdateChecker.ParseExpectedSha256(sums, "PulseWindows-win-x64-standalone.msi"));
        Assert.Null(UpdateChecker.ParseExpectedSha256(sums, "missing.msi"));
    }
}
