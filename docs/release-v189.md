# HISAB KITAB 1.0.189 — monitoring pilot

Adds store- and device-bound diagnostic journals for Z-report, Cash & Sales Summary and pending-drop outcomes, plus weekly read-only health checks. Reports use the existing signed license and device key to reach CENTRIQ. No cash amounts, invoice contents, portal credentials, arbitrary error text or database files are included. This does not change import, financial or month-close behavior, and POS setup remains developer-only.

The weekly check runs when the application or scheduled sync is available. Powered-off PCs report when they next run. Central reports are retained for 90 days, with a bounded local queue. No new paid service or automatic AI call is added.

CENTRIQ API deployment 4e074fd is live. The developer-PC pilot verified its signed license, matched its configured store, submitted a weekly health report and retrieved it with Owner access. Two identical signed retries returned success while the API retained one report. Automated isolation tests cover two customers, overlapping store labels, multiple stores and PCs, unlicensed stores and tampering. A live multi-store client pilot remains required before marking this release latest.

Validation before packaging: WinForms Release build; Sync 91, Data 21, PortalSettings 27 and PosImport 80 tests passed. Six pre-existing SQL Server fixture tests were skipped. No production accounting database writes were performed by the health pilot. This release is not yet published to all users.
