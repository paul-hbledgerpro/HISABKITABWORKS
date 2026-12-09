namespace ManagerPaperworkSystem.WinForms;

internal static class PortalReportViewerPolicy
{
    // A viewer URL is a routing hint, never proof of the report's contents.
    // Some portal viewers carry their parameters outside the query string.
    // In that case the existing PDF/rendered batch, date and store checks
    // must still pass before any accounting data is imported.
    public static void Validate(string reportUrl, string portalUrl, string expectedBatch)
    {
        if (!Uri.TryCreate(reportUrl, UriKind.Absolute, out var viewer) ||
            !Uri.TryCreate(portalUrl, UriKind.Absolute, out var portal) ||
            !string.Equals(viewer.Scheme, portal.Scheme, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(viewer.Authority, portal.Authority, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(viewer.AbsolutePath.TrimEnd('/'), "/Report/ViewReportResult", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("AdventPOS opened an unexpected report viewer. No report was imported.");

        var query = System.Web.HttpUtility.ParseQueryString(viewer.Query);
        var names = query.GetValues("BatchName");
        var ids = query.GetValues("BatchID");
        // BatchName is the displayed batch; BatchID may be an internal key.
        var values = names?.Where(value => !string.IsNullOrWhiteSpace(value)).ToArray();
        if (values is null || values.Length == 0)
            values = ids?.Where(value => !string.IsNullOrWhiteSpace(value)).ToArray();
        if (values is { Length: > 0 } && values.Any(value =>
                !string.Equals(value.Trim(), expectedBatch.Trim(), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(
                $"AdventPOS opened a report viewer explicitly identifying a different batch instead of batch {expectedBatch}. No report was imported.");
    }
}
