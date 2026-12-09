using ManagerPaperworkSystem.WinForms;
using Xunit;

namespace ManagerPaperworkSystem.Sync.Tests;

public class ClientHealthJournalTests
{
    [Fact]
    public void WeeklyIdentityIsStableDuringWeekAndIsolatedByStoreAndDatabase() {
        var root=Path.Combine(Path.GetTempPath(),"HK-Health-Fixture");
        var first=ClientHealthJournal.ScopeDirectory(root,"STORE_A","Database_A");
        var second=ClientHealthJournal.ScopeDirectory(root,"STORE_B","Database_B");
        var remapped=ClientHealthJournal.ScopeDirectory(root,"STORE_A","Database_B");
        var monday=new DateTimeOffset(2026,12,7,0,0,0,TimeSpan.Zero);
        Assert.Equal(ClientHealthJournal.WeeklyId(first,monday),ClientHealthJournal.WeeklyId(first,monday.AddDays(6)));
        Assert.NotEqual(ClientHealthJournal.WeeklyId(first,monday),ClientHealthJournal.WeeklyId(first,monday.AddDays(7)));
        Assert.NotEqual(ClientHealthJournal.WeeklyId(first,monday),ClientHealthJournal.WeeklyId(second,monday));
        Assert.NotEqual(first,remapped);
    }
    [Fact]
    public void RetryNeverReassignsStoredReportToSelectedStoreAndPreservesPayload() {
        var root=Path.Combine(Path.GetTempPath(),"HK-Health-Fixture-"+Guid.NewGuid().ToString("N"));
        try {
            var directory=ClientHealthJournal.ScopeDirectory(root,"STORE_A","Database_A");
            var report=new ClientHealthReport(Guid.NewGuid(),"STORE_A","1.0.189",DateTimeOffset.UtcNow,"sync",[new("ZReports","VIEWER_BATCH_MISMATCH","Error")]);
            ClientHealthJournal.Save(directory,report);
            var first=Assert.Single(ClientHealthJournal.Pending(directory,"STORE_A"));
            Assert.Empty(ClientHealthJournal.Pending(directory,"STORE_B"));
            ClientHealthJournal.Save(directory,report with {Checks=[new("ZReports","OK","Info")]});
            Assert.Equal(first.Bytes,Assert.Single(ClientHealthJournal.Pending(directory,"STORE_A")).Bytes);
            File.WriteAllText(first.Path+".sent","fixture");
            Assert.Empty(ClientHealthJournal.Pending(directory,"STORE_A"));
            Assert.True(ClientHealthJournal.Contains(directory,report.Id));
        } finally { if(Directory.Exists(root)) Directory.Delete(root,true); }
    }
    [Fact]
    public void PublicReportContainsNoRawErrorOrCredentials() {
        var message="login failed; password=fixture-secret; token=fixture-token; email=private@example.test";
        Assert.Equal("PORTAL_LOGIN",ClientHealthJournal.Classify(message));
        var report=new ClientHealthReport(Guid.NewGuid(),"STORE_A","1.0.189",DateTimeOffset.UtcNow,"sync",[new("ZReports",ClientHealthJournal.Classify(message),"Error")]);
        var json=System.Text.Json.JsonSerializer.Serialize(report,ClientHealthJournal.Json);
        Assert.DoesNotContain("fixture-secret",json); Assert.DoesNotContain("fixture-token",json);
        Assert.DoesNotContain("private@",json); Assert.DoesNotContain("password",json);
    }
    [Theory]
    [InlineData("Stopped at batch 1690: viewer mismatch", "1690")]
    [InlineData("Batch 3004: store verification failed", "3004")]
    [InlineData("token=fixture-secret; batch email@example.test", null)]
    public void OnlyNumericBatchReferenceIsRetained(string message,string? expected) => Assert.Equal(expected,ClientHealthJournal.Batch(message));
}
