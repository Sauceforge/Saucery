using System.Xml.Linq;
using Saucery.NuGet.Pipeline.Planning;

namespace Saucery.NuGet.Tests;

public sealed class UpdatePlanningTests {
    [Fact]
    public async Task SharedCentralUpdatesBumpEveryConsumerExactlyOnce() {
        using var repo = new PlanningTestRepository();
        repo.Central("", ("NuGet.Versioning", "8.0.0"), ("System.CommandLine", "3.0.0"));
        var a = repo.Project("Saucery.Core", "4.10.34", "NuGet.Versioning");
        var b = repo.Project("Saucery.NuGet", "1.0.21", "NuGet.Versioning", "System.CommandLine");
        repo.Project("Unrelated", "2.0.0");
        repo.Configure(new ProjectVersionPolicy("Saucery.Core", true), new ProjectVersionPolicy("Saucery.NuGet", true), new ProjectVersionPolicy("Unrelated", true));
        var source = new PlanningFakeVersions().Add("NuGet.Versioning", "8.0.0", "8.0.1", "8.0.2").Add("System.CommandLine", "3.0.0", "3.0.1");
        var plan = await repo.Plan(source);
        Assert.Equal(2, plan.Dependencies.Count);
        Assert.Equal(2, plan.Projects.Count);
        Assert.Equal("1.0.22", plan.Projects.Single(x => x.Project == b).NewVersion);
        Assert.Equal("4.10.35", plan.Projects.Single(x => x.Project == a).NewVersion);
        Assert.Equal(1, source.Calls["NuGet.Versioning"]);
        Assert.Equal("8.0.0", repo.ReadVersion("Directory.Packages.props", "NuGet.Versioning"));
        UpdatePlanExecutor.Execute(plan, ct: TestContext.Current.CancellationToken);
        Assert.Equal("8.0.1", repo.ReadVersion("Directory.Packages.props", "NuGet.Versioning"));
        Assert.Equal("1.0.22", repo.Own(b));
    }
    [Fact]
    public async Task MultipleUpdatesAndTwoFrameworksStillProduceOneBump() {
        using var repo = new PlanningTestRepository();
        repo.Central("", ("A", "1.0.0"), ("B", "2.0.0"));
        var p = repo.Project("Tool", "1.0.0", "A", "B");
        repo.Edit(p, d => { var tf = d.Descendants("TargetFramework").Single(); tf.Name = "TargetFrameworks"; tf.Value = "net10.0;net11.0"; });
        repo.Configure(new ProjectVersionPolicy("Tool", true));
        var plan = await repo.Plan(new PlanningFakeVersions().Add("A", "1.1.0").Add("B", "2.1.0"));
        var item = Assert.Single(plan.Projects); Assert.Equal("1.0.1", item.NewVersion);
    }
    [Fact]
    public async Task SeparateCentralFilesDoNotCrossAttributeIdenticalPackageIds() {
        using var repo = new PlanningTestRepository();
        repo.Central("One", ("A", "1.0.0")); repo.Central("Two", ("A", "2.0.0"));
        var a = repo.Project("One/A", "1.0.0", "A");
        repo.Project("Two/B", "1.0.0", "A");
        repo.Configure(new ProjectVersionPolicy("A", true), new ProjectVersionPolicy("B", true));
        var plan = await repo.Plan(new PlanningFakeVersions().Add("A", "1.0.0", "1.1.0", "2.0.0"));
        Assert.Equal(a, Assert.Single(plan.Projects).Project);
        Assert.Single(plan.Dependencies);
    }
    [Fact]
    public async Task OverrideDoesNotInheritCentralVersionChange() {
        using var repo = new PlanningTestRepository();
        repo.Central("", ("A", "1.0.0"));
        var a = repo.Project("Tool", "1.0.0", "A");
        repo.Edit(a, d => d.Descendants("PackageReference").Single().SetAttributeValue("VersionOverride", "2.0.0"));
        repo.Configure(new ProjectVersionPolicy("Tool", true));
        var plan = await repo.Plan(new PlanningFakeVersions().Add("A", "1.0.0", "1.1.0", "2.0.0"));
        Assert.Single(plan.Dependencies); Assert.Empty(plan.Projects);
    }
    [Fact]
    public async Task SyncPrecedesBumpAndUsesUpdatedCentralVersion() {
        using var repo = new PlanningTestRepository();
        repo.Central("", ("Framework", "4.0.0"));
        repo.Project("Adapter", "4.0.0", "Framework");
        repo.Configure(new ProjectVersionPolicy("Adapter", true, "Framework"));
        var plan = await repo.Plan(new PlanningFakeVersions().Add("Framework", "4.1.0"));
        Assert.Equal("4.1.0", Assert.Single(plan.Projects).NewVersion);
    }
    [Fact]
    public async Task SyncUsesPlannedReferencedProjectVersionIndependentOfOrder() {
        using var repo = new PlanningTestRepository();
        repo.Central("", ("A", "1.0.0"));
        var downstream = repo.Project("AAdapter", "1.0.0");
        var upstream = repo.Project("ZCore", "1.0.0", "A");
        repo.Edit(downstream, d => d.Root!.Add(new XElement("ItemGroup", new XElement("ProjectReference", new XAttribute("Include", "../ZCore/ZCore.csproj")))));
        repo.Configure(new ProjectVersionPolicy("AAdapter", false, "ZCore"), new ProjectVersionPolicy("ZCore", true));
        var plan = await repo.Plan(new PlanningFakeVersions().Add("A", "1.1.0"));
        Assert.Equal("1.0.1", plan.Projects.Single(p => p.Project == downstream).NewVersion);
        Assert.Equal("1.0.1", plan.Projects.Single(p => p.Project == upstream).NewVersion);
    }
    [Fact]
    public async Task SyncPrefersReferencedProjectOverStaleCentralEntryForSameId() {
        using var repo = new PlanningTestRepository();
        // ZCore is also listed centrally (as for a project consuming the published package).
        repo.Central("", ("A", "1.0.0"), ("ZCore", "1.0.0"));
        var downstream = repo.Project("AAdapter", "1.0.0");
        var upstream = repo.Project("ZCore", "1.0.0", "A");
        repo.Edit(downstream, d => d.Root!.Add(new XElement("ItemGroup", new XElement("ProjectReference", new XAttribute("Include", "../ZCore/ZCore.csproj")))));
        repo.Configure(new ProjectVersionPolicy("AAdapter", false, "ZCore"), new ProjectVersionPolicy("ZCore", true));
        var plan = await repo.Plan(new PlanningFakeVersions().Add("A", "1.1.0"));
        Assert.Equal("1.0.1", plan.Projects.Single(p => p.Project == upstream).NewVersion);
        Assert.Equal("1.0.1", plan.Projects.Single(p => p.Project == downstream).NewVersion);
    }
    [Fact]
    public async Task SyncUsesExistingVersionWhenNoUpgradeAvailable() {
        using var repo = new PlanningTestRepository();
        repo.Central("", ("A", "2.0.0")); repo.Project("Tool", "1.0.0", "A");
        repo.Configure(new ProjectVersionPolicy("Tool", false, "A"));
        var plan = await repo.Plan(new PlanningFakeVersions().Add("A", "2.0.0"));
        Assert.Empty(plan.Dependencies); Assert.Equal("2.0.0", Assert.Single(plan.Projects).NewVersion);
    }
    [Fact]
    public async Task UnresolvedSyncDoesNotFallbackToBump() {
        using var repo = new PlanningTestRepository();
        repo.Central("", ("A", "1.0.0")); repo.Project("Tool", "1.0.0", "A");
        repo.Configure(new ProjectVersionPolicy("Tool", true, "Missing"));
        var plan = await repo.Plan(new PlanningFakeVersions().Add("A", "1.1.0"));
        Assert.Empty(plan.Projects); Assert.NotEmpty(plan.Warnings);
    }
    [Fact]
    public async Task DryRunAndPlanningAreReadOnly() {
        using var repo = new PlanningTestRepository();
        repo.Central("", ("A", "1.0.0")); var p = repo.Project("Tool", "1.0.0", "A"); repo.Configure(new ProjectVersionPolicy("Tool", true));
        var original = File.ReadAllBytes(p);
        var plan = await repo.Plan(new PlanningFakeVersions().Add("A", "1.1.0"));
        UpdatePlanExecutor.Execute(plan, true, TestContext.Current.CancellationToken);
        Assert.Equal(original, File.ReadAllBytes(p)); Assert.Equal("1.0.0", repo.ReadVersion("Directory.Packages.props", "A"));
    }
    [Fact]
    public async Task StaleSourcePreventsAnyWrites() {
        using var repo = new PlanningTestRepository();
        repo.Central("", ("A", "1.0.0")); var p = repo.Project("Tool", "1.0.0", "A"); repo.Configure(new ProjectVersionPolicy("Tool", true));
        var plan = await repo.Plan(new PlanningFakeVersions().Add("A", "1.1.0"));
        File.AppendAllText(p, "\n<!-- concurrent edit -->");
        Assert.Throws<InvalidOperationException>(() => UpdatePlanExecutor.Execute(plan, ct: TestContext.Current.CancellationToken));
        Assert.Equal("1.0.0", repo.ReadVersion("Directory.Packages.props", "A"));
    }
    [Fact]
    public async Task SecondRunAtCeilingDoesNotIncrementAgain() {
        using var repo = new PlanningTestRepository();
        repo.Central("", ("A", "1.0.0")); var p = repo.Project("Tool", "1.0.0", "A"); repo.Configure(new ProjectVersionPolicy("Tool", true));
        var source = new PlanningFakeVersions().Add("A", "1.0.0", "1.1.0");
        UpdatePlanExecutor.Execute(await repo.Plan(source), ct: TestContext.Current.CancellationToken);
        var again = await repo.Plan(source);
        Assert.Empty(again.Files); Assert.Equal("1.0.1", repo.Own(p));
    }
    [Fact]
    public async Task MostConservativeExplicitCentralCapWins() {
        using var repo = new PlanningTestRepository();
        repo.Central("", ("A", "1.0.0"));
        var a = repo.Project("One", "1.0.0", "A"); var b = repo.Project("Two", "1.0.0", "A");
        repo.Edit(a, d => d.Descendants("PackageReference").Single().SetAttributeValue("VersionsBehind", "0"));
        repo.Edit(b, d => d.Descendants("PackageReference").Single().SetAttributeValue("VersionsBehind", "2"));
        repo.Configure(new ProjectVersionPolicy("One", true), new ProjectVersionPolicy("Two", true));
        var plan = await repo.Plan(new PlanningFakeVersions().Add("A", "1.0.0", "1.1.0", "1.2.0"));
        Assert.Empty(plan.Dependencies); Assert.Empty(plan.Projects);
    }
    [Fact]
    public async Task ExclusionsAreCaseInsensitiveAndCombined() {
        using var repo = new PlanningTestRepository();
        repo.Central("", ("A", "1.0.0"), ("B", "1.0.0"), ("C", "1.0.0"));
        repo.Project("Tool", "1.0.0", "A", "B", "C");
        repo.Edit(repo.PathOf("Directory.Packages.props"), d => d.Root!.Add(new XElement("ItemGroup", new XElement("SauceryNuGetExcludePackage", new XAttribute("Include", "c")))));
        repo.Configure(new ToolConfiguration { ExcludePackages = ["b"], Projects = [new("Tool", true)] });
        var source = new PlanningFakeVersions().Add("A", "2.0.0").Add("B", "2.0.0").Add("C", "2.0.0");
        var plan = await repo.Plan(source, repo.Options with { ExcludePackages = ["a"] });
        Assert.Empty(plan.Dependencies); Assert.Empty(source.Calls);
    }
    [Fact]
    public async Task TraditionalVersionAndCentralVersionOverrideAreEditable() {
        using var repo = new PlanningTestRepository();
        repo.Central("Central", ("B", "1.0.0"));
        var a = repo.Project("Traditional", "1.0.0", "A");
        var b = repo.Project("Central/Tool", "1.0.0", "B");
        repo.Edit(a, d => d.Descendants("PackageReference").Single().SetAttributeValue("Version", "1.0.0"));
        repo.Edit(b, d => d.Descendants("PackageReference").Single().SetAttributeValue("VersionOverride", "2.0.0"));
        repo.Configure(new ProjectVersionPolicy("Traditional", true), new ProjectVersionPolicy("Tool", true));
        var plan = await repo.Plan(new PlanningFakeVersions().Add("A", "1.1.0").Add("B", "2.0.0", "2.1.0"));
        Assert.Equal(2, plan.Projects.Count);
        Assert.Contains(plan.Dependencies, x => x.Declaration.Key.Field == "VersionOverride" && x.NewVersion == "2.1.0");
    }
    [Fact]
    public async Task FilteredInvocationDoesNotConsumeUnrelatedCentralUpdate() {
        using var repo = new PlanningTestRepository();
        repo.Central("", ("A", "1.0.0"), ("B", "1.0.0"));
        repo.Project("One", "1.0.0", "A"); repo.Project("Two", "1.0.0", "B");
        var plan = await repo.Plan(new PlanningFakeVersions().Add("A", "2.0.0").Add("B", "2.0.0"), repo.Options with { Batch = false, Projects = ["One"], BumpOwnVersion = true });
        Assert.Equal("A", Assert.Single(plan.Dependencies).Declaration.Package);
    }
    [Fact]
    public async Task NetworkFailureDoesNotModifyFiles() {
        using var repo = new PlanningTestRepository();
        repo.Central("", ("A", "1.0.0"), ("B", "1.0.0")); repo.Project("Tool", "1.0.0", "A", "B"); repo.Configure(new ProjectVersionPolicy("Tool", true));
        var source = new PlanningFakeVersions { FailOn = "B" }; source.Add("A", "2.0.0");
        await Assert.ThrowsAsync<HttpRequestException>(() => repo.Plan(source));
        Assert.Equal("1.0.0", repo.ReadVersion("Directory.Packages.props", "A"));
    }
    [Fact]
    public async Task RealMsBuildEvaluatesTargetFrameworkConditions() {
        using var repo = new PlanningTestRepository();
        repo.Write("Directory.Packages.props", """
            <Project><PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>
              <ItemGroup Condition="'$(TargetFramework)' == 'net10.0'"><PackageVersion Include="A" Version="1.0.0" /></ItemGroup>
              <ItemGroup Condition="'$(TargetFramework)' == 'net11.0'"><PackageVersion Include="A" Version="2.0.0" /></ItemGroup>
            </Project>
            """);
        var project = repo.Project("Tool", "1.0.0", "A");
        repo.Edit(project, d => { var tf = d.Descendants("TargetFramework").Single(); tf.Name = "TargetFrameworks"; tf.Value = "net10.0;net11.0"; });
        repo.Configure(new ProjectVersionPolicy("Tool", true));
        var plan = await repo.Plan(new PlanningFakeVersions().Add("A", "1.0.0", "1.1.0", "2.0.0"), evaluator: new MsBuildProjectEvaluator());
        Assert.Equal("1.0.0", Assert.Single(plan.Dependencies).Declaration.Version);
        Assert.Equal("1.0.1", Assert.Single(plan.Projects).NewVersion);
    }
    [Fact]
    public async Task UnregisteredProjectIncludedOnlyWhenRequested() {
        using var repo = new PlanningTestRepository();
        var p = repo.Project("Template", "1.0.0", "A");
        repo.Edit(p, d => d.Descendants("PackageReference").Single().SetAttributeValue("Version", "1.0.0"));
        repo.Write("Test.slnx", "<Solution />");
        var source = new PlanningFakeVersions().Add("A", "2.0.0");
        var without = await repo.Plan(source, repo.Options with { Batch = false });
        Assert.Empty(without.Files);
        var with = await repo.Plan(source, repo.Options with { Batch = false, ScanUnregistered = true, BumpOwnVersion = true });
        Assert.Equal(p, Assert.Single(with.Projects).Project);
    }
    [Fact]
    public async Task NonOptedInProjectIsNotDirectlyEdited() {
        using var repo = new PlanningTestRepository();
        var p = repo.Project("Tool", "1.0.0", "A");
        repo.Edit(p, d => { d.Descendants("SauceryNuGetOptIn").Single().Value = "false"; d.Descendants("PackageReference").Single().SetAttributeValue("Version", "1.0.0"); });
        var plan = await repo.Plan(new PlanningFakeVersions().Add("A", "2.0.0"), repo.Options with { Batch = false, BumpOwnVersion = true });
        Assert.Empty(plan.Files);
    }
    [Fact]
    public async Task PerProjectExclusionProtectsTraditionalReference() {
        using var repo = new PlanningTestRepository();
        var p = repo.Project("Tool", "1.0.0", "A");
        repo.Edit(p, d => { d.Descendants("PackageReference").Single().SetAttributeValue("Version", "1.0.0"); d.Root!.Add(new XElement("ItemGroup", new XElement("SauceryNuGetExcludePackage", new XAttribute("Include", "a")))); });
        repo.Configure(new ProjectVersionPolicy("Tool", true));
        var plan = await repo.Plan(new PlanningFakeVersions().Add("A", "2.0.0"));
        Assert.Empty(plan.Files);
    }
    [Fact]
    public async Task ExcludedProjectDoesNotReceiveOwnVersionBump() {
        using var repo = new PlanningTestRepository();
        repo.Central("", ("A", "1.0.0")); var p = repo.Project("One", "1.0.0", "A"); repo.Project("Two", "1.0.0", "A");
        repo.Configure(new ProjectVersionPolicy("One", true), new ProjectVersionPolicy("Two", true));
        var plan = await repo.Plan(new PlanningFakeVersions().Add("A", "2.0.0"), repo.Options with { ExcludeProjects = ["Two"] });
        Assert.Equal(p, Assert.Single(plan.Projects).Project);
        Assert.Equal(2, plan.AffectedProjects.Count);
    }
    [Fact]
    public async Task ChangeToReadOnlyInputInvalidatesPlan() {
        using var repo = new PlanningTestRepository();
        repo.Central("", ("A", "1.0.0")); repo.Project("Tool", "1.0.0", "A"); var untouched = repo.Project("Other", "1.0.0");
        repo.Configure(new ProjectVersionPolicy("Tool", true));
        var plan = await repo.Plan(new PlanningFakeVersions().Add("A", "2.0.0"));
        File.AppendAllText(untouched, "<!-- changed -->");
        Assert.Throws<InvalidOperationException>(() => UpdatePlanExecutor.Execute(plan, ct: TestContext.Current.CancellationToken));
        Assert.Equal("1.0.0", repo.ReadVersion("Directory.Packages.props", "A"));
    }
    [Fact]
    public async Task InvalidBatchConfigDoesNotFallbackToUnconfiguredUpdate() {
        using var repo = new PlanningTestRepository();
        repo.Central("", ("A", "1.0.0")); repo.Project("Tool", "1.0.0", "A"); repo.Write("saucery-nuget.json", "{invalid");
        var source = new PlanningFakeVersions().Add("A", "2.0.0");
        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.Plan(source)); Assert.Empty(source.Calls);
    }
    [Fact]
    public async Task CircularProjectVersionPoliciesFailBeforeWriting() {
        using var repo = new PlanningTestRepository();
        var a = repo.Project("One", "1.0.0"); var b = repo.Project("Two", "1.0.0");
        repo.Edit(a, d => d.Root!.Add(new XElement("ItemGroup", new XElement("ProjectReference", new XAttribute("Include", "../Two/Two.csproj")))));
        repo.Edit(b, d => d.Root!.Add(new XElement("ItemGroup", new XElement("ProjectReference", new XAttribute("Include", "../One/One.csproj")))));
        repo.Configure(new ProjectVersionPolicy("One", false, "Two"), new ProjectVersionPolicy("Two", false, "One"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.Plan(new PlanningFakeVersions()));
        Assert.Equal("1.0.0", repo.Own(a)); Assert.Equal("1.0.0", repo.Own(b));
    }
    [Fact]
    public async Task MissingRegisteredProjectStillIgnoredByPlanningDiscovery() {
        using var repo = new PlanningTestRepository();
        var p = repo.Project("Tool", "1.0.0", "A");
        repo.Edit(p, d => d.Descendants("PackageReference").Single().SetAttributeValue("Version", "1.0.0"));
        repo.Edit(repo.PathOf("Test.slnx"), d => d.Root!.Add(new XElement("Project", new XAttribute("Path", "Missing/Missing.csproj"))));
        repo.Configure(new ProjectVersionPolicy("Tool", true));
        var plan = await repo.Plan(new PlanningFakeVersions().Add("A", "1.1.0"));
        Assert.Equal(p, Assert.Single(plan.Projects).Project);
    }
    [Fact]
    public async Task LegacyDottedConfigFilenameStillSupported() {
        using var repo = new PlanningTestRepository();
        repo.Central("", ("A", "1.0.0"));
        repo.Project("Tool", "1.0.0", "A");
        repo.Configure(new ProjectVersionPolicy("Tool", true));
        File.Move(repo.PathOf("saucery-nuget.json"), repo.PathOf("saucery.nuget.json"));
        var plan = await repo.Plan(new PlanningFakeVersions().Add("A", "1.1.0"));
        Assert.Single(plan.Projects);
    }
    [Fact]
    public async Task SharedCentralDeclarationRespectsConsumerExclusion() {
        using var repo = new PlanningTestRepository();
        repo.Central("", ("A", "1.0.0"));
        var p = repo.Project("One", "1.0.0", "A");
        repo.Project("Two", "1.0.0", "A");
        repo.Edit(p, d => d.Root!.Add(new XElement("ItemGroup", new XElement("SauceryNuGetExclude", "A"))));
        repo.Configure(new ProjectVersionPolicy("One", true), new ProjectVersionPolicy("Two", true));
        var plan = await repo.Plan(new PlanningFakeVersions().Add("A", "1.1.0"));
        Assert.Empty(plan.Files);
    }
    [Fact]
    public async Task SyncCanCreateMissingOwnPackageVersion() {
        using var repo = new PlanningTestRepository();
        repo.Central("", ("A", "1.0.0"));
        var p = repo.Project("Tool", "1.0.0", "A");
        repo.Edit(p, d => d.Descendants("PackageVersion").Single().Remove());
        repo.Configure(new ProjectVersionPolicy("Tool", false, "A"));
        var plan = await repo.Plan(new PlanningFakeVersions().Add("A", "1.1.0"));
        Assert.Equal("1.1.0", Assert.Single(plan.Projects).NewVersion);
        UpdatePlanExecutor.Execute(plan, ct: TestContext.Current.CancellationToken);
        Assert.Equal("1.1.0", repo.Own(p));
    }
}
