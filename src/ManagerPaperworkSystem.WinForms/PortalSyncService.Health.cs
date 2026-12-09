using System.Net.Http.Json;
using System.Diagnostics;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;

namespace ManagerPaperworkSystem.WinForms;

internal static partial class PortalSyncService
{
    private static readonly SemaphoreSlim HealthGate = new(1,1);
    private static DateTime _lastHealthUploadAttemptUtc;
    private static string HealthRoot => Path.Combine(AppBootstrap.AppDataPath,"Client Health");
    private const string HealthPath = "/api/v1/product-health/HISAB-KITAB";

    private static bool IsLicensedHealthScope(PortalStoreSyncSettings settings) =>
        !DemoRuntime.IsEnabled && LicenseRuntime.CurrentLicense?.Businesses.Any(b =>
            b.BusinessId == settings.BusinessId && b.StoreGuid == settings.StoreGuid &&
            string.Equals(b.DatabaseName,settings.DatabaseName,StringComparison.OrdinalIgnoreCase)) == true;

    private static void RecordHealth(PortalStoreSyncSettings settings, PortalSyncReportKind kind, PortalSyncRunResult result, bool pending = false) {
        try {
            if (!IsLicensedHealthScope(settings)) return;
            var check = new ClientHealthCheck(pending ? "PendingDrops" : kind.ToString(),result.Success ? "OK" : ClientHealthJournal.Classify(result.Message),
                result.Success ? "Info" : "Error", ClientHealthJournal.Batch(result.Message));
            var report = new ClientHealthReport(Guid.NewGuid(),settings.StoreGuid,AppUpdateStartupService.CurrentVersion,
                DateTimeOffset.UtcNow,pending ? "pending-drops" : kind == PortalSyncReportKind.ZReports ? "z-sync" : "cash-sync",[check]);
            ClientHealthJournal.Save(ClientHealthJournal.ScopeDirectory(HealthRoot,settings.StoreGuid,settings.DatabaseName),report);
        } catch { /* Diagnostic persistence must never prevent financial work. */ }
    }

    // Invoked by the app's existing recovery timer and headless scheduler.
    // No schema setup, SaveChanges, accounting repair, or portal import runs here.
    internal static async Task RunClientHealthAsync(CancellationToken ct = default) {
        if (DemoRuntime.IsEnabled || !await HealthGate.WaitAsync(0,ct)) return;
        try {
            var stores = PortalSyncSettingsStore.Load().Stores.Where(IsLicensedHealthScope).ToArray();
            foreach (var settings in stores) {
                try { await CollectWeeklyHealthAsync(settings,ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { /* The next recovery tick retries this store independently. */ }
            }
            if (DateTime.UtcNow - _lastHealthUploadAttemptUtc < TimeSpan.FromMinutes(15)) return;
            _lastHealthUploadAttemptUtc = DateTime.UtcNow;
            using var http = new HttpClient { BaseAddress=new Uri("https://api.centriqtechnologies.com"),Timeout=TimeSpan.FromSeconds(15) };
            foreach (var settings in stores) {
                var directory=ClientHealthJournal.ScopeDirectory(HealthRoot,settings.StoreGuid,settings.DatabaseName);
                foreach (var pending in ClientHealthJournal.Pending(directory,settings.StoreGuid).Take(10)) {
                    try {
                        // Sign the captured store, never the UI's currently selected store.
                        if (!IsLicensedHealthScope(settings)) break;
                        var license=LicenseRuntime.CurrentLicense!;
                        var proof=DeviceLicenseService.CreateGatewayRequestProof("POST",HealthPath,settings.StoreGuid,
                            license.CustomerId,license.LicenseId,pending.Bytes);
                        using var response=await http.PostAsJsonAsync(HealthPath,new {
                            payloadBase64=Convert.ToBase64String(pending.Bytes),
                            proof=new {proof.DeviceId,proof.Timestamp,proof.Nonce,proof.BodySha256,proof.DeviceProof,proof.LicenseEnvelope}
                        },ct);
                        if (response.StatusCode is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Conflict or System.Net.HttpStatusCode.RequestEntityTooLarge) {
                            File.WriteAllText(pending.Path+".rejected",((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture));
                            continue;
                        }
                        if (!response.IsSuccessStatusCode) break;
                        File.WriteAllText(pending.Path+".sent",DateTimeOffset.UtcNow.ToString("O"));
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch { break; }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch { /* Support telemetry is optional; errors cannot interrupt bookkeeping. */ }
        finally { HealthGate.Release(); }
    }

    private static async Task CollectWeeklyHealthAsync(PortalStoreSyncSettings settings, CancellationToken ct) {
        var directory=ClientHealthJournal.ScopeDirectory(HealthRoot,settings.StoreGuid,settings.DatabaseName);
        var now=DateTimeOffset.UtcNow;
        var id=ClientHealthJournal.WeeklyId(directory,now);
        if (ClientHealthJournal.Contains(directory,id)) return;
        var checks=new List<ClientHealthCheck>();
        foreach (var kind in Enum.GetValues<PortalSyncReportKind>()) {
            var last=kind==PortalSyncReportKind.ZReports ? settings.LastZReportSuccessUtc : settings.LastCashSummarySuccessUtc;
            var code=!settings.IsEnabled(kind) ? "SYNC_DISABLED" : !last.HasValue || now-last.Value > TimeSpan.FromDays(2) ? "SYNC_STALE" : "OK";
            checks.Add(new(kind.ToString(),code,code=="OK" ? "Info":"Warning"));
        }
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try {
            await using var db=CreateStoreDatabase(settings);
            db.Database.SetCommandTimeout(5);
            if (!await db.Database.CanConnectAsync(timeout.Token)) checks.Add(new("Database","DATABASE_UNAVAILABLE","Error"));
            else {
                checks.Add(new("Database","OK","Info"));
                // Resolve explicitly; no fallback to the first store in a database.
                var matches=await db.Stores.AsNoTracking().Where(x=>x.Name==settings.BusinessName).Select(x=>x.Id).Take(2).ToListAsync(timeout.Token);
                if(matches.Count==1) {
                    var cutoff=DateTime.UtcNow.AddDays(-1); var storeId=matches[0];
                    var waiting=await db.PendingShiftDrops.AsNoTracking().AnyAsync(x=>x.StoreId==storeId && x.Status=="Pending" && x.CreatedUtc<cutoff,timeout.Token);
                    checks.Add(new("PendingDrops",waiting ? "PENDING_DROPS":"OK",waiting ? "Warning":"Info"));
                } else checks.Add(new("PendingDrops","HEALTH_UNKNOWN","Warning"));
            }
        } catch { checks.Add(new("Database","HEALTH_UNKNOWN","Warning")); }
        try {
            var drive=new DriveInfo(Path.GetPathRoot(Path.GetFullPath(AppBootstrap.AppDataPath))!);
            var low=drive.AvailableFreeSpace<1024L*1024*1024;
            checks.Add(new("Disk",low ? "DISK_LOW":"OK",low ? "Warning":"Info"));
        } catch { checks.Add(new("Disk","HEALTH_UNKNOWN","Warning")); }
        try {
            var business=PortalSyncSettingsStore.FindLicensedBusiness(settings,LicensedBusinessService.Load());
            var last=business is null ? null : DatabaseCloudBackupService.LastSuccessfulBackup(business);
            var recent=last.HasValue && now-last.Value < TimeSpan.FromDays(2);
            checks.Add(new("Backup",recent ? "OK":"BACKUP_STALE",recent ? "Info":"Warning"));
        } catch { checks.Add(new("Backup","HEALTH_UNKNOWN","Warning")); }
        foreach(var kind in Enum.GetValues<PortalSyncReportKind>().Where(settings.IsEnabled)) {
            var okay=await CheckHealthTaskAsync(settings.Id,kind,ct);
            checks.Add(new("Scheduler",okay ? "OK":"TASK_UNAVAILABLE",okay ? "Info":"Warning"));
        }
        ct.ThrowIfCancellationRequested();
        ClientHealthJournal.Save(directory,new(id,settings.StoreGuid,AppUpdateStartupService.CurrentVersion,now,"weekly",checks));
    }

    private static async Task<bool> CheckHealthTaskAsync(Guid configuration, PortalSyncReportKind kind, CancellationToken ct) {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(5));
        using var process=new Process { StartInfo=new ProcessStartInfo {
            FileName=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"schtasks.exe"),
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true
        }};
        foreach(var value in new[]{"/Query","/TN",ScheduledTaskName(configuration,kind),"/XML"}) process.StartInfo.ArgumentList.Add(value);
        var started=false;
        try {
            process.Start(); started=true;
            var output=process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error=process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token); await error;
            if(process.ExitCode!=0) return false;
            var document=XDocument.Parse(await output);
            var taskSettings=document.Root?.Elements().FirstOrDefault(x=>x.Name.LocalName=="Settings");
            if (string.Equals(taskSettings?.Elements().FirstOrDefault(x=>x.Name.LocalName=="Enabled")?.Value,"false",StringComparison.OrdinalIgnoreCase)) return false;
            var command=document.Descendants().FirstOrDefault(x=>x.Name.LocalName=="Command")?.Value.Trim('"');
            if(string.IsNullOrWhiteSpace(command) || !File.Exists(command)) return false;
            var version=FileVersionInfo.GetVersionInfo(command).FileVersion;
            return Version.TryParse(version,out var taskVersion) && taskVersion >= typeof(PortalSyncService).Assembly.GetName().Version;
        } catch { return false; }
        finally { if(started && !process.HasExited) process.Kill(entireProcessTree:true); }
    }
}
