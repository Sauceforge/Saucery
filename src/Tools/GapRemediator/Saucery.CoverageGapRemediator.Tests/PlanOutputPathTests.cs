using Shouldly;

namespace Saucery.CoverageGapRemediator.Tests;

public sealed class PlanOutputPathTests
{
    [Test]
    public void Plan_defaults_are_repository_relative_remediation_paths()
    {
        var options = Options.Parse([]);

        options.PlanJsonPath.ShouldBe(Path.Combine("docs", "remediation", "saucery-platform-remediation-plan.json"));
        options.PlanMarkdownPath.ShouldBe(Path.Combine("docs", "remediation", "saucery-platform-remediation-plan.md"));
        Path.IsPathRooted(options.PlanJsonPath).ShouldBeFalse();
        Path.IsPathRooted(options.PlanMarkdownPath).ShouldBeFalse();
    }

    [Test]
    public void Explicit_plan_paths_still_override_the_defaults()
    {
        var options = Options.Parse(["--plan-json", "custom/plan.json", "--plan-markdown", "custom/plan.md"]);

        options.PlanJsonPath.ShouldBe("custom/plan.json");
        options.PlanMarkdownPath.ShouldBe("custom/plan.md");
    }

    [Test]
    public async Task Plan_writer_creates_the_new_output_directory()
    {
        using var repo = new FixtureRepository();
        var options = Options.Parse([]);
        var jsonPath = Path.Combine(repo.Root, options.PlanJsonPath);
        var markdownPath = Path.Combine(repo.Root, options.PlanMarkdownPath);
        var plan = new RemediationPlan(repo.Root, Path.Combine(repo.Root, options.ReportPath), DateTimeOffset.UtcNow, []);

        await PlanWriter.WriteAsync(plan, jsonPath, markdownPath);

        File.Exists(jsonPath).ShouldBeTrue();
        File.Exists(markdownPath).ShouldBeTrue();
        File.Exists(Path.Combine(repo.Root, Path.GetFileName(jsonPath))).ShouldBeFalse();
        File.Exists(Path.Combine(repo.Root, Path.GetFileName(markdownPath))).ShouldBeFalse();
    }
}
