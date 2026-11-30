using System.Text.RegularExpressions;
using WorkTrace.App.Services;

namespace WorkTrace.App.Tests;

/// <summary>"O programie": the version, the build number and the commit come from the application assembly.</summary>
public sealed class ProductInfoTests
{
    [Theory]
    // A release: the SDK appends the commit, the release workflow passes its run number.
    [InlineData("0.1.4+71e704959708ee85bf80a6130b53159e9817559e", "57", "0.1.4", "57", "71e7049", "0.1.4 (kompilacja 57)")]
    // A developer's build: no build number.
    [InlineData("0.1.0+8AA6F3020970545354EDD0E29A2572F09C9BD9FA", null, "0.1.0", null, "8aa6f30", "0.1.0 (kompilacja lokalna)")]
    [InlineData("0.1.0", "", "0.1.0", null, null, "0.1.0 (kompilacja lokalna)")]
    // The MSIX build is numbered with four parts; the fourth belongs to the Store.
    [InlineData("0.1.4.0+71e704959708ee85", " 58 ", "0.1.4", "58", "71e7049", "0.1.4 (kompilacja 58)")]
    // What follows '+' is shown only when it is a commit.
    [InlineData("1.2.3+local", "9", "1.2.3", "9", null, "1.2.3 (kompilacja 9)")]
    [InlineData("2.0.0-beta.1+0123abc", null, "2.0.0-beta.1", null, "0123abc", "2.0.0-beta.1 (kompilacja lokalna)")]
    public void The_informational_version_is_split_into_version_and_commit(
        string informational, string? buildNumber, string version, string? build, string? commit, string summary)
    {
        var info = ProductInfo.Parse(informational, buildNumber);

        Assert.Equal(new ProductInfo(version, build, commit), info);
        Assert.Equal(summary, info.Summary);
    }

    [Fact]
    public void Without_an_informational_version_the_assembly_version_stands_in()
    {
        Assert.Equal("3.4.5", ProductInfo.Parse(null, null, new Version(3, 4, 5, 0)).Version);
        Assert.Equal("3.4", ProductInfo.Parse(" ", null, new Version(3, 4)).Version);
        Assert.Equal("?", ProductInfo.Parse(null, null).Version);
    }

    [Fact]
    public void The_running_application_knows_its_version()
    {
        var info = ProductInfo.Current;

        Assert.Matches(new Regex(@"^\d+\.\d+\.\d+$"), info.Version);
        Assert.Equal(ProductInfo.From(typeof(ProductInfo).Assembly), info);
        // A test run is never a release build, unless the release workflow passes its number to the tests too.
        Assert.True(info.Build is null || Regex.IsMatch(info.Build, @"^\d+$"));
        Assert.True(info.Commit is null || Regex.IsMatch(info.Commit, "^[0-9a-f]{7}$"));
    }
}
