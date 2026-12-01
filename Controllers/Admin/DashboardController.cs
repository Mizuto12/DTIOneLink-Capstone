using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using DTIOneLink.Data;
using DTIOneLink.Models;
using DTIOneLink.Filters;
using DTIOneLink.Security;
using DTIOneLink.Services;

namespace DTIOneLink.Controllers
{
    public class DashboardController : Controller
    {
        private readonly AppDbContext _context;

        public DashboardController(AppDbContext context)
        {
            _context = context;
        }

        [HttpGet]
        [RequireLogin]
        public async Task<IActionResult> AdminDashboard()
        {
            var userId = HttpContext.Session.GetInt32("UserId");

            var userRole = HttpContext.Session.GetString("UserRole");
            var isDepartmentElevated = string.Equals(userRole, "Admin", StringComparison.OrdinalIgnoreCase)
                || string.Equals(userRole, "Supervisor", StringComparison.OrdinalIgnoreCase);

            // Office-wide (SuperAdmin) is its own permission check, same as
            // TasksController/DashboardController.Details — never granted by
            // the Admin/Supervisor role-string check above.
            var isOfficeWide = RolePermissions.Has(userRole, Permissions.ManageOfficeWideTasks);

            var tasks = await LedgerTasks.ForViewerAsync(
                _context, isOfficeWide, isDepartmentElevated,
                HttpContext.Session.GetString("UserDepartment"), userId);

            return View(tasks);
        }

        // GET: /Dashboard/GetCompletionTrend — weekly count of approved
        // submissions over the last 8 weeks, scoped the same way as
        // AdminDashboard (own work / own division / office-wide). Backs the
        // "Completion Trend" widget on all three dashboards.
        [HttpGet]
        [RequireLogin]
        public async Task<IActionResult> GetCompletionTrend()
        {
            var userId = HttpContext.Session.GetInt32("UserId");
            var userRole = HttpContext.Session.GetString("UserRole");
            var isDepartmentElevated = string.Equals(userRole, "Admin", StringComparison.OrdinalIgnoreCase)
                || string.Equals(userRole, "Supervisor", StringComparison.OrdinalIgnoreCase);
            var isOfficeWide = RolePermissions.Has(userRole, Permissions.ManageOfficeWideTasks);

            const int WeekCount = 8;
            var today = TimeZoneHelper.PhilippineToday;
            var daysSinceMonday = ((int)today.DayOfWeek + 6) % 7; // Sunday=0 -> 6, Monday=1 -> 0, ...
            var currentWeekStart = today.AddDays(-daysSinceMonday);
            var rangeStart = currentWeekStart.AddDays(-7 * (WeekCount - 1));

            IQueryable<TaskSubmission> query = _context.TaskSubmissions
                .AsNoTracking()
                .Include(s => s.TaskAssignment).ThenInclude(a => a!.User)
                .Include(s => s.Task).ThenInclude(t => t!.ParentTask)
                .Where(s => s.Decision == "approved" && s.DecidedAt != null
                    // One extra day of slack: DecidedAt is UTC, rangeStart is a
                    // Philippine-local date, and PH is ahead of UTC — exact
                    // week bucketing happens below, in local time, after this
                    // coarse SQL-side filter.
                    && s.DecidedAt!.Value >= rangeStart.AddDays(-1));

            string scopeLabel;
            if (isOfficeWide)
            {
                scopeLabel = "Office-wide";
            }
            else if (isDepartmentElevated)
            {
                var department = HttpContext.Session.GetString("UserDepartment");
                // The shared division rule (TaskScope), as on the dashboard
                // tiles and Reports. A viewer without an id gets -1 inside it.
                var visibleTaskIds = _context.TaskItems
                    .Where(TaskScope.VisibleToDivisionManager(department, userId))
                    .Select(t => t.Id);
                query = query.Where(s => visibleTaskIds.Contains(s.TaskId));
                scopeLabel = department ?? "Your division";
            }
            else
            {
                query = query.Where(s => s.TaskAssignment != null && s.TaskAssignment.UserId == userId);
                scopeLabel = "You";
            }

            var decidedAtTimes = await query.Select(s => s.DecidedAt!.Value).ToListAsync();

            var weeks = new List<CompletionTrendWeek>();
            for (var i = 0; i < WeekCount; i++)
            {
                var weekStart = rangeStart.AddDays(7 * i);
                var weekEnd = weekStart.AddDays(7);
                var count = decidedAtTimes.Count(d =>
                {
                    var local = TimeZoneHelper.ToPhilippineTime(d).Date;
                    return local >= weekStart && local < weekEnd;
                });
                weeks.Add(new CompletionTrendWeek { WeekStart = weekStart, Count = count });
            }

            return Json(new CompletionTrendViewModel { ScopeLabel = scopeLabel, Weeks = weeks });
        }

        [HttpGet]
        [RequirePermission(Permissions.ViewOfficeWideSummaries)]
        public async Task<IActionResult> SuperAdminDashboard()
        {
            // Only live work is shown: everything unfinished, plus work
            // approved in the last 8 weeks (WorkBoard — the same rule Task
            // Management uses for a board column's link). No row cap, so every
            // count is complete; the board itself shows a few cards a column.
            var recentCompletedCutoff = TimeZoneHelper.PhilippineNow.AddDays(-WorkBoard.CompletedWindowDays);

            var (workItems, tasksById) = await WorkBoard.LoadAsync(_context, recentCompletedCutoff);
            static bool IsStatus(DashboardAssignmentSummary item, string status) => item.Status == status;
            static bool IsOverdue(DashboardAssignmentSummary item) => item.IsOverdue;
            static bool IsAtRisk(DashboardAssignmentSummary item) => item.IsAtRisk;

            var vm = new SuperAdminDashboardViewModel
            {
                WorkItems = workItems,
                TodoCount = workItems.Count(i => IsStatus(i, TaskWorkflow.Pending)),
                InProgressCount = workItems.Count(i => IsStatus(i, TaskWorkflow.InProgress)),
                ForReviewCount = workItems.Count(i => IsStatus(i, TaskWorkflow.ForReview)),
                ReturnedForCorrectionCount = workItems.Count(i => IsStatus(i, TaskWorkflow.ReturnedForCorrection)),
                CompletedCount = workItems.Count(i => IsStatus(i, TaskWorkflow.Completed)),
                OverdueItems = workItems.Where(IsOverdue).OrderBy(i => i.DueDate).ToList(),
                AtRiskCount = workItems.Count(IsAtRisk),
            };

            vm.EmployeeWorkloads = workItems
                .GroupBy(i => i.AssigneeName)
                .Select(g =>
                {
                    var total = g.Count();
                    var completed = g.Count(i => IsStatus(i, TaskWorkflow.Completed));
                    return new EmployeeWorkloadSummary
                    {
                        FullName = g.Key,
                        // A person's tasks can span divisions (e.g. a cross-department
                        // directive); show whichever division most of their work belongs to.
                        Division = g.GroupBy(i => i.Division)
                            .OrderByDescending(dg => dg.Count())
                            .Select(dg => dg.Key)
                            .FirstOrDefault() ?? string.Empty,
                        TotalAssigned = total,
                        ToDo = g.Count(i => IsStatus(i, TaskWorkflow.Pending)),
                        InProgress = g.Count(i => IsStatus(i, TaskWorkflow.InProgress)),
                        ForReview = g.Count(i => IsStatus(i, TaskWorkflow.ForReview)),
                        ReturnedForCorrection = g.Count(i => IsStatus(i, TaskWorkflow.ReturnedForCorrection)),
                        Completed = completed,
                        Overdue = g.Count(IsOverdue),
                        AtRisk = g.Count(IsAtRisk),
                    };
                })
                .OrderByDescending(w => w.TotalAssigned)
                .ToList();

            // The counts above are per person. Overdue TASKS and the deadlines
            // calendar are per task, from the tasks themselves, so they agree
            // with Task Management's list and calendar: a task nobody is
            // assigned to, or one only some people have finished, still counts.
            vm.OverdueTaskIds = await _context.TaskItems
                .Where(TaskScope.Overdue(TimeZoneHelper.PhilippineNow))
                .Select(t => t.Id)
                .ToListAsync();

            // Every unfinished task, plus those completed in the same recent
            // window as above. No row cap: a cap could drop overdue tasks.
            var recentlyApproved = (await _context.TaskSubmissions
                .Where(s => s.Decision == "approved" && s.DecidedAt != null && s.DecidedAt >= recentCompletedCutoff)
                .Select(s => s.TaskId)
                .ToListAsync()).ToHashSet();
            vm.CalendarTasks = tasksById.Values
                .Where(t => TaskWorkflow.Normalize(t.Status) != TaskWorkflow.Completed || recentlyApproved.Contains(t.Id))
                .OrderBy(t => t.DueDate).ThenBy(t => t.Id)
                .Select(t => new DashboardCalendarTask(
                    t.Id, t.TaskName,
                    t.ParentTaskId is int parentId ? tasksById.GetValueOrDefault(parentId)?.TaskName : null,
                    t.DueDate, t.Status, t.Priority))
                .ToList();

            // Explicit path: the view lives at Views/SuperAdmin.cshtml, not the
            // conventional Views/Dashboard/SuperAdminDashboard.cshtml location.
            return View("~/Views/SuperAdmin.cshtml", vm);
        }

        [HttpGet]
        [RequireLogin]
        public async Task<IActionResult> Details(int id)
        {
            var userId = HttpContext.Session.GetInt32("UserId");

            var userRole = HttpContext.Session.GetString("UserRole");
            var isDepartmentElevated = string.Equals(userRole, "Admin", StringComparison.OrdinalIgnoreCase)
                || string.Equals(userRole, "Supervisor", StringComparison.OrdinalIgnoreCase);

            // Office-wide (SuperAdmin) is a separate check from the
            // department-elevated one above — granted only by
            // ManageOfficeWideTasks, never by adding "SuperAdmin" to the
            // Admin/Supervisor role list.
            var isOfficeWide = RolePermissions.Has(userRole, Permissions.ManageOfficeWideTasks);

            IQueryable<TaskItem> query = _context.TaskItems
                // The detail page is read-only, so avoid change-tracker work.
                .AsNoTracking()
                .Include(t => t.Assignee)
                .Include(t => t.CreatedBy)
                .Include(t => t.Activities).ThenInclude(a => a.PerformedBy)
                .Include(t => t.Activities).ThenInclude(a => a.RelatedSubmission)
                .Include(t => t.Comments).ThenInclude(c => c.Author)
                // Needed by the Details view to find the viewer's own
                // assignment for the progress slider, and to show the
                // checklist and latest submission.
                .Include(t => t.Assignments).ThenInclude(a => a.User)
                .Include(t => t.Assignments).ThenInclude(a => a.ChecklistItems)
                .Include(t => t.Submissions)
                // Activities and Comments are independent collections. Split
                // them to prevent a JOIN from multiplying their rows.
                .AsSplitQuery();

            query = query.Include(t => t.ParentTask);

            TaskItem? task;
            if (isOfficeWide)
            {
                task = await query.FirstOrDefaultAsync(t => t.Id == id);
            }
            else if (isDepartmentElevated)
            {
                // Same effective-department priority as AdminDashboard/
                // TasksController — previously this only checked the legacy
                // assignee-department fallback, so it could wrongly 404 an
                // in-department subtask with an out-of-department assignee
                // (edge case), and had no OwningDepartment check at all.
                //
                // The assignment check below is just as important: it's what
                // GetAccessibleTaskAsync checks FIRST, and this page was
                // missing it entirely — a department-elevated Admin who is
                // personally assigned to a Direct Admin / Whole Office Main
                // Task (own TaskAssignment row, no department check needed)
                // got 404'd here if the department match below didn't line
                // up for any reason, even though they could already open the
                // same task from Task Management.
                var department = HttpContext.Session.GetString("UserDepartment");
                // The Responsible Admin bypass matches TasksController's
                // IsWithinTaskScope: a directive handed to this Admin across
                // departments must still open here, or they can't correct a
                // returned assignee's progress.
                task = await query.FirstOrDefaultAsync(t => t.Id == id &&
                    (t.Assignments.Any(a => a.UserId == userId) ||
                     (t.ResponsibleAdminUserId != null && t.ResponsibleAdminUserId == userId) ||
                     (t.ParentTask != null && t.ParentTask.ResponsibleAdminUserId != null && t.ParentTask.ResponsibleAdminUserId == userId) ||
                     (t.OwningDepartment != null && t.OwningDepartment == department) ||
                     (t.OwningDepartment == null && t.ParentTask != null && t.ParentTask.OwningDepartment == department) ||
                     (t.OwningDepartment == null && (t.ParentTask == null || t.ParentTask.OwningDepartment == null) &&
                        t.Assignments.Any(a => a.User != null && a.User.Department == department))));
            }
            else
            {
                task = await query.FirstOrDefaultAsync(t => t.Id == id && t.Assignments.Any(a => a.UserId == userId));
            }

            if (task == null)
            {
                return NotFound();
            }

            return View("~/Views/Employee/Details.cshtml", task);
        }
    }
}
