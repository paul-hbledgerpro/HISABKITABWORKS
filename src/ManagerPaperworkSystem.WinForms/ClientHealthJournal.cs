using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ManagerPaperworkSystem.WinForms;

internal sealed record ClientHealthCheck(string Feature, string Code, string Severity, string? Batch = null);
internal sealed record ClientHealthReport(Guid Id, string StoreGuid, string AppVersion,
    DateTimeOffset ObservedAtUtc, string Kind, IReadOnlyList<ClientHealthCheck> Checks);

internal static class ClientHealthJournal
{
    public static string? Batch(string message) {
        var match = Regex.Match(message, @"\bbatch\s+([0-9]{1,18})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(100));
        return match.Success ? match.Groups[1].Value : null;
    }
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static string ScopeDirectory(string root, string storeGuid, string databaseName) =>
        Path.Combine(root, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            storeGuid + "\n" + databaseName))));

    public static string Classify(string message) {
        if (message.Contains("different batch", StringComparison.OrdinalIgnoreCase)) return "VIEWER_BATCH_MISMATCH";
        if (message.Contains("Store verification", StringComparison.OrdinalIgnoreCase)) return "STORE_MISMATCH";
        if (message.Contains("browser is already", StringComparison.OrdinalIgnoreCase)) return "BROWSER_BUSY";
        if (message.Contains("login", StringComparison.OrdinalIgnoreCase) || message.Contains("security check", StringComparison.OrdinalIgnoreCase)) return "PORTAL_LOGIN";
        if (message.Contains("PDF", StringComparison.OrdinalIgnoreCase) || message.Contains("rendered report", StringComparison.OrdinalIgnoreCase)) return "REPORT_PARSE";
        return "SYNC_FAILED";
    }

    public static Guid WeeklyId(string scope, DateTimeOffset now) {
        var monday = now.UtcDateTime.Date.AddDays(-((int)now.UtcDateTime.DayOfWeek + 6) % 7);
        return new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{scope}|{monday:yyyy-MM-dd}")).AsSpan(0,16));
    }

    public static bool Contains(string directory, Guid id) => File.Exists(Path.Combine(directory, id.ToString("N") + ".json"));

    public static void Save(string directory, ClientHealthReport report) {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, report.Id.ToString("N") + ".json");
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(report, Json));
            try { File.Move(temporary, path, false); }
            catch (IOException) when (File.Exists(path)) { }
        } finally { if (File.Exists(temporary)) File.Delete(temporary); }
        // Only generated files in this store's journal are eligible for retention.
        var files = new DirectoryInfo(directory).GetFiles("*.json").OrderByDescending(x => x.LastWriteTimeUtc).ToArray();
        foreach (var file in files.Where((file,index) => index >= 500 || file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-30))) {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name), "N", out _)) continue;
            file.Delete();
            var sent = file.FullName + ".sent"; if (File.Exists(sent)) File.Delete(sent);
            var rejected = file.FullName + ".rejected"; if (File.Exists(rejected)) File.Delete(rejected);
        }
    }

    public static IEnumerable<(string Path, byte[] Bytes, ClientHealthReport Report)> Pending(string directory, string storeGuid) {
        if (!Directory.Exists(directory)) yield break;
        foreach (var path in Directory.GetFiles(directory,"*.json").OrderBy(File.GetLastWriteTimeUtc)) {
            if (File.Exists(path+".sent") || File.Exists(path+".rejected") || new FileInfo(path).Length > 24000) continue;
            byte[] bytes; ClientHealthReport? report;
            try { bytes=File.ReadAllBytes(path); report=JsonSerializer.Deserialize<ClientHealthReport>(bytes,Json); }
            catch (Exception e) when (e is IOException or JsonException) { continue; }
            if (report is null || report.StoreGuid != storeGuid || Path.GetFileNameWithoutExtension(path) != report.Id.ToString("N")) continue;
            yield return (path,bytes,report);
        }
    }
}
