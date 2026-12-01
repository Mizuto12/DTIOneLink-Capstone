using DTIOneLink.Data;
using DTIOneLink.Models;
using Microsoft.EntityFrameworkCore;

namespace DTIOneLink.Services
{
    // The tasks behind the Board and Timeline: the Admin and Employee
    // dashboards, and Task Management's own Board and Timeline views.
    public static class LedgerTasks
    {
        public static async Task<List<TaskItem>> ForViewerAsync(
            AppDbContext db, bool isOfficeWide, bool isDepartmentElevated, string? department, int? userId)
        {
            // AsNoTracking: read-only view. AsSplitQuery: without it, a task
            // with multiple assignees comes back as one joined row PER
            // assignee (the Assignments.User include multiplies the whole
            // row), multiplying bytes transferred for a page every
            // Admin/Supervisor/SuperAdmin sees on every login.
            IQueryable<TaskItem> query = db.TaskItems
                .AsNoTracking()
                .AsSplitQuery()
                .Include(t => t.Assignee)
                .Include(t => t.ParentTask)
                .Include(t => t.Assignments).ThenInclude(a => a.User);

            if (isDepartmentElevated && !isOfficeWide)
            {
                // The shared rule Task Management's list and calendar use too:
                // own division, plus anything assigned to this Admin or that
                // they are responsible for, from any division.
                query = query.Where(TaskScope.VisibleToDivisionManager(department, userId));
            }
            else if (!isOfficeWide)
            {
                // Employee: only tasks they hold a TaskAssignment row on.
                // (Kept as t.Assignments rather than the legacy AssigneeId
                // column, matching the multi-assignee model used elsewhere —
                // AssigneeId only ever reflects the primary assignee.)
                query = query.Where(t => t.Assignments.Any(a => a.UserId == userId));
            }
            // isOfficeWide: no filter — SuperAdmin sees every department.

            // This previously loaded a department's ENTIRE task history, with
            // no bound, every time the dashboard loaded. Bounded two ways:
            //
            // 1. Exclude old Completed tasks, but never anything still active
            //    (Pending/In Progress/For Review/Returned stay regardless of
            //    age). "Recently completed" reuses the same signal
            //    DashboardController.GetCompletionTrend treats as authoritative —
            //    an approved TaskSubmission's DecidedAt (set even for the
            //    RequiresReview=false bypass; see EmployeeController.
            //    SubmitProof) — within the same 8-week window, not an
            //    unrelated/arbitrary date rule.
            // 2. A hard cap as a last-resort safety valve (same pattern as
            //    ReportsController.AuditLogLimit), in case active-task volume
            //    alone ever grows unreasonably large.
            //
            // _DashboardContent.cshtml computes every count (the header
            // count, each Kanban column's count) directly from this same
            // list — there is no separate, wider stats query elsewhere to
            // fall out of sync with, so what's filtered here is exactly
            // what's counted.
            const int RecentCompletedWindowDays = 56; // same 8 weeks as the Completion Trend
            const int MaxTasksShown = 500;
            var recentCompletedCutoff = TimeZoneHelper.PhilippineNow.AddDays(-RecentCompletedWindowDays);

            query = query.Where(t =>
                t.Status.Trim().ToLower() != TaskWorkflow.Completed ||
                db.TaskSubmissions.Any(s =>
                    s.TaskId == t.Id && s.Decision == "approved" &&
                    s.DecidedAt != null && s.DecidedAt >= recentCompletedCutoff));

            var tasks = await query
                .OrderByDescending(t => t.CreatedAt)
                .Take(MaxTasksShown)
                .ToListAsync();

            return tasks;
        }
    }
}
