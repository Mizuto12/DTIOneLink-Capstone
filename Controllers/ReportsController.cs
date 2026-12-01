using DTIOneLink.Data;
using DTIOneLink.Models;
using DTIOneLink.Services;
using DTIOneLink.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace DTIOneLink.Controllers
{
    public class ReportsController : Controller
    {
        // Newest task-history entries the page lists (keeps it quick). The
        // Excel export is not limited.
        private const int AuditLogLimit = 200;

        private readonly AppDbContext _context;
        private readonly DatabaseHelper _db;
        private readonly ILogger<ReportsController> _logger;

        public ReportsController(AppDbContext context, DatabaseHelper db, ILogger<ReportsController> logger)
        {
            _context = context;
            _db = db;
            _logger = logger;
        }

        // GET: /Reports or /Reports/Index
        // Shared by both Admin and Employee sidebars — the view itself should pick
        // AdminLayout or EmployeeLayout based on the logged-in user's session role,
        // the same way Views/Records/Index.cshtml does.
        [HttpGet]
        public IActionResult Index()
        {
            if (!IsAllowedRole(HttpContext.Session.GetString("UserRole")))
            {
                return RedirectToAction("Login", "Account");
            }

            return View();
        }

        // GET: /Reports/Data — every report item this user may see, in the
        // shape reports.js renders: { id, title, owner, tag, badge, icon,
        // tone, time, category }. Scope follows the rest of the system:
        //   Employee — tasks they are assigned to, and their activity.
        //   Admin    — TaskScope.VisibleToDivisionManager: their division's
        //              tasks, plus tasks of any division assigned to them or
        //              under their responsibility.
        //   Records  — per RecordScope (SuperAdmin all; Admin their division
        //              and own; Employee own).
        // Optional period (?from=yyyy-MM-dd&to=yyyy-MM-dd, Philippine dates,
        // both inclusive): only items with activity in it — a task created or
        // worked on then, a history entry made then, a record logged or
        // changed then. Either end may be left open.
        [HttpGet]
        public async Task<IActionResult> Data(string? from, string? to)
        {
            var userId = HttpContext.Session.GetInt32("UserId");
            var role = HttpContext.Session.GetString("UserRole");
            if (userId == null)
            {
                return StatusCode(StatusCodes.Status401Unauthorized, new { message = "Please sign in again." });
            }
            if (!IsAllowedRole(role))
            {
                return StatusCode(StatusCodes.Status403Forbidden, new { message = "You don't have access to reports." });
            }

            if (!TryParsePeriod(from, to, out var fromUtc, out var toUtc, out var periodError))
            {
                return BadRequest(new { message = periodError });
            }

            var items = await BuildReportItemsAsync(userId.Value, role, fromUtc, toUtc, AuditLogLimit);

            var ordered = items.OrderByDescending(i => i.SortAt).Select(i => new
            {
                id = i.Id,
                title = i.Title,
                owner = i.Owner,
                tag = i.Tag,
                badge = i.Badge,
                icon = i.Icon,
                tone = i.Tone,
                time = i.Time,
                category = i.Category
            });

            return Json(ordered);
        }

        // GET: /Reports/Summary — the figures the page cannot count from the
        // list itself, for the same user, scope and period:
        //   historyTotal — task-history entries in the period (the list shows
        //                  at most historyLimit of them);
        //   approvals, returns — review decisions made in the period. These
        //                  count decisions, not tasks: a shared task has one
        //                  submission per assignee, and a returned one can be
        //                  decided again after resubmission. Approvals include
        //                  submissions that needed no review.
        [HttpGet]
        public async Task<IActionResult> Summary(string? from, string? to)
        {
            var userId = HttpContext.Session.GetInt32("UserId");
            var role = HttpContext.Session.GetString("UserRole");
            if (userId == null)
            {
                return StatusCode(StatusCodes.Status401Unauthorized, new { message = "Please sign in again." });
            }
            if (!IsAllowedRole(role))
            {
                return StatusCode(StatusCodes.Status403Forbidden, new { message = "You don't have access to reports." });
            }
            if (!TryParsePeriod(from, to, out var fromUtc, out var toUtc, out var periodError))
            {
                return BadRequest(new { message = periodError });
            }

            var scope = ViewerScope(role);
            var taskIds = PeriodTasks(userId.Value, scope.IsAdmin, scope.IsOfficeWide, fromUtc, toUtc).Select(t => t.Id);
            var historyTotal = await HistoryEntries(taskIds, userId.Value, scope.IsEmployeeOnly, fromUtc, toUtc).CountAsync();

            var visibleIds = ScopedTasks(userId.Value, scope.IsAdmin, scope.IsOfficeWide,
                HttpContext.Session.GetString("UserDepartment")).Select(t => t.Id);
            var decisions = _context.TaskSubmissions.AsNoTracking()
                .Where(s => s.DecidedAt != null && visibleIds.Contains(s.TaskId));
            // On a shared task an Employee counts only their own submissions.
            if (scope.IsEmployeeOnly) decisions = decisions.Where(s => s.TaskAssignment != null && s.TaskAssignment.UserId == userId);
            if (fromUtc != null) decisions = decisions.Where(s => s.DecidedAt >= fromUtc.Value);
            if (toUtc != null) decisions = decisions.Where(s => s.DecidedAt < toUtc.Value);

            return Json(new
            {
                historyTotal,
                historyLimit = AuditLogLimit,
                approvals = await decisions.CountAsync(s => s.Decision == "approved"),
                returns = await decisions.CountAsync(s => s.Decision == "returned")
            });
        }

        // GET: /Reports/Export — the same scoped, period-filtered dataset
        // Data() returns, as a formatted .xlsx workbook instead of JSON.
        // category/q mirror reports.js's own client-side filters (category
        // dropdown, search box) so "export what's currently shown" actually
        // matches what's on screen, not a silently wider dataset — the
        // server re-applies both rather than trusting the browser's own
        // filtered list.
        [HttpGet]
        public async Task<IActionResult> Export(string? from, string? to, string? category, string? q)
        {
            var userId = HttpContext.Session.GetInt32("UserId");
            var role = HttpContext.Session.GetString("UserRole");
            if (userId == null)
            {
                return StatusCode(StatusCodes.Status401Unauthorized, new { message = "Please sign in again." });
            }
            if (!IsAllowedRole(role))
            {
                return StatusCode(StatusCodes.Status403Forbidden, new { message = "You don't have access to reports." });
            }

            if (!TryParsePeriod(from, to, out var fromUtc, out var toUtc, out var periodError))
            {
                return BadRequest(new { message = periodError });
            }

            // Every history entry, not just the ones the page lists.
            var items = await BuildReportItemsAsync(userId.Value, role, fromUtc, toUtc, historyLimit: null);

            if (!string.IsNullOrWhiteSpace(category) && category != "All Categories")
            {
                items = items.Where(i => i.Category == category).ToList();
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim();
                items = items.Where(i =>
                    i.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    i.Owner.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    i.Id.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    i.Tag.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            var isOfficeWide = RolePermissions.Has(role, Permissions.ViewOfficeWideSummaries);
            var isAdmin = string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase);
            var department = HttpContext.Session.GetString("UserDepartment");
            var scope = isOfficeWide ? "Office-wide (all departments)"
                : isAdmin ? $"{department ?? "Your division"} tasks, plus tasks assigned to you or under your responsibility; records you can see in Records"
                : "Your own tasks, activity and records";

            var periodLabel = fromUtc == null && toUtc == null
                ? "All time"
                : $"{(from ?? "…")} to {(to ?? "…")}";

            var rows = items.OrderByDescending(i => i.SortAt).Select(i =>
                new ReportsExcel.Row(i.Id, i.Category, i.Title, i.Owner, i.Tag, i.Badge, i.SortAt, i.Result)).ToList();

            var sheet = new ReportsExcel.Sheet(
                GeneratedAtUtc: DateTime.UtcNow,
                GeneratedBy: HttpContext.Session.GetString("FullName") ?? "Unknown",
                Scope: scope,
                PeriodLabel: periodLabel,
                CategoryFilter: category,
                SearchTerm: q,
                Rows: rows);

            var bytes = ReportsExcel.Build(sheet);
            var fileDate = TimeZoneHelper.ToPhilippineTime(DateTime.UtcNow).ToString("yyyy-MM-dd");
            return File(bytes, ReportsExcel.ContentType, $"DTI_OneLink_Reports_{fileDate}.xlsx");
        }

        // Shared by Data (JSON) and Export (.xlsx) — identical scoping,
        // visibility and period-filtering rules for both, so the export can
        // never show tasks or records the page itself may not.
        private async Task<List<ReportItem>> BuildReportItemsAsync(int userId, string? role, DateTime? fromUtc, DateTime? toUtc, int? historyLimit)
        {
            // Plain Employee: ScopedTasks already limits tasks to ones they're
            // assigned to, but a SHARED task still carried a co-assignee's
            // name (Owner) and activity (Task History) into their Reports.
            // Same rule the Dashboard already applies to a shared task card —
            // only their own name/activity, never a co-assignee's.
            var (isAdmin, isOfficeWide, isEmployeeOnly) = ViewerScope(role);
            var viewerName = HttpContext.Session.GetString("FullName") ?? "You";
            var now = DateTime.UtcNow;
            var items = new List<ReportItem>();

            // ── Tasks: Active / Completed ─────────────────────────────
            var taskQuery = PeriodTasks(userId, isAdmin, isOfficeWide, fromUtc, toUtc);
            var tasks = await taskQuery
                .AsNoTracking()
                .Select(t => new
                {
                    t.Id,
                    t.TaskName,
                    t.Status,
                    t.Progress,
                    t.CreatedAt,
                    t.DueDate,
                    t.ReviewDueDate,
                    t.TaskLevel,
                    t.OwningDepartment,
                    AssigneeNames = t.Assignments.Where(a => a.User != null).Select(a => a.User!.FullName).ToList(),
                    LastActivity = t.Activities.Max(a => (DateTime?)a.OccurredAt)
                })
                .ToListAsync();

            foreach (var t in tasks)
            {
                var completed = TaskWorkflow.Normalize(t.Status) == TaskWorkflow.Completed;
                // An Employee only reaches this task because they're one of
                // its assignees (ScopedTasks) — show their own name, never a
                // co-assignee's, even on a task shared with other people.
                var owner = isEmployeeOnly
                    ? viewerName
                    : t.AssigneeNames.Count switch
                    {
                        0 => t.TaskLevel == TaskLevels.Main ? (t.OwningDepartment ?? "OPD") : "Unassigned",
                        1 => t.AssigneeNames[0],
                        _ => $"{t.AssigneeNames[0]} +{t.AssigneeNames.Count - 1} more"
                    };

                string tag, icon, tone;
                string? badge = null;
                if (completed)
                {
                    tag = "Completed";
                    icon = "task_alt";
                    tone = "completed";
                }
                else if (TaskWorkflow.IsOverdue(t.Status, t.DueDate))
                {
                    badge = "Overdue";
                    tag = badge;
                    icon = "event_busy";
                    tone = "primary";
                }
                else
                {
                    // Delay-risk indicator, same rule as Workflow Monitoring.
                    var risk = TaskWorkflow.DelayRisk(t.Status, t.Progress, t.CreatedAt, t.DueDate, t.ReviewDueDate);
                    if (risk is { AtRisk: true })
                    {
                        badge = "At risk";
                    }
                    tag = $"{TaskWorkflow.DisplayLabel(t.Status, t.DueDate)} · {t.Progress}% · due {t.DueDate:MMM d}";
                    icon = risk is { AtRisk: true } ? "warning" : "schedule";
                    tone = risk is { AtRisk: true } ? "primary" : "tint";
                }

                items.Add(new ReportItem(
                    Id: $"TASK-{t.Id:D4}",
                    Title: t.TaskName,
                    Owner: owner,
                    Tag: tag,
                    Badge: badge,
                    Icon: icon,
                    Tone: tone,
                    Time: TimeAgo(t.LastActivity ?? t.CreatedAt, now),
                    Category: completed ? "Completed Tasks" : "Active Tasks",
                    SortAt: t.LastActivity ?? t.CreatedAt));
            }

            // ── Task history on the tasks above ──────────────────────
            var activityQuery = HistoryEntries(taskQuery.Select(t => t.Id), userId, isEmployeeOnly, fromUtc, toUtc)
                .OrderByDescending(a => a.OccurredAt)
                .AsQueryable();
            if (historyLimit != null) activityQuery = activityQuery.Take(historyLimit.Value);
            var activities = await activityQuery
                .Select(a => new
                {
                    a.Id,
                    a.ActivityType,
                    a.Details,
                    a.OccurredAt,
                    a.TaskId,
                    TaskName = a.Task != null ? a.Task.TaskName : "",
                    PerformedBy = a.PerformedBy != null ? a.PerformedBy.FullName : "Unknown",
                    // Only non-null for an activity tied to one specific
                    // submission (ProofSubmitted/Validated) — every other
                    // activity type has no RelatedSubmission, so this is
                    // null for them, same as leaving Result unset entirely.
                    SubmissionResult = a.RelatedSubmission != null ? a.RelatedSubmission.Result : null
                })
                .ToListAsync();

            foreach (var a in activities)
            {
                items.Add(new ReportItem(
                    Id: $"LOG-{a.Id}",
                    Title: string.IsNullOrWhiteSpace(a.Details)
                        ? $"{ActivityLabel(a.ActivityType)}: {a.TaskName}"
                        : $"{a.TaskName} — {a.Details}",
                    Owner: a.PerformedBy,
                    Tag: $"{ActivityLabel(a.ActivityType)} · TASK-{a.TaskId:D4}",
                    Badge: null,
                    Icon: "history",
                    Tone: "primary-container",
                    Time: TimeAgo(a.OccurredAt, now),
                    Category: "Task History",
                    SortAt: a.OccurredAt,
                    Result: a.SubmissionResult));
            }

            // ── Records: Retained / Archived / Disposed ──────────────
            // Same visibility rule as the Records pages (RecordScope).
            items.AddRange(await OwnRecordsAsync(userId, role, now, fromUtc, toUtc));

            return items;
        }

        // Reads ?from=/?to= (yyyy-MM-dd, Philippine dates, both inclusive) into
        // a UTC range [fromUtc, toUtc). Blank = open on that side.
        private static bool TryParsePeriod(string? from, string? to,
            out DateTime? fromUtc, out DateTime? toUtc, out string? error)
        {
            fromUtc = null;
            toUtc = null;
            error = null;
            DateTime? fromDate = null, toDate = null;

            if (!string.IsNullOrWhiteSpace(from))
            {
                if (!DateTime.TryParseExact(from.Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out var d) || !IsPlausibleReportDate(d))
                {
                    error = "The start date isn't a valid date.";
                    return false;
                }
                fromDate = d;
            }
            if (!string.IsNullOrWhiteSpace(to))
            {
                if (!DateTime.TryParseExact(to.Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out var d) || !IsPlausibleReportDate(d))
                {
                    error = "The end date isn't a valid date.";
                    return false;
                }
                toDate = d;
            }
            if (fromDate > toDate)
            {
                error = "The start date is after the end date.";
                return false;
            }

            if (fromDate != null) fromUtc = TimeZoneHelper.PhilippineDateStartUtc(fromDate.Value);
            if (toDate != null) toUtc = TimeZoneHelper.PhilippineDateStartUtc(toDate.Value.AddDays(1));
            return true;
        }

        // A date near DateTime.MinValue/MaxValue (e.g. "9999-12-31") parses
        // fine but can overflow when AddDays(1)/timezone math runs on it
        // below — reject anything outside a plausible calendar range first.
        private static bool IsPlausibleReportDate(DateTime d) => d.Year is >= 1900 and <= 2100;

        private static bool IsAllowedRole(string? role) =>
            string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(role, "Employee", StringComparison.OrdinalIgnoreCase) ||
            RolePermissions.Has(role, Permissions.ViewOfficeWideSummaries);

        // Who is looking: an Admin (division manager), someone with the
        // office-wide view (SuperAdmin), or otherwise a plain Employee.
        private (bool IsAdmin, bool IsOfficeWide, bool IsEmployeeOnly) ViewerScope(string? role)
        {
            var isAdmin = string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase);
            var isOfficeWide = RolePermissions.Has(role, Permissions.ViewOfficeWideSummaries);
            return (isAdmin, isOfficeWide, !isAdmin && !isOfficeWide);
        }

        // Employee: tasks assigned to them. Admin: the shared division rule
        // (TaskScope), the same one the dashboard and Task Management use.
        private IQueryable<TaskItem> ScopedTasks(int userId, bool isAdmin, bool isOfficeWide, string? department)
        {
            var query = _context.TaskItems.AsQueryable();
            if (isOfficeWide)
            {
                return query;
            }
            if (!isAdmin)
            {
                return query.Where(t => t.Assignments.Any(a => a.UserId == userId));
            }

            return query.Where(TaskScope.VisibleToDivisionManager(department, userId));
        }

        // The visible tasks with activity in the period: created in it, or
        // with a history entry made in it.
        private IQueryable<TaskItem> PeriodTasks(int userId, bool isAdmin, bool isOfficeWide, DateTime? fromUtc, DateTime? toUtc)
        {
            var query = ScopedTasks(userId, isAdmin, isOfficeWide, HttpContext.Session.GetString("UserDepartment"));
            if (fromUtc == null && toUtc == null) return query;

            var start = fromUtc ?? DateTime.MinValue;
            var end = toUtc ?? DateTime.MaxValue;
            return query.Where(t =>
                (t.CreatedAt >= start && t.CreatedAt < end) ||
                t.Activities.Any(a => a.OccurredAt >= start && a.OccurredAt < end));
        }

        // History entries of those tasks, made in the period. On a shared
        // task an Employee gets only their own entries.
        private IQueryable<TaskActivity> HistoryEntries(IQueryable<int> taskIds, int userId, bool isEmployeeOnly, DateTime? fromUtc, DateTime? toUtc)
        {
            var query = _context.TaskActivities.AsNoTracking().Where(a => taskIds.Contains(a.TaskId));
            if (isEmployeeOnly) query = query.Where(a => a.PerformedByUserId == userId);
            if (fromUtc != null) query = query.Where(a => a.OccurredAt >= fromUtc.Value);
            if (toUtc != null) query = query.Where(a => a.OccurredAt < toUtc.Value);
            return query;
        }

        // The records this user may see (RecordScope).
        // "Retained" covers both Retention and Disposal status (not yet
        // physically disposed of); "Disposed" follows RecordStatus = Disposed.
        // "Archived" is reserved for a record of permanent/historical value
        // preserved at the National Archives instead of disposed of (RA
        // 9470/NAP) — a different, not-yet-implemented status, never produced
        // by RecordStatus today.
        private async Task<List<ReportItem>> OwnRecordsAsync(int userId, string? role, DateTime now, DateTime? fromUtc, DateTime? toUtc)
        {
            var items = new List<ReportItem>();
            // Period: logged or last changed inside it (CreatedAt/UpdatedAt are UTC).
            var visible = RecordScope.VisibilityClause(
                RolePermissions.Has(role, Permissions.ApproveRecords),
                RolePermissions.Has(role, Permissions.ManageRecords));
            var department = HttpContext.Session.GetString("UserDepartment")?.Trim();
            var sql = @"
                SELECT r.RecordId, r.Code, r.Title, r.RecordStatus, r.RetentionPeriod,
                       r.RetentionDueDate, r.CreatedAt, r.UpdatedAt, u.FullName
                FROM dbo.Records r
                LEFT JOIN dbo.Users u ON u.Id = r.CreatedByUserId
                WHERE " + visible + @"
                  AND (   (@From IS NULL AND @To IS NULL)
                       OR (r.CreatedAt >= COALESCE(@From, CAST('0001-01-01' AS datetime2))
                           AND r.CreatedAt < COALESCE(@To, CAST('9999-12-31' AS datetime2)))
                       OR (r.UpdatedAt >= COALESCE(@From, CAST('0001-01-01' AS datetime2))
                           AND r.UpdatedAt < COALESCE(@To, CAST('9999-12-31' AS datetime2))))
                ORDER BY r.RecordId";

            try
            {
                using var conn = _db.GetConnection();
                await conn.OpenAsync();
                using var cmd = new SqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("@UserId", userId);
                cmd.Parameters.Add("@Department", System.Data.SqlDbType.NVarChar, 100).Value =
                    string.IsNullOrEmpty(department) ? DBNull.Value : department;
                cmd.Parameters.Add("@From", System.Data.SqlDbType.DateTime2).Value = (object?)fromUtc ?? DBNull.Value;
                cmd.Parameters.Add("@To", System.Data.SqlDbType.DateTime2).Value = (object?)toUtc ?? DBNull.Value;
                using var reader = await cmd.ExecuteReaderAsync();

                // Same "today" as the Records page's retention colours.
                var today = TimeZoneHelper.ToPhilippineTime(now).Date;
                var reminderFrom = today.AddMonths(RecordRetentionReminder.ReminderMonths);

                while (await reader.ReadAsync())
                {
                    var status = reader.IsDBNull(3) ? "Retention" : reader.GetString(3);
                    var retention = reader.IsDBNull(4) ? "" : reader.GetString(4);
                    DateTime? dueDate = reader.IsDBNull(5) ? null : reader.GetDateTime(5);
                    var createdAt = reader.GetDateTime(6);
                    DateTime? updatedAt = reader.IsDBNull(7) ? null : reader.GetDateTime(7);
                    var changedAt = updatedAt ?? createdAt;

                    var category = status.Trim().ToLowerInvariant() switch
                    {
                        "archived" => "Archived",
                        "disposed" => "Disposed",
                        _ => "Retained"
                    };

                    string? badge = null;
                    string tag;
                    if (category == "Retained" && dueDate.HasValue && dueDate.Value <= today)
                    {
                        badge = "Retention ended";
                        tag = badge;
                    }
                    else if (category == "Retained" && dueDate.HasValue && dueDate.Value <= reminderFrom)
                    {
                        badge = "Disposal due soon";
                        tag = badge;
                    }
                    else
                    {
                        tag = dueDate.HasValue
                            ? $"Retain {retention} · until {dueDate.Value:MMM d, yyyy}"
                            : $"Retain {retention}";
                    }

                    items.Add(new ReportItem(
                        Id: reader.IsDBNull(1) ? $"REC-{reader.GetInt32(0)}" : reader.GetString(1),
                        Title: reader.IsDBNull(2) ? "(untitled record)" : reader.GetString(2),
                        Owner: reader.IsDBNull(8) ? "Unknown" : reader.GetString(8),
                        Tag: tag,
                        Badge: badge,
                        Icon: category switch { "Archived" => "inventory_2", "Disposed" => "delete", _ => "folder" },
                        Tone: badge != null ? "primary" : "secondary",
                        Time: TimeAgo(changedAt, now),
                        Category: category,
                        SortAt: changedAt));
                }
            }
            catch (SqlException ex)
            {
                // Tasks still load if the Records table can't be read.
                _logger.LogError(ex, "Reports: could not read records for user {UserId}", userId);
            }

            return items;
        }

        private static string ActivityLabel(string activityType) => activityType switch
        {
            TaskActivityType.Created => "Created",
            TaskActivityType.Edited => "Edited",
            TaskActivityType.Reassigned => "Reassigned",
            TaskActivityType.ProgressUpdated => "Progress updated",
            TaskActivityType.StatusChanged => "Status changed",
            TaskActivityType.ProofSubmitted => "Proof submitted",
            TaskActivityType.Validated => "Reviewed",
            TaskActivityType.Commented => "Commented",
            TaskActivityType.Assigned => "Assigned",
            TaskActivityType.Removed => "Removed",
            _ => "Updated"
        };

        // "just now", "5 minutes ago", "3 days ago", or a date after a month.
        // Times are stored in UTC.
        private static string TimeAgo(DateTime whenUtc, DateTime nowUtc)
        {
            var span = nowUtc - whenUtc;
            if (span.TotalMinutes < 1) return "just now";
            if (span.TotalHours < 1) return Plural((int)span.TotalMinutes, "minute");
            if (span.TotalDays < 1) return Plural((int)span.TotalHours, "hour");
            if (span.TotalDays < 30) return Plural((int)span.TotalDays, "day");
            return TimeZoneHelper.ToPhilippineTime(whenUtc).ToString("MMM d, yyyy");
        }

        private static string Plural(int n, string unit) => n == 1 ? $"1 {unit} ago" : $"{n} {unit}s ago";

        private sealed record ReportItem(
            string Id, string Title, string Owner, string Tag, string? Badge,
            string Icon, string Tone, string Time, string Category, DateTime SortAt,
            // Only ever set for a Task History row tied to one specific
            // submission (TaskSubmission.Result) — an Active/Completed
            // Tasks row is one row per TASK, which can have several
            // submissions (multiple assignees, or a resubmission after
            // Returned for Correction), so there's no single result that
            // row could show without arbitrarily picking one. Trailing
            // optional parameter so every other call site is unaffected.
            string? Result = null);
    }
}
