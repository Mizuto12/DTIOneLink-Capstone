using DTIOneLink.Controllers;
using DTIOneLink.Data;
using DTIOneLink.Models;
using DTIOneLink.Services;
using DTIOneLink.Tests.TestDoubles;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace DTIOneLink.Tests;

// System-level coverage for EmployeeController.SubmitProof's real upload
// path: a file renamed to claim an extension its real contents don't match
// must be rejected by the controller itself (the real multipart/form-data
// path, via a real IFormFile), not just by the pure ProofFileValidator
// function (already covered at the unit level by UT-FILE-01) — this is the
// real controller path TC-FILE-010 in docs/testing/four-levels-of-testing.md
// names as still needing automation. No file is ever written to disk here:
// SubmitProof only touches the filesystem after validation passes.
public class EmployeeControllerSubmitProofTests
{
    private static readonly byte[] JpgHeader = { 0xFF, 0xD8, 0xFF, 0x00, 0x00, 0x00, 0x00, 0x00 };

    private static IFormFile MakeFile(byte[] content, string fileName) =>
        new FormFile(new MemoryStream(content), 0, content.Length, "file", fileName);

    private static (AppDbContext Context, TaskItem Task, User Employee) Seed()
    {
        var context = InMemoryDbContextFactory.Create();

        var employee = new User { Username = "emp", PasswordHash = "x", FullName = "Employee One", Role = "Employee", Department = "BDD" };
        context.Users.Add(employee);
        context.SaveChanges();

        var task = new TaskItem { TaskName = "Task", Description = "d", DueDate = DateTime.UtcNow.AddDays(5) };
        context.TaskItems.Add(task);
        context.SaveChanges();

        // Status pending/in-progress (eligible to submit) and Progress at
        // the 80% threshold, so the only reason this gets refused is the
        // file content/extension mismatch — not an earlier gate.
        context.TaskAssignments.Add(new TaskAssignment { TaskId = task.Id, UserId = employee.Id, Status = TaskWorkflow.InProgress, Progress = 80 });
        context.SaveChanges();

        return (context, task, employee);
    }

    private static EmployeeController BuildController(AppDbContext context, int userId)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Features.Set<ISessionFeature>(new FakeSessionFeature());
        httpContext.Session.SetString("UserRole", "Employee");
        httpContext.Session.SetInt32("UserId", userId);

        var config = new ConfigurationBuilder().Build();
        var controller = new EmployeeController(
            context,
            new TaskAssignmentService(context),
            new NotificationService(context, config, NullLogger<NotificationService>.Instance),
            NullLogger<EmployeeController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext },
            TempData = new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(httpContext, new FakeTempDataProvider()),
        };
        return controller;
    }

    [Fact]
    public async Task SubmitProof_FileContentsDontMatchExtension_IsRejectedAndNoSubmissionIsCreated()
    {
        var (context, task, employee) = Seed();
        var controller = BuildController(context, employee.Id);

        var result = await controller.SubmitProof(new ProofSubmissionViewModel
        {
            Id = task.Id,
            ProofFile = MakeFile(JpgHeader, "proof.pdf"), // real JPEG bytes, claims to be a PDF
            Remarks = "Finished the report",
        });

        Assert.IsType<ViewResult>(result);
        Assert.False(controller.ModelState.IsValid);
        Assert.Empty(context.TaskSubmissions);
        var assignment = context.TaskAssignments.Single();
        Assert.Equal(TaskWorkflow.InProgress, assignment.Status); // unchanged — never reached ForReview
    }

    [Fact]
    public async Task SubmitProof_GenuinePdf_Succeeds()
    {
        var (context, task, employee) = Seed();
        var controller = BuildController(context, employee.Id);
        byte[] pdfHeader = { 0x25, 0x50, 0x44, 0x46, 0x00, 0x00, 0x00, 0x00 };

        var result = await controller.SubmitProof(new ProofSubmissionViewModel
        {
            Id = task.Id,
            ProofFile = MakeFile(pdfHeader, "proof.pdf"),
            Remarks = "Finished the report",
        });

        Assert.IsType<RedirectToActionResult>(result);
        Assert.Single(context.TaskSubmissions);
        var assignment = context.TaskAssignments.Single();
        Assert.Equal(TaskWorkflow.ForReview, assignment.Status);
    }

    [Fact]
    public async Task SubmitProof_RequiresReviewFalse_CompletesDirectlyWithoutForReview()
    {
        var (context, task, employee) = Seed();
        task.RequiresReview = false;
        await context.SaveChangesAsync();
        var controller = BuildController(context, employee.Id);
        byte[] pdfHeader = { 0x25, 0x50, 0x44, 0x46, 0x00, 0x00, 0x00, 0x00 };

        var result = await controller.SubmitProof(new ProofSubmissionViewModel
        {
            Id = task.Id,
            ProofFile = MakeFile(pdfHeader, "proof.pdf"),
            Remarks = "Finished the report",
        });

        Assert.IsType<RedirectToActionResult>(result);
        var assignment = context.TaskAssignments.Single();
        Assert.Equal(TaskWorkflow.Completed, assignment.Status);
        Assert.Equal(100, assignment.Progress);

        var submission = context.TaskSubmissions.Single();
        Assert.Equal("approved", submission.Decision);
        Assert.Null(submission.ValidatedByUserId); // no Admin ever decided this one
        Assert.NotNull(submission.DecidedAt);

        var reloadedTask = context.TaskItems.Single(t => t.Id == task.Id);
        Assert.Equal(TaskWorkflow.Completed, reloadedTask.Status);
    }

    [Fact]
    public async Task SubmitProof_RequiresReviewFalseButResubmittingAfterReturn_StillGoesToForReview()
    {
        // An Admin already engaged with this submission once (that's how it
        // got returned), so a resubmission always goes back through review
        // regardless of RequiresReview — TaskWorkflow.AllowedTransitions has
        // no ReturnedForCorrection -> Completed edge, so this falls through
        // to the normal ForReview path automatically.
        var (context, task, employee) = Seed();
        task.RequiresReview = false;
        var assignment = context.TaskAssignments.Single();
        assignment.Status = TaskWorkflow.ReturnedForCorrection;
        await context.SaveChangesAsync();
        var controller = BuildController(context, employee.Id);
        byte[] pdfHeader = { 0x25, 0x50, 0x44, 0x46, 0x00, 0x00, 0x00, 0x00 };

        await controller.SubmitProof(new ProofSubmissionViewModel
        {
            Id = task.Id,
            ProofFile = MakeFile(pdfHeader, "proof.pdf"),
            Remarks = "Fixed it",
        });

        var reloadedAssignment = context.TaskAssignments.Single();
        Assert.Equal(TaskWorkflow.ForReview, reloadedAssignment.Status);
        var submission = context.TaskSubmissions.Single();
        Assert.Null(submission.Decision);
    }

    [Fact]
    public async Task SubmitProof_EnteringForReview_SetsReviewDueDateFromTheReviewWindow()
    {
        var (context, task, employee) = Seed();
        var controller = BuildController(context, employee.Id);
        byte[] pdfHeader = { 0x25, 0x50, 0x44, 0x46, 0x00, 0x00, 0x00, 0x00 };

        var before = DateTime.UtcNow;
        await controller.SubmitProof(new ProofSubmissionViewModel
        {
            Id = task.Id,
            ProofFile = MakeFile(pdfHeader, "proof.pdf"),
            Remarks = "Finished the report",
        });
        var after = DateTime.UtcNow;

        var submission = context.TaskSubmissions.Single();
        var reloaded = context.TaskItems.Single(t => t.Id == task.Id);

        Assert.NotNull(reloaded.ReviewDueDate);
        Assert.Equal(submission.SubmittedAt + TaskWorkflow.ReviewWindow, reloaded.ReviewDueDate!.Value);
        // Sanity check this is actually "now plus the window", not some
        // stale or default value — bounded by the call's own wall-clock span.
        Assert.InRange(reloaded.ReviewDueDate!.Value, before + TaskWorkflow.ReviewWindow, after + TaskWorkflow.ReviewWindow);
    }

    // ---------- Task Result field (2026-11-02) ----------

    [Fact]
    public async Task SubmitProof_WithResult_IsSavedOnTheSubmission()
    {
        var (context, task, employee) = Seed();
        var controller = BuildController(context, employee.Id);
        byte[] pdfHeader = { 0x25, 0x50, 0x44, 0x46, 0x00, 0x00, 0x00, 0x00 };

        await controller.SubmitProof(new ProofSubmissionViewModel
        {
            Id = task.Id,
            ProofFile = MakeFile(pdfHeader, "proof.pdf"),
            Remarks = "Finished the report",
            Result = "25 MSMEs assisted during the business registration activity.",
        });

        var submission = context.TaskSubmissions.Single();
        Assert.Equal("25 MSMEs assisted during the business registration activity.", submission.Result);
        // Belongs to the right task and the right employee's own assignment —
        // not just saved somewhere.
        Assert.Equal(task.Id, submission.TaskId);
        Assert.Equal(context.TaskAssignments.Single(a => a.UserId == employee.Id).Id, submission.TaskAssignmentId);
    }

    [Fact]
    public async Task SubmitProof_WithoutResult_SavesAsNull()
    {
        var (context, task, employee) = Seed();
        var controller = BuildController(context, employee.Id);
        byte[] pdfHeader = { 0x25, 0x50, 0x44, 0x46, 0x00, 0x00, 0x00, 0x00 };

        await controller.SubmitProof(new ProofSubmissionViewModel
        {
            Id = task.Id,
            ProofFile = MakeFile(pdfHeader, "proof.pdf"),
            Remarks = "Finished the report",
            Result = null,
        });

        var submission = context.TaskSubmissions.Single();
        Assert.Null(submission.Result);
    }

    [Fact]
    public async Task SubmitProof_WhitespaceOnlyResult_SavesAsNull()
    {
        var (context, task, employee) = Seed();
        var controller = BuildController(context, employee.Id);
        byte[] pdfHeader = { 0x25, 0x50, 0x44, 0x46, 0x00, 0x00, 0x00, 0x00 };

        await controller.SubmitProof(new ProofSubmissionViewModel
        {
            Id = task.Id,
            ProofFile = MakeFile(pdfHeader, "proof.pdf"),
            Remarks = "Finished the report",
            Result = "   ",
        });

        var submission = context.TaskSubmissions.Single();
        Assert.Null(submission.Result);
    }

    [Fact]
    public async Task SubmitProof_TwoAssigneesSubmitSeparately_EachKeepsTheirOwnResult()
    {
        var (context, task, employee1) = Seed();
        var employee2 = new User { Username = "emp2", PasswordHash = "x", FullName = "Employee Two", Role = "Employee", Department = "BDD" };
        context.Users.Add(employee2);
        context.SaveChanges();
        context.TaskAssignments.Add(new TaskAssignment { TaskId = task.Id, UserId = employee2.Id, Status = TaskWorkflow.InProgress, Progress = 80 });
        context.SaveChanges();
        byte[] pdfHeader = { 0x25, 0x50, 0x44, 0x46, 0x00, 0x00, 0x00, 0x00 };

        var controller1 = BuildController(context, employee1.Id);
        await controller1.SubmitProof(new ProofSubmissionViewModel
        {
            Id = task.Id,
            ProofFile = MakeFile(pdfHeader, "proof1.pdf"),
            Remarks = "Covered Biñan",
            Result = "87 loan applications, 25 approved.",
        });

        var controller2 = BuildController(context, employee2.Id);
        await controller2.SubmitProof(new ProofSubmissionViewModel
        {
            Id = task.Id,
            ProofFile = MakeFile(pdfHeader, "proof2.pdf"),
            Remarks = "Covered Pagsanjan",
            Result = "152 loan applications, 88 approved.",
        });

        Assert.Equal(2, context.TaskSubmissions.Count());
        var assignment1 = context.TaskAssignments.Single(a => a.UserId == employee1.Id);
        var assignment2 = context.TaskAssignments.Single(a => a.UserId == employee2.Id);
        var submission1 = context.TaskSubmissions.Single(s => s.TaskAssignmentId == assignment1.Id);
        var submission2 = context.TaskSubmissions.Single(s => s.TaskAssignmentId == assignment2.Id);

        Assert.Equal("87 loan applications, 25 approved.", submission1.Result);
        Assert.Equal("152 loan applications, 88 approved.", submission2.Result);
        // Neither submission's Result leaked into or overwrote the other's.
        Assert.NotEqual(submission1.Result, submission2.Result);
    }
}
