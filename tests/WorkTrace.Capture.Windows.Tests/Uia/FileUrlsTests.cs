using WorkTrace.Capture.Windows.Uia;

namespace WorkTrace.Capture.Windows.Tests.Uia;

public class FileUrlsTests
{
    [Theory]
    [InlineData("file:///C:/Clients/Acme/Budget%202026.xlsx", @"C:\Clients\Acme\Budget 2026.xlsx")]
    [InlineData("file://fileserver/acme/Reports/q1.docx", @"\\fileserver\acme\Reports\q1.docx")]
    [InlineData(@"C:\Clients\Globex\plan.pptx", @"C:\Clients\Globex\plan.pptx")]
    [InlineData(@"\\fileserver\globex\plan.pptx", @"\\fileserver\globex\plan.pptx")]
    [InlineData("FILE:///D:/x.txt", @"D:\x.txt")]
    public void TryToPath_ConvertsFileUrlsAndKeepsPaths(string input, string expected)
    {
        Assert.True(FileUrls.TryToPath(input, out var path));
        Assert.Equal(expected, path);
    }

    [Theory]
    [InlineData("https://acme.example/sites/x/Budget.xlsx")]
    [InlineData("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}")]
    [InlineData(@"\\?\C:\x")]
    [InlineData("relative\\path.txt")]
    [InlineData("")]
    [InlineData(null)]
    public void TryToPath_RejectsNonFileLocations(string? input) =>
        Assert.False(FileUrls.TryToPath(input, out _));

    [Theory]
    [InlineData(@"\\fileserver\acme\Reports", @"\\fileserver\acme")]
    [InlineData(@"\\fileserver\acme", @"\\fileserver\acme")]
    [InlineData(@"C:\Clients", null)]
    public void UncRoot(string path, string? expected) => Assert.Equal(expected, FileUrls.UncRoot(path));
}
