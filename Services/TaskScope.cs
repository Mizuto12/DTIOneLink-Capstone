using System.Linq.Expressions;
using DTIOneLink.Models;

namespace DTIOneLink.Services
{
    // The one rule for which tasks a division Admin/Supervisor SEES, shared by
    // the Admin Dashboard (tiles, ledger, deadlines calendar), Task
    // Management's list and the full task calendar. Change it here only.
    //
    // Visibility is not permission to change a task: editing, reviewing and
    // deleting are still decided by TasksController.IsWithinTaskScope,
    // IsWithinMainTaskScope and CanReviewSubmission.
    //
    // SuperAdmin (office-wide) and Employee (own assignments only) have their
    // own rules and do not use this.
    public static class TaskScope
    {
        public static Expression<Func<TaskItem, bool>> VisibleToDivisionManager(string? department, int? userId)
        {
            // -1 matches no user, so a missing id can never match a task that
            // simply has no Responsible Admin.
            var viewer = userId ?? -1;

            return t =>
                // The Admin's division: the task's own OwningDepartment, else
                // its parent Main Task's, else (legacy rows with neither) any
                // assignee's department.
                (t.OwningDepartment != null && t.OwningDepartment == department) ||
                (t.OwningDepartment == null && t.ParentTask != null && t.ParentTask.OwningDepartment == department) ||
                (t.OwningDepartment == null && (t.ParentTask == null || t.ParentTask.OwningDepartment == null) &&
                    t.Assignments.Any(a => a.User != null && a.User.Department == department)) ||
                // From any division: personally assigned to this Admin...
                t.Assignments.Any(a => a.UserId == viewer) ||
                // ...or this Admin is the Responsible Admin of the task, or of
                // the Main Task it belongs to.
                (t.ResponsibleAdminUserId != null && t.ResponsibleAdminUserId == viewer) ||
                (t.ParentTask != null && t.ParentTask.ResponsibleAdminUserId != null &&
                    t.ParentTask.ResponsibleAdminUserId == viewer);
        }

        // TaskWorkflow.IsOverdue in a form the database can run, so a filtered
        // list holds exactly the tasks that show an Overdue badge. A due date
        // with no time means "by the end of that day"; otherwise the task is
        // overdue once the due time has passed. "now" is Philippine time.
        public static Expression<Func<TaskItem, bool>> Overdue(DateTime now)
        {
            var today = now.Date;
            return t => t.Status != TaskWorkflow.Completed &&
                (t.DueDate < today || (t.DueDate > today && t.DueDate <= now));
        }

        // The opposite of the due-date half of Overdue, for filters on the
        // other statuses.
        public static Expression<Func<TaskItem, bool>> NotPastDue(DateTime now)
        {
            var today = now.Date;
            return t => t.DueDate == today || t.DueDate > now;
        }
    }
}
