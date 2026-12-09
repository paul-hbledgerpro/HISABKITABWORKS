using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using PuppeteerSharp;

// Isolated HTTP fixtures only. Does not run the desktop application, sign into
// a portal, open a client database, or import accounting data.
var assembly = Assembly.Load("HISAB KITAB");
var service = assembly.GetType("ManagerPaperworkSystem.WinForms.PortalSyncService")!;
var generate = service.GetMethod("GenerateReportAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
var parse = service.GetMethod("ParseRenderedZReport", BindingFlags.NonPublic | BindingFlags.Static)!;
var parsePdf = service.GetMethod("ReadZReportBatch", BindingFlags.NonPublic | BindingFlags.Static)!;
var storeCheck = assembly.GetType("ManagerPaperworkSystem.WinForms.PortalStoreIsolationPolicy")!
    .GetMethod("ValidateZReportStore")!;
using var portProbe = new TcpListener(IPAddress.Loopback, 0);
portProbe.Start();
var port = ((IPEndPoint)portProbe.LocalEndpoint).Port;
portProbe.Stop();
using var listener = new HttpListener();
var origin = $"http://localhost:{port}";
listener.Prefixes.Add(origin + "/");
listener.Start();
var query = "?request=opaque-fixture";
var reportBatch = "1690";
var store = "GALAXY SMOKE SHOP";
using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(5));
var server = Task.Run(async () => {
    while (!cancellation.IsCancellationRequested) {
        HttpListenerContext context;
        try { context = await listener.GetContextAsync(); }
        catch (Exception) when (cancellation.IsCancellationRequested) { break; }
        var body = context.Request.Url!.AbsolutePath.StartsWith("/Report/ViewReportResult")
            ? $"<html><body><pre>{store}\n20 S STATE ST\nELGIN, IL\nZ-Report\nRegister Number: 2\nBatch: {reportBatch}\nUser: fixture\nStart Date: 12/08/2026 08:00:00\nEnd Date: 12/08/2026 22:00:00\nNet Sales: 10.00\nCASH (1) 10.00</pre></body></html>"
            : $$"""
              <html><body><span id="ReportTypeValue_0">1</span>
              <select id="cbxReportPeriod"><option value="13">Custom</option></select>
              <input id="dtRTPStartDate"><input id="dtRTPEndDate">
              <label>Batch<select id="cbxBatch"><option value="90000">1690</option></select></label>
              <script>function ViewReport(){window.open('/Report/ViewReportResult{{query}}','_blank');}</script>
              </body></html>
              """;
        var bytes = Encoding.UTF8.GetBytes(body);
        context.Response.ContentType = "text/html; charset=utf-8";
        await context.Response.OutputStream.WriteAsync(bytes);
        context.Response.Close();
    }
});
var output = Path.Combine(Path.GetTempPath(), "HK-ReportViewer-Fixture-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(output);
try {
    await using var browser = await Puppeteer.LaunchAsync(new LaunchOptions {
        Headless = true, ExecutablePath = Environment.GetEnvironmentVariable("HK_TEST_CHROME") ?? @"C:\Program Files\Google\Chrome\Application\chrome.exe"
    });
    var page = await browser.NewPageAsync();
    var cases = new[] {
        (Query:"?request=opaque-fixture", Batch:"1690", Store:"GALAXY SMOKE SHOP", Reject:""),
        (Query:"", Batch:"1690", Store:"GALAXY SMOKE SHOP", Reject:""),
        (Query:"?BatchID=90000&BatchName=1690", Batch:"1690", Store:"GALAXY SMOKE SHOP", Reject:""),
        (Query:"?request=opaque-fixture", Batch:"1689", Store:"GALAXY SMOKE SHOP", Reject:"selected batch"),
        (Query:"?request=opaque-fixture", Batch:"1690", Store:"ELGIN SMOKE SHOP", Reject:"Store verification failed"),
        (Query:"?BatchName=1689", Batch:"1690", Store:"GALAXY SMOKE SHOP", Reject:"different batch")
    };
    for (var i=0; i<cases.Length; i++) {
        var fixture=cases[i]; query=fixture.Query; reportBatch=fixture.Batch; store=fixture.Store;
        await page.GoToAsync(origin);
        var folder=Path.Combine(output,i.ToString()); Directory.CreateDirectory(folder);
        try {
            var task=(Task)generate.Invoke(null,[browser,page,folder,new DateOnly(2026,12,8),"Z fixture",Path.Combine(folder,"report.pdf"),Path.Combine(folder,"report.png"),cancellation.Token,"1690",true])!;
            await task;
            var result=task.GetType().GetProperty("Result")!.GetValue(task)!;
            var text=(string)result.GetType().GetProperty("RenderedText")!.GetValue(result)!;
            parse.Invoke(null,[text,"1690"]);
            parsePdf.Invoke(null,[Path.Combine(folder,"report.pdf"),"1690"]);
            storeCheck.Invoke(null,[text,"GALAXY SMOKE SHOP (ELGIN, IL - 60123)"]);
            if(fixture.Reject.Length>0) throw new Exception("Unsafe fixture accepted");
            if(!File.Exists(Path.Combine(folder,"report.pdf"))) throw new Exception("PDF not captured");
        }
        catch(Exception error) {
            var actual=error is TargetInvocationException ? error.InnerException! : error;
            if(fixture.Reject.Length==0 || !actual.Message.Contains(fixture.Reject,StringComparison.OrdinalIgnoreCase)) throw;
        }
        if((await page.BrowserContext.PagesAsync()).Any(p=>p.Url.Contains("/Report/ViewReportResult")))
            throw new Exception("Report popup was not closed after success/rejection");
        Console.WriteLine($"PASS fixture {i+1}: {(fixture.Reject.Length==0 ? "captured and verified" : "rejected " + fixture.Reject)}");
    }
} finally {
    cancellation.Cancel(); listener.Stop(); await server;
}
Console.WriteLine("PASS: production viewer capture and batch/store guards; no client data accessed.");
