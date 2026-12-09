using ManagerPaperworkSystem.WinForms;
using Xunit;

namespace ManagerPaperworkSystem.Sync.Tests;

public class ReportViewerTests
{
    private const string Portal = "https://portal.example/Store/Home";
    private const string Viewer = "https://portal.example/Report/ViewReportResult";

    [Theory]
    [InlineData("")]
    [InlineData("?request=opaque-fixture")]
    [InlineData("?BatchID=&BatchName=")]
    [InlineData("?BatchID=1690")]
    [InlineData("?BatchName=1690")]
    [InlineData("?BatchID=98765&BatchName=1690")]
    [InlineData("?batchname=%201690%20")]
    public void CompatibleViewerCanProceedToMandatoryContentValidation(string query) =>
        PortalReportViewerPolicy.Validate(Viewer + query, Portal, "1690");

    [Theory]
    [InlineData("?BatchID=1689")]
    [InlineData("?BatchName=1689")]
    [InlineData("?BatchID=1690&BatchName=1689")]
    [InlineData("?BatchName=1690&BatchName=1689")]
    [InlineData("?BatchID=1690&BatchID=1689")]
    public void ExplicitWrongBatchStillStops(string query) =>
        Assert.Throws<InvalidOperationException>(() => PortalReportViewerPolicy.Validate(Viewer + query, Portal, "1690"));

    [Theory]
    [InlineData("https://other.example/Report/ViewReportResult")]
    [InlineData("http://portal.example/Report/ViewReportResult")]
    [InlineData("https://portal.example/Report/ViewReportResultExtra")]
    [InlineData("https://portal.example/Login")]
    [InlineData("not a URL")]
    public void UnrelatedViewerCannotProceed(string url) =>
        Assert.Throws<InvalidOperationException>(() => PortalReportViewerPolicy.Validate(url, Portal, "1690"));
}
