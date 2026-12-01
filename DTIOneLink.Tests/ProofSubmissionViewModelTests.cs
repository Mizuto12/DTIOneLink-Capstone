using System.ComponentModel.DataAnnotations;
using DTIOneLink.Models;

namespace DTIOneLink.Tests;

// Task Result field (2026-11-02, panelist-adjacent request): direct
// DataAnnotations validation coverage for ProofSubmissionViewModel.Result.
// Unlike Remarks (exercised only indirectly through full save/reject
// behavior in EmployeeControllerSubmitProofTests), Result's StringLength
// boundary is tested here in isolation, since a unit test calling the
// controller action directly never runs ASP.NET Core's own model-binding
// validation pipeline — Validator.TryValidateObject is the standard way to
// exercise a DataAnnotations attribute without spinning one up.
public class ProofSubmissionViewModelTests
{
    private static ProofSubmissionViewModel ValidModel(string? result) => new()
    {
        Id = 1,
        ProofFile = null, // not under test here — Result's own attribute doesn't depend on it
        Remarks = "Finished the report",
        Result = result,
    };

    private static bool TryValidate(ProofSubmissionViewModel model, out List<ValidationResult> results)
    {
        results = new List<ValidationResult>();
        var context = new ValidationContext(model) { MemberName = nameof(ProofSubmissionViewModel.Result) };
        return Validator.TryValidateProperty(model.Result, context, results);
    }

    [Fact]
    public void Result_ValidShortText_PassesValidation()
    {
        var model = ValidModel("25 MSMEs assisted during the business registration activity.");

        var ok = TryValidate(model, out var errors);

        Assert.True(ok);
        Assert.Empty(errors);
    }

    [Fact]
    public void Result_QualitativeTextWithNoNumbers_PassesValidation()
    {
        var model = ValidModel("Completed coordination meeting with six industry cluster representatives.");

        var ok = TryValidate(model, out var errors);

        Assert.True(ok);
        Assert.Empty(errors);
    }

    [Fact]
    public void Result_ExactlyFiveHundredCharacters_PassesValidation()
    {
        var model = ValidModel(new string('a', 500));

        var ok = TryValidate(model, out var errors);

        Assert.True(ok);
        Assert.Empty(errors);
    }

    [Fact]
    public void Result_FiveHundredOneCharacters_FailsValidation()
    {
        var model = ValidModel(new string('a', 501));

        var ok = TryValidate(model, out var errors);

        Assert.False(ok);
        Assert.Contains(errors, e => e.ErrorMessage == "Result must be 500 characters or fewer.");
    }

    [Fact]
    public void Result_Null_PassesValidation()
    {
        // Optional field — a task with no measurable outcome must still be submittable.
        var model = ValidModel(null);

        var ok = TryValidate(model, out var errors);

        Assert.True(ok);
        Assert.Empty(errors);
    }

    [Fact]
    public void Result_EmptyString_PassesValidation()
    {
        var model = ValidModel("");

        var ok = TryValidate(model, out var errors);

        Assert.True(ok);
        Assert.Empty(errors);
    }
}
