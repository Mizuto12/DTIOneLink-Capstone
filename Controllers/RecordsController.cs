using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using DTIOneLink.Models;
using DTIOneLink.Security;
using DTIOneLink.Services;
using System.Collections.Generic;
using System.Data;

namespace DTIOneLink.Controllers
{
    public class RecordsController : Controller
    {
        private readonly string _connectionString;

        // Standard choices mirror the dropdowns on Views/Records/Index.cshtml.
        // Each dropdown also has "Other / Specify", so any non-empty typed
        // value is accepted too; a typed value that matches a standard choice
        // is stored in that choice's exact spelling so filters stay reliable.
        private static readonly string[] Media = { "Hard Copy", "Electronic", "Hard Copy/Electronic" };
        private static readonly string[] FilingSystems =
        {
            "Alphabetical/Numerical", "Chronological", "Per Transaction", "Per Activity/Project",
            "Per Batch", "Per Bureau/Office/FG", "Per Location"
        };
        private static readonly string[] AccessLevels = { "Confidential", "Public Record", "Exclusive", "DTI Only" };

        // What the browser sends for "Other / Specify" if the typed box was
        // somehow skipped — never a real value.
        private static readonly string[] OtherPlaceholders = { "__other__", "Other / Specify", "Other/Specify" };

        // Filter value meaning "anything not in the standard list" (typed
        // values and pre-existing records such as Physical/Digital).
        private const string OtherFilter = "other";

        private const int MaxChoiceLength = 50;
        private const int MaxSearchLength = 100;

        // Upper bounds for the typed text fields. The real column sizes may be
        // smaller; SQL Server's truncation error is caught in Save as well.
        private const int MaxCodeLength = 100;
        private const int MaxTitleLength = 500;
        private const int MaxLocationLength = 255;
        private const int MaxPeriodCoveredLength = 100;
        // Match RecordDispositionEvents.AuthorityReference/Notes column sizes.
        private const int MaxAuthorityReferenceLength = 200;
        private const int MaxDisposalNotesLength = 1000;

        private const string GenericSaveError = "Unable to save the record. Please contact the administrator.";
        private const string GenericLoadError = "Unable to load records. Please contact the administrator.";

        // ── Optional system columns ──────────────────────────────────
        // Migration 20260925000000_AddRecordSystemFields adds these. Until it
        // is applied, Save/GetAll must work with the original columns only —
        // writing to missing columns is what made Save fail with SQL error
        // 207 ("Invalid column name"). Once present they're used
        // automatically; a "missing" result is re-checked every few minutes
        // so applying the migration doesn't need an app restart.
        private static readonly string[] SystemColumns =
            { "CreatedByUserId", "OwningDepartment", "RecordStatus", "RecordDate", "RetentionDueDate" };
        private static readonly TimeSpan SchemaRecheckInterval = TimeSpan.FromMinutes(5);
        private static readonly object SchemaLock = new();
        private static bool _hasSystemColumns;
        // Records.MasterlistId, from migration 20260926000000_AddRecordMasterlists.
        // Without it the working table shows every record and Save Masterlist
        // is refused.
        private const string MasterlistColumn = "MasterlistId";
        private static bool _hasMasterlistColumn;
        // Records.ApprovedByUserId/ApprovedAt, from migration
        // 20261019000000_AddRecordApproval. Without them Approve is refused,
        // same tolerant pattern as the other optional columns above.
        private static readonly string[] ApprovalColumns = { "ApprovedByUserId", "ApprovedAt" };
        private static bool _hasApprovalColumns;
        private static DateTime _approvalSchemaCheckedAtUtc = DateTime.MinValue;
        private static DateTime _schemaCheckedAtUtc = DateTime.MinValue;

        // Stand-in for "Records r" when the system columns don't exist yet:
        // exposes the same column names as NULLs, so the visibility clause
        // and filters below run unchanged and treat every row as a record
        // logged before departments were tracked.
        private const string LegacyRecordsSource = @"(
    SELECT RecordId, Code, Title, Medium, Location, PeriodCovered,
           FilingSystem, AccessControl, RetentionPeriod,
           CAST(NULL AS int)           AS CreatedByUserId,
           CAST(NULL AS nvarchar(50))  AS OwningDepartment,
           CAST(N'Retention' AS nvarchar(20)) AS RecordStatus,
           CAST(NULL AS date)          AS RecordDate,
           CAST(NULL AS date)          AS RetentionDueDate
    FROM Records) r";

        private readonly ILogger<RecordsController> _logger;
        private readonly NotificationService _notifications;

        public RecordsController(IConfiguration configuration, ILogger<RecordsController> logger, NotificationService notifications)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection")
                ?? throw new InvalidOperationException("Connection string 'DefaultConnection' is not configured.");
            _logger = logger;
            _notifications = notifications;
        }

        private bool HasSystemColumns(SqlConnection openConnection)
        {
            lock (SchemaLock)
            {
                if ((_hasSystemColumns && _hasMasterlistColumn) || DateTime.UtcNow - _schemaCheckedAtUtc < SchemaRecheckInterval)
                {
                    return _hasSystemColumns;
                }
            }

            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var cmd = new SqlCommand(
                "SELECT name FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.Records')", openConnection))
            using (var reader = cmd.ExecuteReader())
            {
                while (reader.Read())
                {
                    found.Add(reader.GetString(0));
                }
            }

            var hasAll = SystemColumns.All(found.Contains);
            if (!hasAll)
            {
                _logger.LogWarning(
                    "Records system columns are missing ({Missing}); saving and listing with the original columns only. " +
                    "Apply migration 20260925000000_AddRecordSystemFields to enable them.",
                    string.Join(", ", SystemColumns.Where(c => !found.Contains(c))));
            }

            var hasMasterlist = hasAll && found.Contains(MasterlistColumn);
            if (hasAll && !hasMasterlist)
            {
                _logger.LogWarning(
                    "Records.MasterlistId is missing; Save Masterlist is disabled. " +
                    "Apply migration 20260926000000_AddRecordMasterlists to enable it.");
            }

            lock (SchemaLock)
            {
                _hasSystemColumns = hasAll;
                _hasMasterlistColumn = hasMasterlist;
                _schemaCheckedAtUtc = DateTime.UtcNow;
            }
            return hasAll;
        }

        private bool HasMasterlists(SqlConnection openConnection)
        {
            HasSystemColumns(openConnection); // refreshes both flags when due
            lock (SchemaLock)
            {
                return _hasMasterlistColumn;
            }
        }

        private bool HasApprovalColumns(SqlConnection openConnection)
        {
            lock (SchemaLock)
            {
                if (_hasApprovalColumns || DateTime.UtcNow - _approvalSchemaCheckedAtUtc < SchemaRecheckInterval)
                {
                    return _hasApprovalColumns;
                }
            }

            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var cmd = new SqlCommand(
                "SELECT name FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.Records')", openConnection))
            using (var reader = cmd.ExecuteReader())
            {
                while (reader.Read())
                {
                    found.Add(reader.GetString(0));
                }
            }

            var hasAll = ApprovalColumns.All(found.Contains);
            if (!hasAll)
            {
                _logger.LogWarning(
                    "Records approval columns are missing ({Missing}); Approve is disabled. " +
                    "Apply migration 20261019000000_AddRecordApproval to enable it.",
                    string.Join(", ", ApprovalColumns.Where(c => !found.Contains(c))));
            }

            lock (SchemaLock)
            {
                _hasApprovalColumns = hasAll;
                _approvalSchemaCheckedAtUtc = DateTime.UtcNow;
            }
            return hasAll;
        }

        // Validates one required free-text field. Returns an error message,
        // or null when the value is acceptable.
        private static string? CheckText(string value, string label, int maxLength)
        {
            if (value.Length == 0) return $"Please fill in {label}.";
            if (value.Length > maxLength) return $"{label} is too long (maximum {maxLength} characters).";
            if (value.Any(char.IsControl)) return $"{label} contains characters that aren't allowed.";
            return null;
        }

        private static readonly System.Text.RegularExpressions.Regex PeriodCoveredPattern =
            new(@"^(\d{4}-\d{2}-\d{2}) to (\d{4}-\d{2}-\d{2})$", System.Text.RegularExpressions.RegexOptions.Compiled);

        // The date pickers' own JS already blocks "to" before "from" on
        // submit, but that's client-only — a direct POST (or a crafted
        // re-import) can still carry an inverted range. Only re-checks the
        // two-date "yyyy-MM-dd to yyyy-MM-dd" shape the pickers actually
        // produce; older free-text values in this field are left alone.
        private static string? CheckPeriodCoveredOrder(string periodCovered)
        {
            var match = PeriodCoveredPattern.Match(periodCovered);
            if (!match.Success) return null;
            if (!DateTime.TryParse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var from)
                || !DateTime.TryParse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var to))
            {
                return "Period Covered has an invalid date.";
            }
            return to < from ? "Period Covered's end date must be on or after its start date." : null;
        }

        // Blank is allowed (both fields are optional); only checks length
        // and control characters, same as CheckText — never validates
        // content/format, per the no-compliance-claim note above.
        private static string? CheckOptionalText(string? value, string label, int maxLength)
        {
            var trimmed = value?.Trim() ?? "";
            if (trimmed.Length == 0) return null;
            if (trimmed.Length > maxLength) return $"{label} is too long (maximum {maxLength} characters).";
            if (trimmed.Any(char.IsControl)) return $"{label} contains characters that aren't allowed.";
            return null;
        }

        // Who is asking, resolved from the server-side session only — never
        // from anything the browser sends. CanManage (Admin, the records
        // officer) handles disposal validation; CanApprove (SuperAdmin, the
        // PD) handles sign-off — deliberately separate permissions/roles.
        private sealed record RecordsUser(int UserId, string? Department, bool CanManage, bool CanApprove);

        // Roles allowed to open, list, and add records. The single rule used by
        // Index, GetAll, and Save. Which rows a user can SEE is decided
        // separately by VisibilityClause (RecordScope).
        private static readonly string[] RecordsRoles = { "SuperAdmin", "Admin", "Employee" };

        private enum RecordsAccess { Allowed, NotLoggedIn, Forbidden }

        private RecordsAccess CheckAccess(out RecordsUser? user)
        {
            user = null;

            var userId = HttpContext.Session.GetInt32("UserId");
            if (userId == null)
            {
                return RecordsAccess.NotLoggedIn;
            }

            var role = HttpContext.Session.GetString("UserRole");
            if (!RecordsRoles.Any(r => string.Equals(r, role, StringComparison.OrdinalIgnoreCase)))
            {
                return RecordsAccess.Forbidden;
            }

            var department = HttpContext.Session.GetString("UserDepartment");
            user = new RecordsUser(
                userId.Value,
                string.IsNullOrWhiteSpace(department) ? null : department.Trim(),
                RolePermissions.Has(role, Permissions.ManageRecords),
                RolePermissions.Has(role, Permissions.ApproveRecords));
            return RecordsAccess.Allowed;
        }

        // JSON endpoints (GetAll, Save) answer with a status + { message }
        // instead of an HTML redirect, so records.js can show the reason.
        private IActionResult AccessDeniedJson(RecordsAccess access) =>
            access == RecordsAccess.NotLoggedIn
                ? StatusCode(StatusCodes.Status401Unauthorized,
                    new { message = "Your session has expired. Please log in again." })
                : StatusCode(StatusCodes.Status403Forbidden,
                    new { message = "Your account is not allowed to use Records Management." });

        // Row-level visibility, applied in SQL so hidden rows never leave the
        // database. The policy lives in RecordScope (shared with Reports):
        // SuperAdmin office-wide; Admin their division plus their own;
        // everyone else only the records they logged. Every query using this
        // must call AddVisibilityParameters.
        private static string VisibilityClause(RecordsUser user) =>
            RecordScope.VisibilityClause(user.CanApprove, user.CanManage);

        // The records-manager override, limited to the manager's own division.
        private static bool ManagesDivisionOf(RecordsUser user, string? recordDepartment) =>
            RecordScope.ManagesDivisionOf(user.CanManage, user.Department, recordDepartment);

        // Builds "@Prefix0, @Prefix1, ..." for a NOT IN over a standard list.
        private static string AddListParameters(SqlCommand cmd, string prefix, string[] values)
        {
            var names = new List<string>();
            for (var i = 0; i < values.Length; i++)
            {
                var name = $"@{prefix}{i}";
                cmd.Parameters.Add(name, SqlDbType.NVarChar, MaxChoiceLength).Value = values[i];
                names.Add(name);
            }
            return string.Join(", ", names);
        }

        // Validates one dropdown's final value (standard or typed). Returns
        // the value to store, or null if it isn't a real value.
        private static string? NormalizeChoice(string? value, string[] standard)
        {
            var trimmed = value?.Trim();
            if (string.IsNullOrEmpty(trimmed)
                || trimmed.Length > MaxChoiceLength
                || trimmed.Any(char.IsControl)
                || OtherPlaceholders.Any(p => string.Equals(p, trimmed, StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            return MatchAllowed(trimmed, standard) ?? trimmed;
        }

        private static void AddVisibilityParameters(SqlCommand cmd, RecordsUser user)
        {
            cmd.Parameters.Add("@UserId", SqlDbType.Int).Value = user.UserId;
            cmd.Parameters.Add("@Department", SqlDbType.NVarChar, 100).Value = (object?)user.Department ?? DBNull.Value;
        }

        // Records dates are calendar dates in the office's time zone.
        private static DateTime PhilippineToday() => TimeZoneHelper.ToPhilippineTime(DateTime.UtcNow).Date;

        // Treat user search text literally inside LIKE.
        private static string EscapeLike(string value) =>
            value.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]");

        private static string? MatchAllowed(string? value, string[] allowed) =>
            allowed.FirstOrDefault(a => string.Equals(a, value?.Trim(), StringComparison.OrdinalIgnoreCase));

        // Reminder colour for a row, as DTI asked: yellow ("due-soon") when the
        // retention period ends within the same window as the disposal
        // notification, red ("ended") once it has ended. Null otherwise —
        // including records with no computable due date. Reminder only; the
        // system never disposes of anything.
        private static string? RetentionState(RecordRow row)
        {
            // The same states the dashboards count (RecordOverviewCounts): the
            // hourly job's move from Retention to Disposal must not remove the
            // highlight while no disposal request has been filed.
            if (row.RetentionDueDate == null ||
                !RecordOverviewCounts.NotYetRequestedStatuses.Contains(row.RecordStatus, StringComparer.OrdinalIgnoreCase))
            {
                return null;
            }

            var today = PhilippineToday();
            var due = row.RetentionDueDate.Value.Date;
            if (due <= today)
            {
                return "ended";
            }
            return due <= today.AddMonths(RecordRetentionReminder.ReminderMonths) ? "due-soon" : null;
        }

        // Who may Edit/Delete a given row: its own creator. Allowed even once
        // a record is saved into a Masterlist — a saved Masterlist's own
        // Excel file is a frozen snapshot from when it was generated, so
        // correcting the live record afterward doesn't rewrite history, it
        // just means a re-download would differ from what was already
        // handed out.
        private static bool CanEditRow(RecordRow row, RecordsUser user) =>
            RecordAttachmentAccess.CanManage(row.CreatedByUserId, user.UserId, ManagesDivisionOf(user, row.OwningDepartment));

        // Disposal is the record owner's call, or the records manager's
        // (Admin, ManageRecords) — additive (OPD, 2026-10-23), not
        // exclusive; see SetDisposalStatus and RecordAttachmentAccess's
        // own comment.
        private static bool CanDisposeRow(RecordRow row, RecordsUser user) =>
            RecordAttachmentAccess.CanManage(row.CreatedByUserId, user.UserId, ManagesDivisionOf(user, row.OwningDepartment));

        private static object ToClientRow(RecordRow row, RecordsUser user)
        {
            return new
            {
                row.RecordId, row.Code, row.Title, row.Medium, row.Location,
                row.PeriodCovered, row.FilingSystem, row.AccessControl, row.RetentionPeriod,
                row.RecordStatus,
                row.OwningDepartment,
                RecordDate = row.RecordDate?.ToString("yyyy-MM-dd"),
                RetentionDueDate = row.RetentionDueDate?.ToString("yyyy-MM-dd"),
                RetentionState = RetentionState(row),
                row.AttachmentCount,
                ApprovedByName = row.ApprovedByName,
                ApprovedAt = row.ApprovedAt?.ToString("yyyy-MM-dd"),
                CanEdit = CanEditRow(row, user),
                CanDispose = CanDisposeRow(row, user)
            };
        }

        private sealed class RecordRow
        {
            public int RecordId { get; init; }
            public string Code { get; init; } = "";
            public string Title { get; init; } = "";
            public string Medium { get; init; } = "";
            public string Location { get; init; } = "";
            public string PeriodCovered { get; init; } = "";
            public string FilingSystem { get; init; } = "";
            public string AccessControl { get; init; } = "";
            public string RetentionPeriod { get; init; } = "";
            public string RecordStatus { get; init; } = "";
            public string? OwningDepartment { get; init; }
            public DateTime? RecordDate { get; init; }
            public DateTime? RetentionDueDate { get; init; }
            public string? ApprovedByName { get; init; }
            public DateTime? ApprovedAt { get; init; }
            public int? CreatedByUserId { get; init; }
            public int? MasterlistId { get; init; }
            public int AttachmentCount { get; init; }
        }

        [HttpGet]
        public IActionResult Index(string? view = null)
        {
            var access = CheckAccess(out var user);
            if (access == RecordsAccess.NotLoggedIn)
            {
                return RedirectToAction("Login", "Account");
            }
            if (access != RecordsAccess.Allowed || user == null)
            {
                return StatusCode(StatusCodes.Status403Forbidden);
            }

            // Only decides which columns/buttons are rendered; GetAll and the
            // action endpoints enforce the same rules on their own.
            ViewBag.CanManageRecords = user.CanManage;
            ViewBag.CanApproveRecords = user.CanApprove;
            ViewBag.WorkspaceView = string.Equals(view, "masterlists", StringComparison.OrdinalIgnoreCase) ? "masterlists" : "records";
            return View();
        }

        // GET: /Records/Overview — a compact summary for all three dashboards.
        //
        // Counts the records this user may see (VisibilityClause) using the
        // definitions in RecordOverviewCounts: total still in the lifecycle,
        // due soon, and needing disposal review ("overdue" in the response).
        // Also how many masterlists this user has saved.
        [HttpGet]
        public IActionResult Overview()
        {
            var access = CheckAccess(out var user);
            if (access != RecordsAccess.Allowed || user == null)
            {
                return AccessDeniedJson(access);
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                conn.Open();
                var source = HasSystemColumns(conn) ? "Records r" : LegacyRecordsSource;
                var today = PhilippineToday();
                int total, dueSoon, overdue;
                using (var cmd = new SqlCommand($@"
SELECT
    SUM(CASE WHEN {RecordOverviewCounts.TotalCondition} THEN 1 ELSE 0 END),
    SUM(CASE WHEN {RecordOverviewCounts.NeedsReviewCondition} THEN 1 ELSE 0 END),
    SUM(CASE WHEN {RecordOverviewCounts.DueSoonCondition} THEN 1 ELSE 0 END)
FROM {source}
WHERE {VisibilityClause(user)}", conn))
                {
                    AddVisibilityParameters(cmd, user);
                    cmd.Parameters.Add("@Today", SqlDbType.Date).Value = today;
                    cmd.Parameters.Add("@SoonLimit", SqlDbType.Date).Value = today.AddMonths(RecordRetentionReminder.ReminderMonths);
                    using var reader = cmd.ExecuteReader();
                    reader.Read();
                    // SUM is NULL when the viewer can see no records at all.
                    total = reader.IsDBNull(0) ? 0 : reader.GetInt32(0);
                    overdue = reader.IsDBNull(1) ? 0 : reader.GetInt32(1);
                    dueSoon = reader.IsDBNull(2) ? 0 : reader.GetInt32(2);
                }

                var savedMasterlists = 0;
                if (HasMasterlists(conn))
                {
                    using var cmd = new SqlCommand(
                        "SELECT COUNT(*) FROM dbo.RecordMasterlists WHERE CreatedByUserId = @UserId", conn);
                    cmd.Parameters.Add("@UserId", SqlDbType.Int).Value = user.UserId;
                    savedMasterlists = (int)cmd.ExecuteScalar();
                }

                return Json(new { total, dueSoon, overdue, savedMasterlists });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load records overview for user {UserId}.", user.UserId);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = GenericLoadError });
            }
        }

        // GET: /Records/GetAll?q=&medium=&access=&retention=&status=
        // Loads the list, filtered on the server. Every filter is optional.
        [HttpGet]
        public IActionResult GetAll(string? q, string? medium, string? access, string? retention, string? status, string? scope = null)
        {
            var accessResult = CheckAccess(out var user);
            if (accessResult != RecordsAccess.Allowed || user == null)
            {
                return AccessDeniedJson(accessResult);
            }

            try
            {
                var allVisible = string.Equals(scope, "all", StringComparison.OrdinalIgnoreCase);
                return Json(LoadRecordRows(user, q, medium, access, retention, status, allVisible)
                    .Select(row => ToClientRow(row, user)));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load records for user {UserId}.", user.UserId);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = GenericLoadError });
            }
        }

        // The four values RecordStatus actually takes — see SetDisposalStatus
        // and its three POST actions (plus RestoreToRetention back to the
        // first one). Kept here, not re-derived from reflection or a config
        // value, since nothing else in the system needs this list to be
        // dynamic.
        private static readonly string[] RecordStatuses = RecordDisposalWorkflow.AllStatuses;

        // The working table (default) or, with allVisible, every record this
        // user may see — the same RecordScope the dashboards and Reports use.
        // recordId narrows it to one record for the details page.
        private List<RecordRow> LoadRecordRows(RecordsUser user, string? q, string? medium, string? access, string? retention,
            string? status = null, bool allVisible = false, int? recordId = null)
        {
            using var conn = new SqlConnection(_connectionString);
            conn.Open();
            var source = HasSystemColumns(conn) ? "Records r" : LegacyRecordsSource;
            var hasApproval = HasApprovalColumns(conn);
            var approvalSelect = hasApproval ? ", au.FullName AS ApprovedByName, r.ApprovedAt" : ", CAST(NULL AS nvarchar(200)) AS ApprovedByName, CAST(NULL AS datetime2) AS ApprovedAt";
            var approvalJoin = hasApproval ? " LEFT JOIN Users au ON au.Id = r.ApprovedByUserId" : "";

            var hasMasterlistColumn = HasMasterlists(conn);
            var masterlistSelect = hasMasterlistColumn ? ", r.MasterlistId" : ", CAST(NULL AS int) AS MasterlistId";

            var sql = new System.Text.StringBuilder(@"
SELECT r.RecordId, r.Code, r.Title, r.Medium, r.Location, r.PeriodCovered,
       r.FilingSystem, r.AccessControl, r.RetentionPeriod,
       r.RecordStatus, r.OwningDepartment, r.RecordDate, r.RetentionDueDate")
                .Append(approvalSelect).Append(", r.CreatedByUserId").Append(masterlistSelect)
                .Append(", (SELECT COUNT(*) FROM RecordAttachments ra WHERE ra.RecordId = r.RecordId) AS AttachmentCount").Append(@"
FROM ").Append(source).Append(approvalJoin).Append(@"
WHERE ").Append(VisibilityClause(user));

            using var cmd = new SqlCommand { Connection = conn };
            AddVisibilityParameters(cmd, user);

            // The working table only holds records not yet saved into a
            // masterlist, plus the records of the masterlist the user has
            // reopened to add to (if any). Saved ones stay in the database
            // (for retention reminders and Reports) and live in their file.
            //
            // The unsaved (MasterlistId IS NULL) half is always scoped to
            // the viewer's own CreatedByUserId, even for a manager/approver
            // who can otherwise see more under VisibilityClause above —
            // an unsaved record is someone's own in-progress draft, and
            // SaveMasterlist only ever saves the clicking user's own rows
            // (see its own WHERE CreatedByUserId = @UserId below), so
            // showing every OTHER user's still-unsaved drafts here too made
            // a manager's own Save look like it silently failed (every
            // other person's drafts stayed visible afterward) — the actual,
            // narrow bug commit fd46666 (2026-10-31) was trying to fix, just
            // fixed by collapsing VisibilityClause instead of scoping this
            // one query. A reopened, already-SAVED masterlist
            // (@OpenMasterlistId) is shared record data, not a personal
            // draft, so it stays under the full VisibilityClause scope.
            if (recordId.HasValue)
            {
                sql.Append(" AND r.RecordId = @OneRecordId");
                cmd.Parameters.Add("@OneRecordId", SqlDbType.Int).Value = recordId.Value;
            }
            else if (!allVisible && HasMasterlists(conn))
            {
                sql.Append(" AND ((r.MasterlistId IS NULL AND r.CreatedByUserId = @UserId) OR r.MasterlistId = @OpenMasterlistId)");
                cmd.Parameters.Add("@OpenMasterlistId", SqlDbType.Int).Value =
                    (object?)HttpContext.Session.GetInt32(OpenMasterlistSessionKey) ?? DBNull.Value;
            }

            var search = q?.Trim();
            if (!string.IsNullOrEmpty(search))
            {
                if (search.Length > MaxSearchLength)
                {
                    search = search[..MaxSearchLength];
                }

                sql.Append(@"
  AND (r.Code LIKE @Search OR r.Title LIKE @Search
       OR r.Location LIKE @Search OR r.PeriodCovered LIKE @Search)");
                cmd.Parameters.Add("@Search", SqlDbType.NVarChar, MaxSearchLength * 3 + 2).Value =
                    "%" + EscapeLike(search) + "%";
            }

            // Unknown filter values are ignored rather than trusted. "other"
            // matches every value outside the standard list.
            var mediumFilter = MatchAllowed(medium, Media);
            if (mediumFilter != null)
            {
                sql.Append(" AND r.Medium = @Medium");
                cmd.Parameters.Add("@Medium", SqlDbType.NVarChar, MaxChoiceLength).Value = mediumFilter;
            }
            else if (string.Equals(medium?.Trim(), OtherFilter, StringComparison.OrdinalIgnoreCase))
            {
                sql.Append($" AND r.Medium NOT IN ({AddListParameters(cmd, "MediumStd", Media)})");
            }

            var accessFilter = MatchAllowed(access, AccessLevels);
            if (accessFilter != null)
            {
                sql.Append(" AND r.AccessControl = @Access");
                cmd.Parameters.Add("@Access", SqlDbType.NVarChar, MaxChoiceLength).Value = accessFilter;
            }
            else if (string.Equals(access?.Trim(), OtherFilter, StringComparison.OrdinalIgnoreCase))
            {
                sql.Append($" AND r.AccessControl NOT IN ({AddListParameters(cmd, "AccessStd", AccessLevels)})");
            }

            // Retention monitoring is a records-manager function; the filter
            // is silently ignored for anyone else.
            if (user.CanManage && !string.IsNullOrWhiteSpace(retention))
            {
                var today = PhilippineToday();
                switch (retention.Trim().ToLowerInvariant())
                {
                    case "overdue":
                        sql.Append(" AND ").Append(RecordOverviewCounts.NeedsReviewCondition);
                        cmd.Parameters.Add("@Today", SqlDbType.Date).Value = today;
                        break;
                    case "due-soon":
                        sql.Append(" AND ").Append(RecordOverviewCounts.DueSoonCondition);
                        cmd.Parameters.Add("@Today", SqlDbType.Date).Value = today;
                        cmd.Parameters.Add("@SoonLimit", SqlDbType.Date).Value = today.AddMonths(RecordRetentionReminder.ReminderMonths);
                        break;
                    case "not-computed":
                        sql.Append(" AND r.RetentionDueDate IS NULL");
                        break;
                }
            }

            // Status (RecordStatus): Retention / Disposal / Disposed /
            // Archived — lets Archived and Disposed records, which have no
            // further actions and would otherwise just sit mixed in among
            // the active ones, actually be found again. Unknown values are
            // ignored, same discipline as medium/access above; only a
            // system without the status columns has nothing to filter on.
            if (HasSystemColumns(conn))
            {
                var statusFilter = MatchAllowed(status, RecordStatuses);
                if (statusFilter != null)
                {
                    sql.Append(" AND r.RecordStatus = @Status");
                    cmd.Parameters.Add("@Status", SqlDbType.NVarChar, 30).Value = statusFilter;
                }
            }

            // Oldest first — the order entries were logged, matching DTI's
            // masterlist (GAS-01, GAS-02, ...). RecordId is the identity, so
            // it follows entry order.
            sql.Append(" ORDER BY r.RecordId ASC");
            cmd.CommandText = sql.ToString();

            var results = new List<RecordRow>();
            using (var reader = cmd.ExecuteReader())
            {
                while (reader.Read())
                {
                    var row = new RecordRow
                    {
                        RecordId = reader.GetInt32(0),
                        Code = reader.GetString(1),
                        Title = reader.GetString(2),
                        Medium = reader.GetString(3),
                        Location = reader.GetString(4),
                        PeriodCovered = reader.GetString(5),
                        FilingSystem = reader.GetString(6),
                        AccessControl = reader.GetString(7),
                        RetentionPeriod = reader.GetString(8),
                        RecordStatus = reader.GetString(9),
                        OwningDepartment = reader.IsDBNull(10) ? null : reader.GetString(10),
                        RecordDate = reader.IsDBNull(11) ? null : reader.GetDateTime(11),
                        RetentionDueDate = reader.IsDBNull(12) ? null : reader.GetDateTime(12),
                        ApprovedByName = reader.IsDBNull(13) ? null : reader.GetString(13),
                        ApprovedAt = reader.IsDBNull(14) ? null : reader.GetDateTime(14),
                        CreatedByUserId = reader.IsDBNull(15) ? null : reader.GetInt32(15),
                        MasterlistId = reader.IsDBNull(16) ? null : reader.GetInt32(16),
                        AttachmentCount = reader.GetInt32(17)
                    };
                    results.Add(row);
                }
            }

            return results;
        }

        // POST: /Records/Save — called by the form's fetch().
        // The browser sends only the eight visible fields; every
        // system-managed field is set here from the session. Every failure
        // returns JSON { message } so the page can show a useful reason.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Save([FromBody] RecordEntry? entry)
        {
            // Same rule as Index and GetAll.
            var access = CheckAccess(out var user);
            if (access != RecordsAccess.Allowed || user == null)
            {
                return AccessDeniedJson(access);
            }

            // Null when the body isn't valid JSON or a field is missing
            // (RecordEntry's properties are all required).
            if (entry == null)
            {
                return BadRequest(new { message = "Please fill in every field." });
            }

            var result = TryInsertRecord(entry, user);
            return result.Status switch
            {
                RecordInsertStatus.Ok => Json(ToClientRow(result.Saved!, user)),
                RecordInsertStatus.Conflict => Conflict(new { message = result.ErrorMessage }),
                RecordInsertStatus.ServerError => StatusCode(StatusCodes.Status500InternalServerError, new { message = result.ErrorMessage }),
                _ => BadRequest(new { message = result.ErrorMessage })
            };
        }

        private enum RecordInsertStatus { Ok, BadRequest, Conflict, ServerError }

        private sealed record RecordInsertResult(RecordInsertStatus Status, RecordRow? Saved, string? ErrorMessage);

        private sealed record ValidatedFields(
            string Code, string Title, string Location, string PeriodCovered, DateTime RetentionDueDate,
            string Medium, string FilingSystem, string AccessControl);

        // Shared by TryInsertRecord and TryUpdateRecord — the same field
        // rules apply whether a record is being logged for the first time or
        // corrected afterward.
        private static (ValidatedFields? Fields, string? Error) ValidateEntry(RecordEntry entry)
        {
            var code = entry.Code?.Trim() ?? "";
            var title = entry.Title?.Trim() ?? "";
            var location = entry.Location?.Trim() ?? "";
            var periodCovered = entry.PeriodCovered?.Trim() ?? "";
            var retentionPeriodRaw = entry.RetentionPeriod?.Trim() ?? "";

            var textError = CheckText(code, "Code", MaxCodeLength)
                ?? CheckText(title, "Title of Record", MaxTitleLength)
                ?? CheckText(location, "Location", MaxLocationLength)
                ?? CheckText(periodCovered, "Period Covered", MaxPeriodCoveredLength)
                ?? CheckPeriodCoveredOrder(periodCovered);
            if (textError != null)
            {
                return (null, textError);
            }

            // The Retention Period field is now a date picker: the browser
            // sends "yyyy-MM-dd". TryParse (not TryParseExact) also accepts
            // whatever date text a re-imported masterlist Excel file carries,
            // since that file's cell holds exactly what was exported here.
            if (!DateTime.TryParse(retentionPeriodRaw, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var retentionDueDate))
            {
                return (null, "Please choose a valid Retention Due Date.");
            }

            // Only the format was checked above — any parseable date, including
            // year 1900 or year 9999, was accepted. Bounded to the same +/-100
            // years RetentionPeriodParser.MaxYears already uses for the legacy
            // "N years" duration grammar, so both paths agree on what counts as
            // a plausible retention span either way.
            var today = PhilippineToday();
            if (retentionDueDate.Date < today.AddYears(-RetentionPeriodParser.MaxYears)
                || retentionDueDate.Date > today.AddYears(RetentionPeriodParser.MaxYears))
            {
                return (null, $"The Retention Due Date must be within {RetentionPeriodParser.MaxYears} years of today.");
            }

            var medium = NormalizeChoice(entry.Medium, Media);
            if (medium == null)
            {
                return (null, "Please choose or type a Medium.");
            }

            var filingSystem = NormalizeChoice(entry.FilingSystem, FilingSystems);
            if (filingSystem == null)
            {
                return (null, "Please choose or type a Filing System.");
            }

            var accessControl = NormalizeChoice(entry.AccessControl, AccessLevels);
            if (accessControl == null)
            {
                return (null, "Please choose or type an Access Control.");
            }

            return (new ValidatedFields(code, title, location, periodCovered, retentionDueDate.Date, medium, filingSystem, accessControl), null);
        }

        // The actual validation-and-insert logic behind Save, extracted so
        // ImportMasterlist can run the exact same rules per row instead of a
        // separate, looser copy. Every status/message here is unchanged from
        // the single-entry Save path that existed before this was extracted.
        private RecordInsertResult TryInsertRecord(RecordEntry entry, RecordsUser user)
        {
            var (validated, validationError) = ValidateEntry(entry);
            if (validated == null)
            {
                return new RecordInsertResult(RecordInsertStatus.BadRequest, null, validationError);
            }
            var (code, title, location, periodCovered, retentionDueDate, medium, filingSystem, accessControl) =
                (validated.Code, validated.Title, validated.Location, validated.PeriodCovered, validated.RetentionDueDate,
                 validated.Medium, validated.FilingSystem, validated.AccessControl);

            var recordDate = PhilippineToday();
            // Stored in the (legacy, still NOT NULL) RetentionPeriod text
            // column so it keeps showing in older code paths that read that
            // column directly (exports, filters, LegacyRecordsSource) — the
            // date itself is now the single source of truth, not a duration.
            var retentionPeriod = retentionDueDate.ToString("yyyy-MM-dd");
            const string recordStatus = "Retention";

            try
            {
                int newId;
                bool savedSystemFields;
                using (var conn = new SqlConnection(_connectionString))
                {
                    conn.Open();
                    savedSystemFields = HasSystemColumns(conn);

                    // Records are visible only to their owner, so a record
                    // saved without CreatedByUserId would be invisible to
                    // everyone. Refuse rather than store an orphan.
                    if (!savedSystemFields)
                    {
                        _logger.LogError(
                            "Refused to save record {Code} for user {UserId}: Records owner column is missing. " +
                            "Apply migration 20260925000000_AddRecordSystemFields.", code, user.UserId);
                        return new RecordInsertResult(RecordInsertStatus.ServerError, null, GenericSaveError);
                    }

                    // Original columns only, unless the system columns exist.
                    var sql = savedSystemFields
                        ? @"INSERT INTO Records
                              (Code, Title, Medium, Location, PeriodCovered, FilingSystem, AccessControl, RetentionPeriod, CreatedAt,
                               CreatedByUserId, OwningDepartment, RecordStatus, RecordDate, RetentionDueDate)
                            OUTPUT INSERTED.RecordId
                            VALUES
                              (@Code, @Title, @Medium, @Location, @PeriodCovered, @FilingSystem, @AccessControl, @RetentionPeriod, SYSUTCDATETIME(),
                               @CreatedByUserId, @OwningDepartment, @RecordStatus, @RecordDate, @RetentionDueDate)"
                        : @"INSERT INTO Records
                              (Code, Title, Medium, Location, PeriodCovered, FilingSystem, AccessControl, RetentionPeriod, CreatedAt)
                            OUTPUT INSERTED.RecordId
                            VALUES
                              (@Code, @Title, @Medium, @Location, @PeriodCovered, @FilingSystem, @AccessControl, @RetentionPeriod, SYSUTCDATETIME())";

                    using var cmd = new SqlCommand(sql, conn);
                    cmd.Parameters.AddWithValue("@Code", code);
                    cmd.Parameters.AddWithValue("@Title", title);
                    cmd.Parameters.AddWithValue("@Medium", medium);
                    cmd.Parameters.AddWithValue("@Location", location);
                    cmd.Parameters.AddWithValue("@PeriodCovered", periodCovered);
                    cmd.Parameters.AddWithValue("@FilingSystem", filingSystem);
                    cmd.Parameters.AddWithValue("@AccessControl", accessControl);
                    cmd.Parameters.AddWithValue("@RetentionPeriod", retentionPeriod);
                    if (savedSystemFields)
                    {
                        cmd.Parameters.Add("@CreatedByUserId", SqlDbType.Int).Value = user.UserId;
                        cmd.Parameters.Add("@OwningDepartment", SqlDbType.NVarChar, 50).Value = (object?)user.Department ?? DBNull.Value;
                        cmd.Parameters.Add("@RecordStatus", SqlDbType.NVarChar, 20).Value = recordStatus;
                        cmd.Parameters.Add("@RecordDate", SqlDbType.Date).Value = recordDate;
                        cmd.Parameters.Add("@RetentionDueDate", SqlDbType.Date).Value = retentionDueDate;
                    }

                    newId = (int)cmd.ExecuteScalar();
                }

                var saved = new RecordRow
                {
                    RecordId = newId,
                    Code = code,
                    Title = title,
                    Medium = medium,
                    Location = location,
                    PeriodCovered = periodCovered,
                    FilingSystem = filingSystem,
                    AccessControl = accessControl,
                    RetentionPeriod = retentionPeriod,
                    RecordStatus = recordStatus,
                    OwningDepartment = savedSystemFields ? user.Department : null,
                    RecordDate = savedSystemFields ? recordDate : null,
                    RetentionDueDate = savedSystemFields ? retentionDueDate : null
                };

                return new RecordInsertResult(RecordInsertStatus.Ok, saved, null);
            }
            catch (SqlException ex) when (ex.Number == 2627 || ex.Number == 2601)
            {
                // Unique constraint violation on Code
                return new RecordInsertResult(RecordInsertStatus.Conflict, null, $"The Code \"{code}\" already exists. Please use a different Code.");
            }
            catch (SqlException ex) when (ex.Number == 8152 || ex.Number == 2628)
            {
                // String or binary data would be truncated
                return new RecordInsertResult(RecordInsertStatus.BadRequest, null, "One of the entries is too long. Please shorten it and try again.");
            }
            catch (SqlException ex) when (ex.Number == 547)
            {
                // CHECK constraint rejected a value. The Records table's
                // CK_Records_Medium / CK_Records_Filing / CK_Records_Access
                // still only allow the old dropdown choices, so the new choices
                // and typed "Other / Specify" values are refused by the
                // database until those constraints are updated.
                _logger.LogError(ex,
                    "Database constraint rejected record {Code} for user {UserId} " +
                    "(Medium={Medium}, FilingSystem={FilingSystem}, AccessControl={AccessControl}).",
                    code, user.UserId, medium, filingSystem, accessControl);
                return new RecordInsertResult(RecordInsertStatus.BadRequest, null,
                    "The database does not accept one of the selected Medium, Filing System, or Access Control values yet. Please contact the administrator.");
            }
            catch (Exception ex)
            {
                // Full details go to the server log only (SqlException messages
                // carry no connection string); the user gets a generic message.
                _logger.LogError(ex, "Failed to save record with Code {Code} for user {UserId}.", code, user.UserId);
                return new RecordInsertResult(RecordInsertStatus.ServerError, null, GenericSaveError);
            }
        }

        // Ownership/state needed to authorize Update/Delete, read fresh from
        // the database rather than trusted from the client. RecordDate comes
        // back too so Update can recompute RetentionDueDate from the record's
        // real logging date, not "today" — editing an old record must not
        // silently shift its due date to be computed as if logged today.
        private (int? CreatedByUserId, DateTime? RecordDate, string RecordStatus, string? OwningDepartment)? LoadRecordState(SqlConnection conn, int recordId)
        {
            var hasSystemColumns = HasSystemColumns(conn);
            var createdByCol = hasSystemColumns ? "CreatedByUserId" : "NULL";
            var recordDateCol = hasSystemColumns ? "RecordDate" : "NULL";
            var statusCol = hasSystemColumns ? "RecordStatus" : "'Retention'";
            var departmentCol = hasSystemColumns ? "OwningDepartment" : "NULL";
            using var cmd = new SqlCommand($"SELECT {createdByCol}, {recordDateCol}, {statusCol}, {departmentCol} FROM Records WHERE RecordId = @Id", conn);
            cmd.Parameters.Add("@Id", SqlDbType.Int).Value = recordId;
            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }
            return (
                reader.IsDBNull(0) ? null : reader.GetInt32(0),
                reader.IsDBNull(1) ? null : reader.GetDateTime(1),
                reader.IsDBNull(2) ? "Retention" : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3)
            );
        }

        // POST: /Records/Update — corrects a record already logged. Allowed
        // only for its own creator, and only while
        // it's still on the working table (not yet saved into a Masterlist —
        // see CanEditRow). Clears any PD approval on a successful edit: an
        // approval recorded against the old content shouldn't silently carry
        // over to the new content.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Update([FromBody] RecordEntry? entry)
        {
            var access = CheckAccess(out var user);
            if (access != RecordsAccess.Allowed || user == null)
            {
                return AccessDeniedJson(access);
            }
            if (entry == null)
            {
                return BadRequest(new { message = "Please fill in every field." });
            }

            var (validated, validationError) = ValidateEntry(entry);
            if (validated == null)
            {
                return BadRequest(new { message = validationError });
            }
            var (code, title, location, periodCovered, retentionDueDate, medium, filingSystem, accessControl) =
                (validated.Code, validated.Title, validated.Location, validated.PeriodCovered, validated.RetentionDueDate,
                 validated.Medium, validated.FilingSystem, validated.AccessControl);
            var retentionPeriod = retentionDueDate.ToString("yyyy-MM-dd");

            try
            {
                using var conn = new SqlConnection(_connectionString);
                conn.Open();

                var state = LoadRecordState(conn, entry.RecordId);
                if (state == null)
                {
                    return NotFound(new { message = "Record not found." });
                }
                var (createdByUserId, _, _, recordDepartment) = state.Value;

                if (!RecordAttachmentAccess.CanManage(createdByUserId, user.UserId, ManagesDivisionOf(user, recordDepartment)))
                {
                    return StatusCode(StatusCodes.Status403Forbidden, new { message = "You can only edit a record you logged yourself, unless you're a records manager." });
                }

                var hasSystemColumns = HasSystemColumns(conn);
                var hasApproval = HasApprovalColumns(conn);

                var setClauses = new List<string>
                {
                    "Code=@Code", "Title=@Title", "Medium=@Medium", "Location=@Location",
                    "PeriodCovered=@PeriodCovered", "FilingSystem=@FilingSystem",
                    "AccessControl=@AccessControl", "RetentionPeriod=@RetentionPeriod"
                };
                if (hasSystemColumns)
                {
                    setClauses.Add("RetentionDueDate=@RetentionDueDate");
                }
                if (hasApproval)
                {
                    setClauses.Add("ApprovedByUserId=NULL");
                    setClauses.Add("ApprovedAt=NULL");
                }

                using var cmd = new SqlCommand($"UPDATE Records SET {string.Join(", ", setClauses)} WHERE RecordId=@RecordId", conn);
                cmd.Parameters.AddWithValue("@Code", code);
                cmd.Parameters.AddWithValue("@Title", title);
                cmd.Parameters.AddWithValue("@Medium", medium);
                cmd.Parameters.AddWithValue("@Location", location);
                cmd.Parameters.AddWithValue("@PeriodCovered", periodCovered);
                cmd.Parameters.AddWithValue("@FilingSystem", filingSystem);
                cmd.Parameters.AddWithValue("@AccessControl", accessControl);
                cmd.Parameters.AddWithValue("@RetentionPeriod", retentionPeriod);
                cmd.Parameters.Add("@RecordId", SqlDbType.Int).Value = entry.RecordId;
                if (hasSystemColumns)
                {
                    cmd.Parameters.Add("@RetentionDueDate", SqlDbType.Date).Value = retentionDueDate;
                }

                var rows = cmd.ExecuteNonQuery();
                if (rows == 0)
                {
                    return NotFound(new { message = "Record not found." });
                }

                return Json(new { ok = true });
            }
            catch (SqlException ex) when (ex.Number == 2627 || ex.Number == 2601)
            {
                return Conflict(new { message = $"The Code \"{code}\" already exists. Please use a different Code." });
            }
            catch (SqlException ex) when (ex.Number == 8152 || ex.Number == 2628)
            {
                return BadRequest(new { message = "One of the entries is too long. Please shorten it and try again." });
            }
            catch (SqlException ex) when (ex.Number == 547)
            {
                _logger.LogError(ex, "Database constraint rejected an update to record {RecordId}.", entry.RecordId);
                return BadRequest(new { message = "The database does not accept one of the selected Medium, Filing System, or Access Control values yet. Please contact the administrator." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to update record {RecordId}.", entry.RecordId);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = GenericSaveError });
            }
        }

        // POST: /Records/Delete/{id} — same ownership rule as Update:
        // creator only. Allowed even once the record is saved
        // into a Masterlist (see CanEditRow).
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Delete(int id)
        {
            var access = CheckAccess(out var user);
            if (access != RecordsAccess.Allowed || user == null)
            {
                return AccessDeniedJson(access);
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                conn.Open();

                var state = LoadRecordState(conn, id);
                if (state == null)
                {
                    return NotFound(new { message = "Record not found." });
                }
                var (createdByUserId, _, _, recordDepartment) = state.Value;

                if (!RecordAttachmentAccess.CanManage(createdByUserId, user.UserId, ManagesDivisionOf(user, recordDepartment)))
                {
                    return StatusCode(StatusCodes.Status403Forbidden, new { message = "You can only delete a record you logged yourself, unless you're a records manager." });
                }

                // RecordAttachments cascades from Records (ON DELETE CASCADE),
                // so the DELETE below removes those rows too — but that
                // happens entirely inside SQL Server and never touches the
                // files on disk. Read their stored names first so there's
                // still something to delete them by afterward; otherwise
                // every attachment on a deleted record is orphaned on disk
                // forever with no DB row left to find it by.
                var attachmentFileNames = new List<string>();
                using (var cmd = new SqlCommand("SELECT StoredFileName FROM RecordAttachments WHERE RecordId = @Id", conn))
                {
                    cmd.Parameters.Add("@Id", SqlDbType.Int).Value = id;
                    using var reader = cmd.ExecuteReader();
                    while (reader.Read())
                    {
                        attachmentFileNames.Add(reader.GetString(0));
                    }
                }

                var holding = LockerFoldersHolding(conn,
                    "a.AttachmentId IN (SELECT Id FROM RecordAttachments WHERE RecordId = @Id)", id);

                using (var cmd = new SqlCommand("DELETE FROM Records WHERE RecordId = @Id", conn))
                {
                    cmd.Parameters.Add("@Id", SqlDbType.Int).Value = id;
                    var rows = cmd.ExecuteNonQuery();
                    if (rows == 0)
                    {
                        return NotFound(new { message = "Record not found." });
                    }
                }

                TouchLockerFolders(conn, holding);

                // Best-effort, same as DeleteAttachment: the DB state is
                // already correct either way, a stray file left behind is
                // wasted disk space, not data loss.
                foreach (var storedFileName in attachmentFileNames)
                {
                    try
                    {
                        var fullPath = Path.Combine(AttachmentStorageRoot, storedFileName);
                        if (System.IO.File.Exists(fullPath))
                        {
                            System.IO.File.Delete(fullPath);
                        }
                    }
                    catch (Exception fileEx)
                    {
                        _logger.LogWarning(fileEx, "Could not delete attachment file {StoredFileName} for deleted record {RecordId}.", storedFileName, id);
                    }
                }

                return Json(new { ok = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete record {RecordId}.", id);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = GenericSaveError });
            }
        }

        // POST: /Records/Approve/{id} — the PD's (SuperAdmin's) sign-off.
        // Does not gate anything else: the record stays fully usable either
        // way, this just records that the PD looked at it, same as the real
        // office process — never a hard block that could strand a record if
        // the PD hasn't clicked it yet.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Approve(int id)
        {
            var access = CheckAccess(out var user);
            if (access != RecordsAccess.Allowed || user == null)
            {
                return AccessDeniedJson(access);
            }
            if (!user.CanApprove)
            {
                return StatusCode(StatusCodes.Status403Forbidden, new { message = "Only the Provincial Director can approve records." });
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                conn.Open();
                if (!HasApprovalColumns(conn))
                {
                    _logger.LogError("Refused to approve record {RecordId}: Records approval columns are missing.", id);
                    return StatusCode(StatusCodes.Status500InternalServerError, new { message = GenericSaveError });
                }

                // Deliberately no CreatedByUserId restriction here — approval
                // is the PD signing off on records other people logged
                // (that's the entire point of the role, restored 2026-11-05
                // after commit fd46666 accidentally scoped this to
                // self-approval only — see VisibilityClause's own comment
                // for the full history). user.CanApprove above is already
                // the complete authorization check for this action; a
                // RecordId-only WHERE here means rows == 0 now genuinely
                // only means "that record doesn't exist", not a disguised
                // 403 — no separate NotFound-vs-Forbidden ambiguity left.
                using var cmd = new SqlCommand(@"
UPDATE Records SET ApprovedByUserId = @ApproverId, ApprovedAt = SYSUTCDATETIME()
WHERE RecordId = @RecordId", conn);
                cmd.Parameters.Add("@ApproverId", SqlDbType.Int).Value = user.UserId;
                cmd.Parameters.Add("@RecordId", SqlDbType.Int).Value = id;
                var rows = cmd.ExecuteNonQuery();
                if (rows == 0)
                {
                    return NotFound(new { message = "Record not found." });
                }
                return Json(new { ok = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to approve record {RecordId} for user {UserId}.", id, user.UserId);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = GenericSaveError });
            }
        }

        // POST: /Records/MarkForDisposal/{id} — a manual early flag into
        // Disposal status. Normally unnecessary: RecordRetentionReminder's
        // background run already promotes a Retention record to Disposal
        // once its due date is within the reminder window, matching the
        // "near or needs disposal" meaning the office gave this status. This
        // stays available for records with no computable due date (event-based
        // retention text), which the background run can never promote on its own.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public Task<IActionResult> MarkForDisposal(int id) => SetDisposalStatus(id, RecordDisposalWorkflow.Disposal);

        // POST: /Records/MarkDisposalRequested/{id} — the office has
        // submitted its own internal request to pursue disposal (the first
        // step of the RA 9470/NAP pipeline, before anything goes to NAP).
        [HttpPost]
        [ValidateAntiForgeryToken]
        public Task<IActionResult> MarkDisposalRequested(int id) => SetDisposalStatus(id, RecordDisposalWorkflow.DisposalRequested);

        // POST: /Records/MarkAwaitingNapAuthority/{id} — the request has
        // actually been sent to the National Archives (NAP) and is now
        // waiting on their decision.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public Task<IActionResult> MarkAwaitingNapAuthority(int id) => SetDisposalStatus(id, RecordDisposalWorkflow.AwaitingNapAuthority);

        // POST: /Records/MarkAuthorizedForDisposal/{id} — NAP has granted
        // disposal authority. authorityReference is an honest paper trail
        // only (decision 4): free text, stored and shown as-is, never
        // validated or required to look like a real NAP reference number —
        // the app makes no compliance claim about its content. Length/
        // control-character safety is still checked, same as every other
        // free-text field in this module.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public Task<IActionResult> MarkAuthorizedForDisposal(int id, string? authorityReference, string? notes)
        {
            var error = CheckOptionalText(authorityReference, "Authority reference", MaxAuthorityReferenceLength)
                ?? CheckOptionalText(notes, "Notes", MaxDisposalNotesLength);
            if (error != null)
            {
                return Task.FromResult<IActionResult>(BadRequest(new { message = error }));
            }
            return SetDisposalStatus(id, RecordDisposalWorkflow.AuthorizedForDisposal, authorityReference, notes);
        }

        // POST: /Records/MarkDisposed/{id} — the records officer's (Admin's)
        // confirmation that a record has actually been physically disposed of.
        // This step stays manual: the system has no way to know disposal truly
        // happened, only that it is due. Now only reachable once NAP has
        // actually authorized it (RecordDisposalWorkflow) — previously this
        // could be called from any status at all.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public Task<IActionResult> MarkDisposed(int id) => SetDisposalStatus(id, RecordDisposalWorkflow.Disposed);

        // POST: /Records/MarkArchived/{id} — the other real outcome once a
        // record's retention period is due, alongside Disposal: under RA
        // 9470/NAP's own vocabulary, a record of permanent value is
        // preserved at the National Archives instead of disposed of. The
        // office's own retention schedule already states, per record
        // series, whether it is temporary (eventually disposed) or
        // permanent (archived) — this is that second outcome, not a
        // synonym for Disposed. No disposal notification fires for it:
        // archiving isn't a disposal action, it's the opposite of one.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public Task<IActionResult> MarkArchived(int id) => SetDisposalStatus(id, RecordDisposalWorkflow.Archived);

        // POST: /Records/RestoreToRetention/{id} — undoes an Archived mark,
        // the one disposal-status transition that gets a way back. Archiving
        // is a records-organization decision (where a permanent-value record
        // lives), not a physical event like Disposed is — a mis-click or a
        // schedule correction shouldn't be a dead end the way actual disposal
        // has to be. Only allowed FROM Archived specifically (enforced by
        // RecordDisposalWorkflow, same as every other transition now):
        // Disposed stays final, since the system has no way to know whether
        // reversing it would be a lie about something that already
        // physically happened.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public Task<IActionResult> RestoreToRetention(int id) => SetDisposalStatus(id, RecordDisposalWorkflow.Retention);

        // Every status change here is now a real gate (RecordDisposalWorkflow),
        // not just a new string: the UPDATE itself is conditioned on the
        // record still being in the exact status this call expects, so two
        // concurrent requests (a double-click, two tabs, two admins) can't
        // both succeed from a status that's only valid to leave once — and a
        // disposition-event row is written atomically with the status change,
        // in the same transaction, so the timeline can never show an event
        // for a status change that didn't actually commit.
        private async Task<IActionResult> SetDisposalStatus(int id, string newStatus, string? authorityReference = null, string? notes = null)
        {
            var access = CheckAccess(out var user);
            if (access != RecordsAccess.Allowed || user == null)
            {
                return AccessDeniedJson(access);
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                conn.Open();
                if (!HasSystemColumns(conn))
                {
                    _logger.LogError("Refused to set record {RecordId} status to {Status}: Records system columns are missing.", id, newStatus);
                    return StatusCode(StatusCodes.Status500InternalServerError, new { message = GenericSaveError });
                }

                // Disposal is the "product owner's" call (Say, OPD, chat on
                // 2026-10-23: the account person who logged the record keeps
                // it and decides when it's due for disposal — not Imran, not
                // the PD, and not records managers generically). Allowed only
                // for the record's own creator, same ownership rule as
                // CanEditRow.
                var state = LoadRecordState(conn, id);
                if (state == null)
                {
                    return NotFound(new { message = "Record not found." });
                }
                var (ownerOfRecord, _, currentStatus, recordDepartment) = state.Value;
                if (!RecordAttachmentAccess.CanManage(ownerOfRecord, user.UserId, ManagesDivisionOf(user, recordDepartment)))
                {
                    return StatusCode(StatusCodes.Status403Forbidden, new { message = "You can only update the disposal status of a record you logged yourself, unless you're a records manager." });
                }

                if (!RecordDisposalWorkflow.CanTransition(currentStatus, newStatus))
                {
                    return StatusCode(StatusCodes.Status409Conflict, new
                    {
                        message = $"This record is currently \"{currentStatus}\" and can't move to \"{newStatus}\" from there. Refresh the page to see its current status."
                    });
                }

                using var tx = conn.BeginTransaction();
                int? ownerUserId = null;
                string? code = null, title = null;
                using (var cmd = new SqlCommand(@"
UPDATE Records SET RecordStatus = @Status
OUTPUT inserted.CreatedByUserId, inserted.Code, inserted.Title
WHERE RecordId = @RecordId AND RecordStatus = @ExpectedStatus", conn, tx))
                {
                    cmd.Parameters.Add("@Status", SqlDbType.NVarChar, 30).Value = newStatus;
                    cmd.Parameters.Add("@RecordId", SqlDbType.Int).Value = id;
                    cmd.Parameters.Add("@ExpectedStatus", SqlDbType.NVarChar, 30).Value = currentStatus;
                    using var reader = cmd.ExecuteReader();
                    if (!reader.Read())
                    {
                        // Someone else (another tab, another admin) changed
                        // this record's status in the instant between our
                        // check above and this write — not a bug, a genuine
                        // race, so no SaveChanges-style exception, just the
                        // same "refresh and try again" conflict.
                        tx.Rollback();
                        return StatusCode(StatusCodes.Status409Conflict, new { message = "This record's status changed since the page loaded — refresh and try again." });
                    }
                    ownerUserId = reader.IsDBNull(0) ? null : reader.GetInt32(0);
                    code = reader.GetString(1);
                    title = reader.GetString(2);
                }

                InsertDispositionEvent(conn, tx, id, newStatus, user.UserId, authorityReference, notes);
                tx.Commit();

                // No owner on a legacy record (logged before CreatedByUserId
                // existed) — nobody to notify, same as the reminder job.
                if (ownerUserId.HasValue)
                {
                    if (newStatus == RecordDisposalWorkflow.Disposal)
                    {
                        await _notifications.NotifyRecordMarkedForDisposalAsync(ownerUserId.Value, id, code!, title!);
                    }
                    else if (newStatus == RecordDisposalWorkflow.Disposed)
                    {
                        await _notifications.NotifyRecordDisposedAsync(ownerUserId.Value, id, code!, title!);
                    }
                }

                return Json(new { ok = true, status = newStatus });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to set record {RecordId} status to {Status} for user {UserId}.", id, newStatus, user.UserId);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = GenericSaveError });
            }
        }

        // One row per disposal-status change, written atomically with the
        // status change itself (same connection/transaction) — this is what
        // makes the timeline trustworthy: it can never show an event for a
        // transition that didn't actually commit, and (per the no-op gate in
        // RecordDisposalWorkflow) never two rows for one double-clicked
        // action, since the second click's transition is no longer legal
        // from the status the first click already moved it to.
        private static void InsertDispositionEvent(SqlConnection conn, SqlTransaction tx, int recordId, string eventType,
            int actorUserId, string? authorityReference, string? notes)
        {
            using var cmd = new SqlCommand(@"
INSERT INTO RecordDispositionEvents (RecordId, EventType, OccurredAt, ActorUserId, AuthorityReference, Notes)
VALUES (@RecordId, @EventType, SYSUTCDATETIME(), @ActorUserId, @AuthorityReference, @Notes)", conn, tx);
            cmd.Parameters.Add("@RecordId", SqlDbType.Int).Value = recordId;
            cmd.Parameters.Add("@EventType", SqlDbType.NVarChar, 30).Value = eventType;
            cmd.Parameters.Add("@ActorUserId", SqlDbType.Int).Value = actorUserId;
            cmd.Parameters.Add("@AuthorityReference", SqlDbType.NVarChar, 200).Value = (object?)NullIfBlank(authorityReference) ?? DBNull.Value;
            cmd.Parameters.Add("@Notes", SqlDbType.NVarChar, 1000).Value = (object?)NullIfBlank(notes) ?? DBNull.Value;
            cmd.ExecuteNonQuery();
        }

        private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        // GET: /Records/Timeline/{id} — every disposition event for one
        // record, in order. Same visibility rule as every other read action
        // (VisibilityClause): no separate, narrower permission for this —
        // anyone who can see the record at all can see its history. An
        // ordinary page (not JSON): there's exactly one way to view this,
        // no fetch-and-render client script needed.
        [HttpGet]
        public IActionResult Timeline(int id)
        {
            var access = CheckAccess(out var user);
            if (access == RecordsAccess.NotLoggedIn)
            {
                return RedirectToAction("Login", "Account");
            }
            if (access != RecordsAccess.Allowed || user == null)
            {
                return StatusCode(StatusCodes.Status403Forbidden);
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                conn.Open();

                // The same visibility rule as the list: a record this user
                // may not see is simply not found.
                var row = LoadRecordRows(user, null, null, null, null, recordId: id).SingleOrDefault();
                if (row == null)
                {
                    return NotFound();
                }

                var model = new RecordTimelineViewModel
                {
                    RecordId = id,
                    Code = row.Code,
                    Title = row.Title,
                    CurrentStatus = row.RecordStatus,
                    Medium = row.Medium,
                    Location = row.Location,
                    PeriodCovered = row.PeriodCovered,
                    FilingSystem = row.FilingSystem,
                    AccessControl = row.AccessControl,
                    RetentionPeriod = row.RetentionPeriod,
                    RetentionDueDate = row.RetentionDueDate,
                    RetentionState = RetentionState(row),
                    OwningDepartment = row.OwningDepartment,
                    ApprovedByName = row.ApprovedByName,
                    ApprovedAt = row.ApprovedAt,
                    CanEdit = CanEditRow(row, user),
                    CanDispose = CanDisposeRow(row, user),
                    CanApprove = user.CanApprove,
                    ClientRow = ToClientRow(row, user),
                };

                using (var cmd = new SqlCommand("SELECT FullName FROM Users WHERE Id = @Id", conn))
                {
                    cmd.Parameters.Add("@Id", SqlDbType.Int).Value = (object?)row.CreatedByUserId ?? DBNull.Value;
                    model.LoggedByName = cmd.ExecuteScalar() as string;
                }

                using (var cmd = new SqlCommand(@"
SELECT a.Id, a.FileName, a.FileSizeBytes, a.UploadedAt, u.FullName
FROM RecordAttachments a
LEFT JOIN Users u ON u.Id = a.UploadedByUserId
WHERE a.RecordId = @Id
ORDER BY a.UploadedAt ASC, a.Id ASC", conn))
                {
                    cmd.Parameters.Add("@Id", SqlDbType.Int).Value = id;
                    using var reader = cmd.ExecuteReader();
                    while (reader.Read())
                    {
                        model.Attachments.Add(new RecordDetailAttachment(
                            reader.GetInt32(0), reader.GetString(1), reader.GetInt64(2), reader.GetDateTime(3),
                            reader.IsDBNull(4) ? null : reader.GetString(4)));
                    }
                }

                using (var cmd = new SqlCommand(@"
SELECT e.EventType, e.OccurredAt, e.AuthorityReference, e.Notes, u.FullName
FROM RecordDispositionEvents e
LEFT JOIN Users u ON u.Id = e.ActorUserId
WHERE e.RecordId = @Id
ORDER BY e.OccurredAt ASC, e.Id ASC", conn))
                {
                    cmd.Parameters.Add("@Id", SqlDbType.Int).Value = id;
                    using var reader = cmd.ExecuteReader();
                    while (reader.Read())
                    {
                        model.Events.Add(new RecordDispositionEventViewModel
                        {
                            EventType = reader.GetString(0),
                            OccurredAt = reader.GetDateTime(1),
                            AuthorityReference = reader.IsDBNull(2) ? null : reader.GetString(2),
                            Notes = reader.IsDBNull(3) ? null : reader.GetString(3),
                            ActorName = reader.IsDBNull(4) ? null : reader.GetString(4),
                        });
                    }
                }

                return View(model);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load the disposition timeline for record {RecordId}.", id);
                return StatusCode(StatusCodes.Status500InternalServerError);
            }
        }

        // ══════════════ Record attachments (decision 7: tied to the
        // record, not the masterlist entry — one reusable attachment per
        // upload, visible anywhere the record shows up, not re-attached
        // per masterlist) ══════════════

        private static string AttachmentStorageRoot =>
            Path.Combine(Directory.GetCurrentDirectory(), "App_Data", "RecordAttachments");

        // POST: /Records/UploadAttachment — same ownership rule as editing
        // the record itself (CanEditRow/RecordAttachmentAccess.CanManage).
        // Reuses ProofFileValidator as-is (extension + magic-byte check) —
        // it's generic to "office documents", nothing Task-specific about it.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UploadAttachment(int recordId, IFormFile? file)
        {
            var access = CheckAccess(out var user);
            if (access != RecordsAccess.Allowed || user == null)
            {
                return AccessDeniedJson(access);
            }

            if (file == null)
            {
                return BadRequest(new { message = "Choose a file to attach." });
            }

            var (isValid, error) = ProofFileValidator.Validate(file);
            if (!isValid)
            {
                return BadRequest(new { message = error });
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                conn.Open();

                var state = LoadRecordState(conn, recordId);
                if (state == null)
                {
                    return NotFound(new { message = "Record not found." });
                }
                var (ownerOfRecord, _, _, recordDepartment) = state.Value;
                if (!RecordAttachmentAccess.CanManage(ownerOfRecord, user.UserId, ManagesDivisionOf(user, recordDepartment)))
                {
                    return StatusCode(StatusCodes.Status403Forbidden, new { message = "You can only attach files to a record you logged yourself, unless you're a records manager." });
                }

                Directory.CreateDirectory(AttachmentStorageRoot);
                var extension = Path.GetExtension(file.FileName);
                var storedFileName = $"{Guid.NewGuid()}{extension}";
                var fullPath = Path.Combine(AttachmentStorageRoot, storedFileName);
                using (var stream = new FileStream(fullPath, FileMode.Create))
                {
                    await file.CopyToAsync(stream);
                }

                int attachmentId;
                try
                {
                    using var cmd = new SqlCommand(@"
INSERT INTO RecordAttachments (RecordId, FileName, StoredFileName, ContentType, FileSizeBytes, UploadedByUserId, UploadedAt)
OUTPUT INSERTED.Id
VALUES (@RecordId, @FileName, @StoredFileName, @ContentType, @FileSizeBytes, @UploadedByUserId, SYSUTCDATETIME())", conn);
                    cmd.Parameters.Add("@RecordId", SqlDbType.Int).Value = recordId;
                    cmd.Parameters.Add("@FileName", SqlDbType.NVarChar, 260).Value = Path.GetFileName(file.FileName);
                    cmd.Parameters.Add("@StoredFileName", SqlDbType.NVarChar, 100).Value = storedFileName;
                    cmd.Parameters.Add("@ContentType", SqlDbType.NVarChar, 100).Value = (object?)file.ContentType ?? DBNull.Value;
                    cmd.Parameters.Add("@FileSizeBytes", SqlDbType.BigInt).Value = file.Length;
                    cmd.Parameters.Add("@UploadedByUserId", SqlDbType.Int).Value = user.UserId;
                    attachmentId = (int)(await cmd.ExecuteScalarAsync())!;
                }
                catch
                {
                    // The DB row is what makes this file reachable at all —
                    // without it the file would just sit here forever, never
                    // listed, never downloadable, never cleaned up. Remove
                    // it rather than leave an orphan, then let the outer
                    // catch log and report the real failure.
                    try { System.IO.File.Delete(fullPath); } catch { /* best-effort */ }
                    throw;
                }

                // The id lets the Digital Locker file the upload into a folder.
                return Json(new { ok = true, id = attachmentId });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to upload an attachment for record {RecordId}.", recordId);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = GenericSaveError });
            }
        }

        // GET: /Records/DownloadAttachment/{id} — same visibility rule as
        // every other read action (VisibilityClause, joined through to the
        // attachment's own record): no separate, narrower permission here.
        [HttpGet]
        public IActionResult DownloadAttachment(int id)
        {
            var access = CheckAccess(out var user);
            if (access != RecordsAccess.Allowed || user == null)
            {
                return StatusCode(StatusCodes.Status403Forbidden);
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                conn.Open();

                string storedFileName, fileName;
                using (var cmd = new SqlCommand($@"
SELECT a.StoredFileName, a.FileName
FROM RecordAttachments a
JOIN Records r ON r.RecordId = a.RecordId
WHERE a.Id = @Id AND ({VisibilityClause(user)})", conn))
                {
                    cmd.Parameters.Add("@Id", SqlDbType.Int).Value = id;
                    AddVisibilityParameters(cmd, user);
                    using var reader = cmd.ExecuteReader();
                    if (!reader.Read())
                    {
                        return NotFound();
                    }
                    storedFileName = reader.GetString(0);
                    fileName = reader.GetString(1);
                }

                var fullPath = Path.Combine(AttachmentStorageRoot, storedFileName);
                if (!System.IO.File.Exists(fullPath))
                {
                    return NotFound();
                }

                var bytes = System.IO.File.ReadAllBytes(fullPath);
                return File(bytes, "application/octet-stream", fileName);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to download attachment {AttachmentId}.", id);
                return StatusCode(StatusCodes.Status500InternalServerError);
            }
        }

        // POST: /Records/DeleteAttachment/{id} — same ownership rule as uploading.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult DeleteAttachment(int id)
        {
            var access = CheckAccess(out var user);
            if (access != RecordsAccess.Allowed || user == null)
            {
                return AccessDeniedJson(access);
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                conn.Open();

                int? createdByUserId;
                string storedFileName;
                string? recordDepartment;
                using (var cmd = new SqlCommand(@"
SELECT r.CreatedByUserId, a.StoredFileName, r.OwningDepartment
FROM RecordAttachments a
JOIN Records r ON r.RecordId = a.RecordId
WHERE a.Id = @Id", conn))
                {
                    cmd.Parameters.Add("@Id", SqlDbType.Int).Value = id;
                    using var reader = cmd.ExecuteReader();
                    if (!reader.Read())
                    {
                        return NotFound(new { message = "Attachment not found." });
                    }
                    createdByUserId = reader.IsDBNull(0) ? null : reader.GetInt32(0);
                    storedFileName = reader.GetString(1);
                    recordDepartment = reader.IsDBNull(2) ? null : reader.GetString(2);
                }

                if (!RecordAttachmentAccess.CanManage(createdByUserId, user.UserId, ManagesDivisionOf(user, recordDepartment)))
                {
                    return StatusCode(StatusCodes.Status403Forbidden, new { message = "You can only remove attachments from a record you logged yourself, unless you're a records manager." });
                }

                var holding = LockerFoldersHolding(conn, "a.AttachmentId = @Id", id);

                using (var cmd = new SqlCommand("DELETE FROM RecordAttachments WHERE Id = @Id", conn))
                {
                    cmd.Parameters.Add("@Id", SqlDbType.Int).Value = id;
                    cmd.ExecuteNonQuery();
                }
                TouchLockerFolders(conn, holding);

                try
                {
                    var fullPath = Path.Combine(AttachmentStorageRoot, storedFileName);
                    if (System.IO.File.Exists(fullPath))
                    {
                        System.IO.File.Delete(fullPath);
                    }
                }
                catch (Exception fileEx)
                {
                    _logger.LogWarning(fileEx, "Could not delete attachment file {StoredFileName} for attachment {AttachmentId}.", storedFileName, id);
                }

                return Json(new { ok = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete attachment {AttachmentId}.", id);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = GenericSaveError });
            }
        }

        // GET: /Records/FileBrowser — every uploaded record document this
        // user can see, reusing VisibilityClause exactly like the main
        // table — no new permission logic. "Digital locker" presentation:
        // each card shows a lock icon when its record's AccessControl is
        // Confidential, unlocked otherwise — a visual cue only, same data,
        // not an additional access gate (none exists for Confidential
        // today beyond VisibilityClause itself). Also loads the viewer's
        // own LockerFolders + LockerFolderAssignments: a personal
        // organizational layer, never a second access-control system.
        [HttpGet]
        public IActionResult FileBrowser()
        {
            var access = CheckAccess(out var user);
            if (access == RecordsAccess.NotLoggedIn)
            {
                return RedirectToAction("Login", "Account");
            }
            if (access != RecordsAccess.Allowed || user == null)
            {
                return StatusCode(StatusCodes.Status403Forbidden);
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                conn.Open();

                var items = new List<RecordAttachmentViewModel>();
                using (var cmd = new SqlCommand($@"
SELECT a.Id, a.FileName, a.FileSizeBytes, a.UploadedAt, u.FullName,
       r.RecordId, r.Code, r.Title, r.AccessControl, lf.Id, lf.Name
FROM RecordAttachments a
JOIN Records r ON r.RecordId = a.RecordId
LEFT JOIN Users u ON u.Id = a.UploadedByUserId
LEFT JOIN LockerFolderAssignments lfa ON lfa.AttachmentId = a.Id AND lfa.UserId = @UserId
LEFT JOIN LockerFolders lf ON lf.Id = lfa.FolderId
WHERE {VisibilityClause(user)}
ORDER BY a.UploadedAt DESC", conn))
                {
                    AddVisibilityParameters(cmd, user);
                    using var reader = cmd.ExecuteReader();
                    while (reader.Read())
                    {
                        items.Add(new RecordAttachmentViewModel
                        {
                            AttachmentId = reader.GetInt32(0),
                            FileName = reader.GetString(1),
                            FileSizeBytes = reader.GetInt64(2),
                            UploadedAt = reader.GetDateTime(3),
                            UploadedByName = reader.IsDBNull(4) ? null : reader.GetString(4),
                            RecordId = reader.GetInt32(5),
                            RecordCode = reader.GetString(6),
                            RecordTitle = reader.GetString(7),
                            AccessControl = reader.GetString(8),
                            FolderId = reader.IsDBNull(9) ? null : reader.GetInt32(9),
                            FolderName = reader.IsDBNull(10) ? null : reader.GetString(10),
                        });
                    }
                }

                var folders = new List<LockerFolderViewModel>();
                using (var cmd = new SqlCommand(@"
SELECT lf.Id, lf.Name, (SELECT COUNT(*) FROM LockerFolderAssignments lfa WHERE lfa.FolderId = lf.Id),
       COALESCE(lf.UpdatedAt, lf.CreatedAt)
FROM LockerFolders lf
WHERE lf.UserId = @UserId
ORDER BY lf.Name", conn))
                {
                    cmd.Parameters.Add("@UserId", SqlDbType.Int).Value = user.UserId;
                    using var reader = cmd.ExecuteReader();
                    while (reader.Read())
                    {
                        folders.Add(new LockerFolderViewModel
                        {
                            Id = reader.GetInt32(0),
                            Name = reader.GetString(1),
                            FileCount = reader.GetInt32(2),
                            ModifiedAt = reader.GetDateTime(3),
                        });
                    }
                }

                // Matches RecordAttachmentAccess.CanManage's real gate on
                // UploadAttachment: SuperAdmin has ApproveRecords only, never
                // ManageRecords, and never reaches it. Admin/Employee can
                // both end up eligible (Admin via ManageRecords, Employee via
                // owning the record itself) — the upload form's own record
                // picker, populated client-side from records the server
                // already told the user they can manage, is the real gate;
                // this flag only controls whether the button renders at all.
                var canUpload = !string.Equals(HttpContext.Session.GetString("UserRole"), "SuperAdmin", StringComparison.OrdinalIgnoreCase);

                return View(new FileBrowserViewModel { Attachments = items, Folders = folders, CanUpload = canUpload });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load the record file browser.");
                return StatusCode(StatusCodes.Status500InternalServerError);
            }
        }

        // GET: /Records/ManageableRecords — every record this user is
        // allowed to attach a file to (RecordAttachmentAccess.CanManage: the
        // record's own creator, or a records manager). Deliberately queries
        // the real Records table directly rather than reusing GetAll/
        // LoadRecords, which scopes its "unsaved MasterlistId IS NULL" half
        // to the viewer's own drafts only — a manager needs to see every
        // record they can manage here, not just their own in-progress ones.
        [HttpGet]
        public IActionResult ManageableRecords()
        {
            var access = CheckAccess(out var user);
            if (access != RecordsAccess.Allowed || user == null)
            {
                return AccessDeniedJson(access);
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                conn.Open();
                var source = HasSystemColumns(conn) ? "Records r" : LegacyRecordsSource;

                var items = new List<object>();
                using var cmd = new SqlCommand($@"
SELECT r.RecordId, r.Code, r.Title
FROM {source}
WHERE ({VisibilityClause(user)}) AND (@CanManage = 1 OR r.CreatedByUserId = @UserId)
ORDER BY r.Code", conn);
                AddVisibilityParameters(cmd, user);
                cmd.Parameters.Add("@CanManage", SqlDbType.Bit).Value = user.CanManage;
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    items.Add(new { recordId = reader.GetInt32(0), code = reader.GetString(1), title = reader.GetString(2) });
                }

                return Json(items);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load manageable records for the Digital Locker upload picker.");
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = GenericLoadError });
            }
        }

        // ── Digital Locker folders (personal, per-user; see AddLockerFolders) ──

        private const int MaxFolderNameLength = 100;

        // A folder's date as the locker lists it, like a file manager:
        // "9/4/2026 4:43 PM", Philippine time.
        public static string FolderDate(DateTime utc) =>
            TimeZoneHelper.ToPhilippineTime(utc).ToString("M/d/yyyy h:mm tt", System.Globalization.CultureInfo.InvariantCulture);

        // Folders (anyone's) holding the matching files. "match" is one of the
        // fixed conditions in this file, never input.
        private List<int> LockerFoldersHolding(SqlConnection conn, string match, int id)
        {
            var folders = new List<int>();
            try
            {
                using var cmd = new SqlCommand("SELECT DISTINCT a.FolderId FROM LockerFolderAssignments a WHERE " + match, conn);
                cmd.Parameters.Add("@Id", SqlDbType.Int).Value = id;
                using var reader = cmd.ExecuteReader();
                while (reader.Read()) folders.Add(reader.GetInt32(0));
            }
            catch (SqlException ex)
            {
                _logger.LogWarning(ex, "Could not list the Digital Locker folders to date.");
            }
            return folders;
        }

        // Marks folders as modified now. A failure only leaves an older date,
        // so it never fails the change that caused it.
        private List<(int Id, DateTime At)> TouchLockerFolders(SqlConnection conn, IEnumerable<int> folderIds)
        {
            var touched = new List<(int, DateTime)>();
            try
            {
                foreach (var folderId in folderIds.Distinct())
                {
                    using var cmd = new SqlCommand("UPDATE LockerFolders SET UpdatedAt = SYSUTCDATETIME() OUTPUT inserted.UpdatedAt WHERE Id = @FolderId", conn);
                    cmd.Parameters.Add("@FolderId", SqlDbType.Int).Value = folderId;
                    if (cmd.ExecuteScalar() is DateTime at) touched.Add((folderId, at));
                }
            }
            catch (SqlException ex)
            {
                _logger.LogWarning(ex, "Could not update a Digital Locker folder's modified date.");
            }
            return touched;
        }

        // POST: /Records/CreateLockerFolder
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult CreateLockerFolder(string name)
        {
            var access = CheckAccess(out var user);
            if (access != RecordsAccess.Allowed || user == null)
            {
                return AccessDeniedJson(access);
            }

            var trimmed = name?.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxFolderNameLength)
            {
                return BadRequest(new { message = $"Folder name must be 1–{MaxFolderNameLength} characters." });
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                conn.Open();

                using (var dupe = new SqlCommand("SELECT 1 FROM LockerFolders WHERE UserId = @UserId AND Name = @Name", conn))
                {
                    dupe.Parameters.Add("@UserId", SqlDbType.Int).Value = user.UserId;
                    dupe.Parameters.Add("@Name", SqlDbType.NVarChar, MaxFolderNameLength).Value = trimmed;
                    if (dupe.ExecuteScalar() != null)
                    {
                        return Conflict(new { message = $"You already have a folder named \"{trimmed}\"." });
                    }
                }

                int newId;
                DateTime createdAt;
                using (var cmd = new SqlCommand(@"
INSERT INTO LockerFolders (UserId, Name)
OUTPUT inserted.Id, inserted.CreatedAt
VALUES (@UserId, @Name)", conn))
                {
                    cmd.Parameters.Add("@UserId", SqlDbType.Int).Value = user.UserId;
                    cmd.Parameters.Add("@Name", SqlDbType.NVarChar, MaxFolderNameLength).Value = trimmed;
                    using var reader = cmd.ExecuteReader();
                    reader.Read();
                    newId = reader.GetInt32(0);
                    createdAt = reader.GetDateTime(1);
                }

                return Json(new { ok = true, id = newId, name = trimmed, modified = FolderDate(createdAt) });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create a Digital Locker folder.");
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = GenericSaveError });
            }
        }

        // POST: /Records/RenameLockerFolder
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult RenameLockerFolder(int id, string name)
        {
            var access = CheckAccess(out var user);
            if (access != RecordsAccess.Allowed || user == null)
            {
                return AccessDeniedJson(access);
            }

            var trimmed = name?.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxFolderNameLength)
            {
                return BadRequest(new { message = $"Folder name must be 1–{MaxFolderNameLength} characters." });
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                conn.Open();

                using (var dupe = new SqlCommand("SELECT 1 FROM LockerFolders WHERE UserId = @UserId AND Name = @Name AND Id <> @Id", conn))
                {
                    dupe.Parameters.Add("@UserId", SqlDbType.Int).Value = user.UserId;
                    dupe.Parameters.Add("@Name", SqlDbType.NVarChar, MaxFolderNameLength).Value = trimmed;
                    dupe.Parameters.Add("@Id", SqlDbType.Int).Value = id;
                    if (dupe.ExecuteScalar() != null)
                    {
                        return Conflict(new { message = $"You already have a folder named \"{trimmed}\"." });
                    }
                }

                DateTime? renamedAt;
                // Saving the same name again is not a change.
                using (var cmd = new SqlCommand(@"
UPDATE LockerFolders
SET UpdatedAt = CASE WHEN Name COLLATE Latin1_General_BIN2 = @Name THEN UpdatedAt ELSE SYSUTCDATETIME() END,
    Name = @Name
OUTPUT COALESCE(inserted.UpdatedAt, inserted.CreatedAt)
WHERE Id = @Id AND UserId = @UserId", conn))
                {
                    cmd.Parameters.Add("@Name", SqlDbType.NVarChar, MaxFolderNameLength).Value = trimmed;
                    cmd.Parameters.Add("@Id", SqlDbType.Int).Value = id;
                    cmd.Parameters.Add("@UserId", SqlDbType.Int).Value = user.UserId;
                    renamedAt = cmd.ExecuteScalar() as DateTime?;
                }
                if (renamedAt == null)
                {
                    return NotFound(new { message = "That folder no longer exists." });
                }

                return Json(new { ok = true, name = trimmed, modified = FolderDate(renamedAt.Value) });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to rename Digital Locker folder {FolderId}.", id);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = GenericSaveError });
            }
        }

        // POST: /Records/DeleteLockerFolder — deletes the folder only;
        // LockerFolderAssignments cascades, so its files become Unfiled, not
        // deleted (the actual RecordAttachments rows and files are untouched).
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult DeleteLockerFolder(int id)
        {
            var access = CheckAccess(out var user);
            if (access != RecordsAccess.Allowed || user == null)
            {
                return AccessDeniedJson(access);
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                conn.Open();

                int rows;
                using (var cmd = new SqlCommand("DELETE FROM LockerFolders WHERE Id = @Id AND UserId = @UserId", conn))
                {
                    cmd.Parameters.Add("@Id", SqlDbType.Int).Value = id;
                    cmd.Parameters.Add("@UserId", SqlDbType.Int).Value = user.UserId;
                    rows = cmd.ExecuteNonQuery();
                }
                if (rows == 0)
                {
                    return NotFound(new { message = "That folder no longer exists." });
                }

                return Json(new { ok = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete Digital Locker folder {FolderId}.", id);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = GenericSaveError });
            }
        }

        // POST: /Records/MoveAttachmentToFolder — folderId null/0 unfiles it.
        // Visibility-gated the same way as everything else here (a user may
        // only file an attachment they can actually see into their own
        // folder) — this is a personal label, not a new attachment permission.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult MoveAttachmentToFolder(int attachmentId, int? folderId)
        {
            var access = CheckAccess(out var user);
            if (access != RecordsAccess.Allowed || user == null)
            {
                return AccessDeniedJson(access);
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                conn.Open();

                using (var visCheck = new SqlCommand($@"
SELECT 1 FROM RecordAttachments a JOIN Records r ON r.RecordId = a.RecordId
WHERE a.Id = @AttachmentId AND ({VisibilityClause(user)})", conn))
                {
                    visCheck.Parameters.Add("@AttachmentId", SqlDbType.Int).Value = attachmentId;
                    AddVisibilityParameters(visCheck, user);
                    if (visCheck.ExecuteScalar() == null)
                    {
                        return NotFound(new { message = "That file is not available to you." });
                    }
                }

                if (folderId is int fid)
                {
                    using var ownCheck = new SqlCommand("SELECT 1 FROM LockerFolders WHERE Id = @FolderId AND UserId = @UserId", conn);
                    ownCheck.Parameters.Add("@FolderId", SqlDbType.Int).Value = fid;
                    ownCheck.Parameters.Add("@UserId", SqlDbType.Int).Value = user.UserId;
                    if (ownCheck.ExecuteScalar() == null)
                    {
                        return NotFound(new { message = "That folder no longer exists." });
                    }
                }

                int? previous;
                using (var cmd = new SqlCommand("SELECT FolderId FROM LockerFolderAssignments WHERE AttachmentId = @AttachmentId AND UserId = @UserId", conn))
                {
                    cmd.Parameters.Add("@AttachmentId", SqlDbType.Int).Value = attachmentId;
                    cmd.Parameters.Add("@UserId", SqlDbType.Int).Value = user.UserId;
                    previous = cmd.ExecuteScalar() as int?;
                }
                if (previous == folderId)
                {
                    return Json(new { ok = true, touched = Array.Empty<object>() });
                }

                using (var del = new SqlCommand("DELETE FROM LockerFolderAssignments WHERE AttachmentId = @AttachmentId AND UserId = @UserId", conn))
                {
                    del.Parameters.Add("@AttachmentId", SqlDbType.Int).Value = attachmentId;
                    del.Parameters.Add("@UserId", SqlDbType.Int).Value = user.UserId;
                    del.ExecuteNonQuery();
                }

                if (folderId.HasValue)
                {
                    using var ins = new SqlCommand(@"
INSERT INTO LockerFolderAssignments (UserId, AttachmentId, FolderId) VALUES (@UserId, @AttachmentId, @FolderId)", conn);
                    ins.Parameters.Add("@UserId", SqlDbType.Int).Value = user.UserId;
                    ins.Parameters.Add("@AttachmentId", SqlDbType.Int).Value = attachmentId;
                    ins.Parameters.Add("@FolderId", SqlDbType.Int).Value = folderId.Value;
                    ins.ExecuteNonQuery();
                }

                var touched = TouchLockerFolders(conn, new[] { previous, folderId }.OfType<int>());
                return Json(new { ok = true, touched = touched.Select(f => new { id = f.Id, modified = FolderDate(f.At) }) });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to move attachment {AttachmentId} to a folder.", attachmentId);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = GenericSaveError });
            }
        }

        // ── Masterlist import ───────────────────────────────────────────
        // POST: /Records/ImportMasterlist — reads an uploaded .xlsx built in
        // the exact layout RecordMasterlistExcel produces (title block, a
        // header row with CODE/TITLE OF RECORD/.../RETENTION PERIOD, data
        // rows, then a Prepared/Reviewed/Noted-by block) and inserts each
        // data row through the same TryInsertRecord path Save uses — so a
        // row that would be rejected by hand is rejected the same way here.
        private const long MaxImportFileBytes = 10 * 1024 * 1024; // 10 MB, same figure already used for proof uploads
        private const int MaxHeaderScanRows = 20;
        // A malformed or foreign Excel file (missing the "Prepared by:"
        // marker this loop stops on) could otherwise run unbounded, opening
        // one new SqlConnection per row (TryInsertRecord's own pattern)
        // indefinitely. Comfortably above any real masterlist this office
        // produces.
        private const int MaxImportRows = 2000;
        private static readonly string[] ExpectedHeaders =
        {
            "CODE", "TITLE OF RECORD", "MEDIUM", "LOCATION", "PERIOD COVERED",
            "FILING SYSTEM", "ACCESS CONTROL", "RETENTION PERIOD"
        };

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult ImportMasterlist(IFormFile? file)
        {
            var access = CheckAccess(out var user);
            if (access != RecordsAccess.Allowed || user == null)
            {
                return AccessDeniedJson(access);
            }

            if (file == null || file.Length == 0)
            {
                return BadRequest(new { message = "Please choose an Excel (.xlsx) masterlist file to import." });
            }
            if (!file.FileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
            {
                return BadRequest(new { message = "Only .xlsx files are supported." });
            }
            if (file.Length > MaxImportFileBytes)
            {
                return BadRequest(new { message = "That file is too large (maximum 10 MB)." });
            }

            ClosedXML.Excel.IXLWorksheet worksheet;
            try
            {
                using var stream = file.OpenReadStream();
                using var workbook = new ClosedXML.Excel.XLWorkbook(stream);
                worksheet = workbook.Worksheets.First();

                var headerRow = 0;
                for (var r = 1; r <= MaxHeaderScanRows; r++)
                {
                    if (string.Equals(worksheet.Cell(r, 1).GetString().Trim(), "CODE", StringComparison.OrdinalIgnoreCase))
                    {
                        headerRow = r;
                        break;
                    }
                }
                if (headerRow == 0)
                {
                    return BadRequest(new { message = "Could not find the masterlist header row (expecting CODE, TITLE OF RECORD, ...). Please use a masterlist exported from this system." });
                }

                for (var c = 0; c < ExpectedHeaders.Length; c++)
                {
                    var actual = worksheet.Cell(headerRow, c + 1).GetString().Trim();
                    if (!string.Equals(actual, ExpectedHeaders[c], StringComparison.OrdinalIgnoreCase))
                    {
                        return BadRequest(new { message = $"Unexpected column \"{actual}\" where \"{ExpectedHeaders[c]}\" was expected. Please use a masterlist exported from this system." });
                    }
                }

                var imported = new List<object>();
                var skipped = new List<object>();
                var row = headerRow + 1;
                var dataRowCount = 0;
                var truncated = false;
                while (true)
                {
                    var codeCell = worksheet.Cell(row, 1).GetString().Trim();
                    if (string.IsNullOrEmpty(codeCell) || string.Equals(codeCell, "Prepared by:", StringComparison.OrdinalIgnoreCase))
                    {
                        break;
                    }

                    if (dataRowCount >= MaxImportRows)
                    {
                        truncated = true;
                        break;
                    }
                    dataRowCount++;

                    var entry = new RecordEntry
                    {
                        Code = codeCell,
                        Title = worksheet.Cell(row, 2).GetString().Trim(),
                        Medium = worksheet.Cell(row, 3).GetString().Trim(),
                        Location = worksheet.Cell(row, 4).GetString().Trim(),
                        PeriodCovered = worksheet.Cell(row, 5).GetString().Trim(),
                        FilingSystem = worksheet.Cell(row, 6).GetString().Trim(),
                        AccessControl = worksheet.Cell(row, 7).GetString().Trim(),
                        RetentionPeriod = worksheet.Cell(row, 8).GetString().Trim()
                    };

                    var result = TryInsertRecord(entry, user);
                    if (result.Status == RecordInsertStatus.Ok)
                    {
                        imported.Add(ToClientRow(result.Saved!, user));
                    }
                    else
                    {
                        skipped.Add(new { row, reason = result.ErrorMessage });
                    }

                    row++;
                }

                return Json(new
                {
                    imported,
                    skipped,
                    truncated,
                    message = truncated
                        ? $"Stopped after {MaxImportRows} rows — this file has more data rows than expected for a real masterlist. Imported and skipped rows up to that point are listed above."
                        : (string?)null
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to read uploaded masterlist file {FileName} for user {UserId}.", file.FileName, user.UserId);
                return BadRequest(new { message = "Could not read that file. Please confirm it's a masterlist exported from this system (.xlsx)." });
            }
        }

        // ── Masterlists ──────────────────────────────────────────────
        // "Save Masterlist" puts every record the user has added since their
        // last save into one DTI Masterlist of Records Excel file, keeps the
        // file, and takes those records off the working table. Same owner-only
        // rule as the records themselves.

        private const int MaxSignatoryLength = 100;
        private const int MasterlistHistoryLimit = 100;
        private const string GenericMasterlistError = "Unable to save the masterlist. Please contact the administrator.";

        public sealed class MasterlistRequest
        {
            public string? PreparedByName { get; set; }
            public string? PreparedByPosition { get; set; }
            public string? ReviewedByName { get; set; }
            public string? ReviewedByPosition { get; set; }
            public string? NotedByName { get; set; }
            public string? NotedByPosition { get; set; }
        }

        // Signature lines may be left blank (to be written on the printout).
        private static string? CheckSignatory(string value, string label) =>
            value.Length > MaxSignatoryLength ? $"{label} is too long (maximum {MaxSignatoryLength} characters)."
            : value.Any(char.IsControl) ? $"{label} contains characters that aren't allowed."
            : null;

        // The saved masterlist the user reopened with "Add Records", kept in
        // the server-side session. While set, its records are back on the
        // working table and Save Masterlist updates it instead of creating a
        // new one. Losing the session just closes it — nothing is changed.
        private const string OpenMasterlistSessionKey = "OpenMasterlistId";

        // The id back only if that masterlist exists and belongs to the user.
        private static int? OwnedMasterlistId(SqlConnection conn, SqlTransaction? transaction, RecordsUser user, int? masterlistId)
        {
            if (masterlistId == null)
            {
                return null;
            }
            using var cmd = new SqlCommand(@"
SELECT COUNT(*) FROM dbo.RecordMasterlists WHERE MasterlistId = @Id AND CreatedByUserId = @UserId", conn, transaction);
            cmd.Parameters.Add("@Id", SqlDbType.Int).Value = masterlistId.Value;
            cmd.Parameters.Add("@UserId", SqlDbType.Int).Value = user.UserId;
            return (int)cmd.ExecuteScalar() > 0 ? masterlistId : null;
        }

        // POST: /Records/ReopenMasterlist?id= — "Add Records" on a saved masterlist.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult ReopenMasterlist(int id)
        {
            var access = CheckAccess(out var user);
            if (access != RecordsAccess.Allowed || user == null)
            {
                return AccessDeniedJson(access);
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                conn.Open();
                if (!HasMasterlists(conn) || OwnedMasterlistId(conn, null, user, id) == null)
                {
                    return NotFound(new { message = "That masterlist could not be found." });
                }
                HttpContext.Session.SetInt32(OpenMasterlistSessionKey, id);
                return Json(new { ok = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to reopen masterlist {MasterlistId} for user {UserId}.", id, user.UserId);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = GenericMasterlistError });
            }
        }

        // POST: /Records/CloseMasterlist — "Stop Adding". The saved file is
        // left as it was; records added meanwhile stay on the table as new.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult CloseMasterlist()
        {
            var access = CheckAccess(out var user);
            if (access != RecordsAccess.Allowed || user == null)
            {
                return AccessDeniedJson(access);
            }
            HttpContext.Session.Remove(OpenMasterlistSessionKey);
            return Json(new { ok = true });
        }

        // POST: /Records/SaveMasterlist — returns { masterlistId, fileName, recordCount };
        // the page then downloads the file from DownloadMasterlist.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult SaveMasterlist([FromBody] MasterlistRequest? request)
        {
            var access = CheckAccess(out var user);
            if (access != RecordsAccess.Allowed || user == null)
            {
                return AccessDeniedJson(access);
            }

            request ??= new MasterlistRequest();
            var preparedBy = new RecordMasterlistExcel.Signatory(request.PreparedByName?.Trim() ?? "", request.PreparedByPosition?.Trim() ?? "");
            var reviewedBy = new RecordMasterlistExcel.Signatory(request.ReviewedByName?.Trim() ?? "", request.ReviewedByPosition?.Trim() ?? "");
            var notedBy = new RecordMasterlistExcel.Signatory(request.NotedByName?.Trim() ?? "", request.NotedByPosition?.Trim() ?? "");

            var error = CheckSignatory(preparedBy.Name, "Prepared by name")
                ?? CheckSignatory(preparedBy.Position, "Prepared by position")
                ?? CheckSignatory(reviewedBy.Name, "Reviewed by name")
                ?? CheckSignatory(reviewedBy.Position, "Reviewed by position")
                ?? CheckSignatory(notedBy.Name, "Noted by name")
                ?? CheckSignatory(notedBy.Position, "Noted by position");
            if (error != null)
            {
                return BadRequest(new { message = error });
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                conn.Open();
                if (!HasMasterlists(conn))
                {
                    _logger.LogError(
                        "Refused to save a masterlist for user {UserId}: apply migration 20260926000000_AddRecordMasterlists.",
                        user.UserId);
                    return StatusCode(StatusCodes.Status500InternalServerError, new { message = GenericMasterlistError });
                }

                using var transaction = conn.BeginTransaction();

                // A reopened masterlist (see ReopenMasterlist) is updated in
                // place: its records plus the new ones go into a fresh file.
                // Otherwise a new masterlist is created.
                var openId = OwnedMasterlistId(conn, transaction, user, HttpContext.Session.GetInt32(OpenMasterlistSessionKey));

                // UPDLOCK/HOLDLOCK: a record this user saves while the file is
                // being built waits, then stays on the table for next time,
                // instead of being marked saved without being in the file.
                var rows = new List<(int Id, bool IsNew, RecordMasterlistExcel.Row Row)>();
                using (var select = new SqlCommand(@"
SELECT RecordId, Code, Title, Medium, Location, PeriodCovered, FilingSystem, AccessControl, RetentionPeriod, MasterlistId
FROM dbo.Records WITH (UPDLOCK, HOLDLOCK)
WHERE CreatedByUserId = @UserId AND (MasterlistId IS NULL OR MasterlistId = @OpenMasterlistId)
ORDER BY RecordId", conn, transaction))
                {
                    select.Parameters.Add("@UserId", SqlDbType.Int).Value = user.UserId;
                    select.Parameters.Add("@OpenMasterlistId", SqlDbType.Int).Value = (object?)openId ?? DBNull.Value;
                    using var reader = select.ExecuteReader();
                    while (reader.Read())
                    {
                        rows.Add((reader.GetInt32(0), reader.IsDBNull(9), new RecordMasterlistExcel.Row(
                            reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                            reader.GetString(5), reader.GetString(6), reader.GetString(7), reader.GetString(8))));
                    }
                }

                if (!rows.Any(r => r.IsNew))
                {
                    return BadRequest(new
                    {
                        message = openId.HasValue
                            ? "You haven't added any new records to this masterlist yet. Add a record first, or click Stop Adding."
                            : "There are no new records to save. Add a record first."
                    });
                }

                var nowPh = TimeZoneHelper.ToPhilippineTime(DateTime.UtcNow);
                var fileName = $"Masterlist of Records {nowPh:yyyy-MM-dd HHmm}.xlsx";
                var content = RecordMasterlistExcel.Build(new RecordMasterlistExcel.Sheet(
                    user.Department, nowPh.Date, preparedBy, reviewedBy, notedBy, rows.Select(r => r.Row).ToList()));

                int masterlistId;
                // Updating keeps the same entry in Saved Masterlists; CreatedAt
                // becomes the "last saved" time shown there.
                var saveSql = openId.HasValue
                    ? @"
UPDATE dbo.RecordMasterlists
SET RecordCount = @RecordCount, FileName = @FileName, FileContent = @FileContent, CreatedAt = SYSUTCDATETIME(),
    PreparedByName = @PreparedByName, PreparedByPosition = @PreparedByPosition,
    ReviewedByName = @ReviewedByName, ReviewedByPosition = @ReviewedByPosition,
    NotedByName = @NotedByName, NotedByPosition = @NotedByPosition
OUTPUT INSERTED.MasterlistId
WHERE MasterlistId = @OpenMasterlistId AND CreatedByUserId = @UserId"
                    : @"
INSERT INTO dbo.RecordMasterlists
  (CreatedByUserId, OwningDepartment, RecordCount, FileName, FileContent,
   PreparedByName, PreparedByPosition, ReviewedByName, ReviewedByPosition, NotedByName, NotedByPosition)
OUTPUT INSERTED.MasterlistId
VALUES
  (@UserId, @Department, @RecordCount, @FileName, @FileContent,
   @PreparedByName, @PreparedByPosition, @ReviewedByName, @ReviewedByPosition, @NotedByName, @NotedByPosition)";
                using (var insert = new SqlCommand(saveSql, conn, transaction))
                {
                    insert.Parameters.Add("@OpenMasterlistId", SqlDbType.Int).Value = (object?)openId ?? DBNull.Value;
                    insert.Parameters.Add("@UserId", SqlDbType.Int).Value = user.UserId;
                    insert.Parameters.Add("@Department", SqlDbType.NVarChar, 50).Value = (object?)user.Department ?? DBNull.Value;
                    insert.Parameters.Add("@RecordCount", SqlDbType.Int).Value = rows.Count;
                    insert.Parameters.Add("@FileName", SqlDbType.NVarChar, 200).Value = fileName;
                    insert.Parameters.Add("@FileContent", SqlDbType.VarBinary, -1).Value = content;
                    insert.Parameters.Add("@PreparedByName", SqlDbType.NVarChar, MaxSignatoryLength).Value = preparedBy.Name;
                    insert.Parameters.Add("@PreparedByPosition", SqlDbType.NVarChar, MaxSignatoryLength).Value = preparedBy.Position;
                    insert.Parameters.Add("@ReviewedByName", SqlDbType.NVarChar, MaxSignatoryLength).Value = reviewedBy.Name;
                    insert.Parameters.Add("@ReviewedByPosition", SqlDbType.NVarChar, MaxSignatoryLength).Value = reviewedBy.Position;
                    insert.Parameters.Add("@NotedByName", SqlDbType.NVarChar, MaxSignatoryLength).Value = notedBy.Name;
                    insert.Parameters.Add("@NotedByPosition", SqlDbType.NVarChar, MaxSignatoryLength).Value = notedBy.Position;
                    masterlistId = (int)insert.ExecuteScalar();
                }

                using (var update = new SqlCommand(@"
UPDATE dbo.Records SET MasterlistId = @MasterlistId
WHERE CreatedByUserId = @UserId AND MasterlistId IS NULL AND RecordId <= @MaxRecordId", conn, transaction))
                {
                    update.Parameters.Add("@MasterlistId", SqlDbType.Int).Value = masterlistId;
                    update.Parameters.Add("@UserId", SqlDbType.Int).Value = user.UserId;
                    update.Parameters.Add("@MaxRecordId", SqlDbType.Int).Value = rows[^1].Id;
                    update.ExecuteNonQuery();
                }

                transaction.Commit();
                HttpContext.Session.Remove(OpenMasterlistSessionKey);
                return Json(new { masterlistId, fileName, recordCount = rows.Count, updated = openId.HasValue });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to save a masterlist for user {UserId}.", user.UserId);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = GenericMasterlistError });
            }
        }

        // GET: /Records/Masterlists — the user's saved masterlists (newest
        // first) plus the signature names from the last one, to pre-fill the
        // Save Masterlist form.
        [HttpGet]
        public IActionResult Masterlists()
        {
            var access = CheckAccess(out var user);
            if (access != RecordsAccess.Allowed || user == null)
            {
                return AccessDeniedJson(access);
            }

            var fullName = HttpContext.Session.GetString("FullName") ?? "";
            try
            {
                using var conn = new SqlConnection(_connectionString);
                conn.Open();
                if (!HasMasterlists(conn))
                {
                    return Json(new { available = false, items = Array.Empty<object>(), signatories = new MasterlistRequest { PreparedByName = fullName } });
                }

                using var cmd = new SqlCommand(@"
SELECT TOP (@Limit) MasterlistId, FileName, CreatedAt, RecordCount,
       PreparedByName, PreparedByPosition, ReviewedByName, ReviewedByPosition, NotedByName, NotedByPosition
FROM dbo.RecordMasterlists
WHERE CreatedByUserId = @UserId
ORDER BY CreatedAt DESC, MasterlistId DESC", conn);
                cmd.Parameters.Add("@Limit", SqlDbType.Int).Value = MasterlistHistoryLimit;
                cmd.Parameters.Add("@UserId", SqlDbType.Int).Value = user.UserId;

                // Only trusted if it is one of this user's masterlists (below).
                var openId = HttpContext.Session.GetInt32(OpenMasterlistSessionKey);
                object? openMasterlist = null;
                var items = new List<object>();
                MasterlistRequest? last = null;
                MasterlistRequest? openSignatories = null;
                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        var id = reader.GetInt32(0);
                        var signatories = new MasterlistRequest
                        {
                            PreparedByName = reader.GetString(4),
                            PreparedByPosition = reader.GetString(5),
                            ReviewedByName = reader.GetString(6),
                            ReviewedByPosition = reader.GetString(7),
                            NotedByName = reader.GetString(8),
                            NotedByPosition = reader.GetString(9)
                        };
                        last ??= signatories;
                        var isOpen = id == openId;
                        if (isOpen)
                        {
                            openSignatories = signatories;
                            openMasterlist = new { id, fileName = reader.GetString(1) };
                        }
                        var savedAt = TimeZoneHelper.ToPhilippineTime(DateTime.SpecifyKind(reader.GetDateTime(2), DateTimeKind.Utc));
                        items.Add(new
                        {
                            id,
                            fileName = reader.GetString(1),
                            savedAt = savedAt.ToString("MMMM d, yyyy h:mm tt"),
                            recordCount = reader.GetInt32(3),
                            isOpen
                        });
                    }
                }

                return Json(new
                {
                    available = true,
                    items,
                    openMasterlist,
                    // Updating a reopened masterlist starts from its own names.
                    signatories = openSignatories ?? last ?? new MasterlistRequest { PreparedByName = fullName }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load masterlists for user {UserId}.", user.UserId);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = GenericLoadError });
            }
        }

        // GET: /Records/DownloadMasterlist?id= — only the user who saved it.
        [HttpGet]
        public IActionResult DownloadMasterlist(int id)
        {
            var access = CheckAccess(out var user);
            if (access == RecordsAccess.NotLoggedIn)
            {
                return RedirectToAction("Login", "Account");
            }
            if (access != RecordsAccess.Allowed || user == null)
            {
                return StatusCode(StatusCodes.Status403Forbidden);
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                conn.Open();
                if (!HasMasterlists(conn))
                {
                    return NotFound();
                }

                using var cmd = new SqlCommand(@"
SELECT FileName, FileContent FROM dbo.RecordMasterlists
WHERE MasterlistId = @Id AND CreatedByUserId = @UserId", conn);
                cmd.Parameters.Add("@Id", SqlDbType.Int).Value = id;
                cmd.Parameters.Add("@UserId", SqlDbType.Int).Value = user.UserId;
                using var reader = cmd.ExecuteReader();
                if (!reader.Read())
                {
                    return NotFound();
                }

                return File((byte[])reader[1], RecordMasterlistExcel.ContentType, reader.GetString(0));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to download masterlist {MasterlistId} for user {UserId}.", id, user.UserId);
                return StatusCode(StatusCodes.Status500InternalServerError);
            }
        }

        // GET: /Records/PrintMasterlist?id= — a PDF of the saved masterlist,
        // built server-side (Services/RecordMasterlistPdf.cs) from the exact
        // same layout as the Excel file, opened inline so the browser's own
        // PDF viewer prints it pixel-for-pixel instead of an HTML approximation.
        [HttpGet]
        public IActionResult PrintMasterlist(int id)
        {
            var access = CheckAccess(out var user);
            if (access == RecordsAccess.NotLoggedIn)
            {
                return RedirectToAction("Login", "Account");
            }
            if (access != RecordsAccess.Allowed || user == null)
            {
                return StatusCode(StatusCodes.Status403Forbidden);
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                conn.Open();
                if (!HasMasterlists(conn))
                {
                    return NotFound();
                }

                string division;
                DateTime createdAtUtc;
                RecordMasterlistExcel.Signatory prepared, reviewed, noted;
                using (var cmd = new SqlCommand(@"
SELECT OwningDepartment, CreatedAt,
       PreparedByName, PreparedByPosition, ReviewedByName, ReviewedByPosition, NotedByName, NotedByPosition
FROM dbo.RecordMasterlists
WHERE MasterlistId = @Id AND CreatedByUserId = @UserId", conn))
                {
                    cmd.Parameters.Add("@Id", SqlDbType.Int).Value = id;
                    cmd.Parameters.Add("@UserId", SqlDbType.Int).Value = user.UserId;
                    using var reader = cmd.ExecuteReader();
                    if (!reader.Read())
                    {
                        return NotFound();
                    }
                    division = reader.IsDBNull(0) ? "" : reader.GetString(0);
                    createdAtUtc = DateTime.SpecifyKind(reader.GetDateTime(1), DateTimeKind.Utc);
                    prepared = new RecordMasterlistExcel.Signatory(reader.GetString(2), reader.GetString(3));
                    reviewed = new RecordMasterlistExcel.Signatory(reader.GetString(4), reader.GetString(5));
                    noted = new RecordMasterlistExcel.Signatory(reader.GetString(6), reader.GetString(7));
                }

                var rows = new List<RecordMasterlistExcel.Row>();
                using (var cmd = new SqlCommand(@"
SELECT Code, Title, Medium, Location, PeriodCovered, FilingSystem, AccessControl, RetentionPeriod
FROM dbo.Records
WHERE MasterlistId = @Id AND CreatedByUserId = @UserId
ORDER BY RecordId", conn))
                {
                    cmd.Parameters.Add("@Id", SqlDbType.Int).Value = id;
                    cmd.Parameters.Add("@UserId", SqlDbType.Int).Value = user.UserId;
                    using var reader = cmd.ExecuteReader();
                    while (reader.Read())
                    {
                        rows.Add(new RecordMasterlistExcel.Row(
                            reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                            reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetString(7)));
                    }
                }

                var pdf = RecordMasterlistPdf.Build(new RecordMasterlistExcel.Sheet(
                    division, TimeZoneHelper.ToPhilippineTime(createdAtUtc).Date, prepared, reviewed, noted, rows));

                Response.Headers.Append("Content-Disposition", "inline; filename=masterlist.pdf");
                return File(pdf, RecordMasterlistPdf.ContentType);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to print masterlist {MasterlistId} for user {UserId}.", id, user.UserId);
                return StatusCode(StatusCodes.Status500InternalServerError);
            }
        }

        public sealed class RenameMasterlistRequest
        {
            public string? FileName { get; set; }
        }

        // POST: /Records/RenameMasterlist?id= — renames a saved masterlist entry.
        // The file itself is a database blob (see SaveMasterlist); only the
        // FileName shown in Saved Masterlists and used on download changes.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult RenameMasterlist(int id, [FromBody] RenameMasterlistRequest? request)
        {
            var access = CheckAccess(out var user);
            if (access != RecordsAccess.Allowed || user == null)
            {
                return AccessDeniedJson(access);
            }

            var newName = request?.FileName?.Trim() ?? "";
            if (newName.Length == 0)
            {
                return BadRequest(new { message = "Please enter a file name." });
            }
            if (newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                return BadRequest(new { message = "That file name has characters that aren't allowed." });
            }
            if (!newName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
            {
                newName += ".xlsx";
            }
            if (newName.Length > 150)
            {
                return BadRequest(new { message = "That file name is too long." });
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                conn.Open();
                if (!HasMasterlists(conn))
                {
                    return NotFound();
                }

                using var cmd = new SqlCommand(@"
UPDATE dbo.RecordMasterlists SET FileName = @FileName
WHERE MasterlistId = @Id AND CreatedByUserId = @UserId", conn);
                cmd.Parameters.Add("@FileName", SqlDbType.NVarChar, 150).Value = newName;
                cmd.Parameters.Add("@Id", SqlDbType.Int).Value = id;
                cmd.Parameters.Add("@UserId", SqlDbType.Int).Value = user.UserId;
                var rows = cmd.ExecuteNonQuery();
                if (rows == 0)
                {
                    return NotFound(new { message = "That masterlist could not be found." });
                }

                return Json(new { fileName = newName });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to rename masterlist {MasterlistId} for user {UserId}.", id, user.UserId);
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = GenericMasterlistError });
            }
        }
    }
}
