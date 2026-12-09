# CENTRIQ client health collector

This collector is prepared for a coordinated CENTRIQ/HISAB KITAB release. Do not publish it as active central monitoring until the CENTRIQ health endpoint and license-entitlement mappings have been verified in production.

- Records sanitized Z-report, Cash & Sales Summary and pending-drop outcomes in separate local store/database journals. Only reviewed error codes, time, version and an optional numeric batch are uploaded. Raw error messages and financial data are excluded.
- Checks the exact business/store/database mapping against the current signed license. Background tasks never use the store currently selected in the UI to choose the diagnostic destination.
- Reuses device-key signing with the captured store. The server must also validate licensed-store membership and resolve the customer from the signed license; it must not trust customer identity supplied in diagnostic text.
- Performs a read-only check once per UTC week when the application recovery timer or scheduled POS sync runs. It reads sync freshness, pending drops, database connectivity, backup recency, disk space and scheduler definitions. It does not call schema repair, import, restore or financial-update routines.
- Off PCs check on the next available run. A successful Cash & Sales Summary run is reported separately from a failed Z-report run. Health uploads do not change sync results or license status.
- Keeps at most 500 records / 30 days per active journal. Failed network/authentication attempts remain queued. Invalid/conflicting payloads are marked locally so later reports can proceed.
- No remote repair commands or automatic AI calls are added. Existing developer-only POS setup authorization remains in place.

CENTRIQ's matching implementation and deployment instructions are in `docs/client-health-monitoring.md` in the `centriq-control-hub` repository. Deploy its additive diagnostic-table migration and API before the client rollout. Run a signed pilot upload for two licensed stores before broad release. The HISAB KITAB release number has deliberately not been changed by this preparatory commit.
