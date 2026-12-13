using System.CommandLine;
using Saucery.NuGet;
using Saucery.NuGet.Core;
using Saucery.NuGet.Pipeline.Planning;

var solutionOption = new Option<FileInfo>(
    Constants.Cli.SolutionOption,
    [Constants.Cli.SolutionAlias]) {
    Required = true,
    Description = "Path to the .sln or .slnx file to process."
};

var includePrereleaseOption = new Option<bool>(
    Constants.Cli.IncludePrereleaseOption) {
    Description = "Include prerelease versions when resolving the next version.",
    DefaultValueFactory = _ => false
};

var dryRunOption = new Option<bool>(
    Constants.Cli.DryRunOption) {
    Description = "Print proposed changes without writing any files.",
    DefaultValueFactory = _ => false
};

var bumpOwnVersionOption = new Option<bool>(
    Constants.Cli.BumpOwnVersionOption) {
    Description = "When any PackageReference is updated, also increment the project's own <PackageVersion>.",
    DefaultValueFactory = _ => false
};

var versionSegmentOption = new Option<VersionSegment>(
    Constants.Cli.VersionSegmentOption) {
    Description = "The semver segment to increment when --bump-own-version is set (patch, minor, major).",
    DefaultValueFactory = _ => VersionSegment.Patch
};

var projectOption = new Option<string[]>(
    Constants.Cli.ProjectOption,
    [Constants.Cli.ProjectAlias]) {
    Description = "Optional: limit processing to one or more opted-in projects by project name or path.",
};

var syncWithOption = new Option<string?>(
    Constants.Cli.SyncWithOption,
    Constants.Cli.SyncWithAlias) {
    Description = "Optional: keep each processed project's <PackageVersion> in sync with the specified dependency package id (e.g. TUnit)."
};

var scanUnregisteredOption = new Option<bool>(
    Constants.Cli.ScanUnregisteredOption) {
    Description = "Optional: Include .csproj files found on disk but not registered in the solution.",
    DefaultValueFactory = _ => false
};

var excludePackagesOption = new Option<string[]>(
    Constants.Cli.ExcludePackagesOption) {
    Description = "Optional: one or more package IDs to exclude from being updated.",
    AllowMultipleArgumentsPerToken = true
};

var excludeProjectsOption = new Option<string[]>(
    Constants.Cli.ExcludeProjectsOption) {
    Description = "Optional: one or more project names or paths to exclude from processing.",
    AllowMultipleArgumentsPerToken = true
};

var versionsBehindOption = new Option<int?>(
    Constants.Cli.VersionsBehindOption) {
    Description = "Optional: only upgrade a package up to N versions before the latest. If the current version is already at or beyond that point, the package is skipped.",
    DefaultValueFactory = _ => null
};

var batchOption = new Option<bool>("--batch") { Description = "Plan all configured project version policies in a single transaction." };

var rootCommand = new RootCommand("Bumps each PackageReference in opted-in projects to its next available NuGet version.")
{
    solutionOption,
    includePrereleaseOption,
    dryRunOption,
    bumpOwnVersionOption,
    versionSegmentOption,
    projectOption,
    syncWithOption,
    scanUnregisteredOption,
    excludePackagesOption,
    excludeProjectsOption,
    versionsBehindOption,
    batchOption
};

rootCommand.SetAction(async (parseResult, cancellationToken) => {
    var solution = parseResult.GetValue(solutionOption);
    var options = new UpdateOptions(solution?.FullName ?? "") {
        Batch = parseResult.GetValue(batchOption),
        IncludePrerelease = parseResult.GetValue(includePrereleaseOption),
        DryRun = parseResult.GetValue(dryRunOption),
        BumpOwnVersion = parseResult.GetValue(bumpOwnVersionOption),
        VersionSegment = parseResult.GetValue(versionSegmentOption),
        Projects = parseResult.GetValue(projectOption) ?? [],
        SyncWith = parseResult.GetValue(syncWithOption),
        ScanUnregistered = parseResult.GetValue(scanUnregisteredOption),
        ExcludePackages = parseResult.GetValue(excludePackagesOption) ?? [],
        ExcludeProjects = parseResult.GetValue(excludeProjectsOption) ?? [],
        VersionsBehind = parseResult.GetValue(versionsBehindOption)
    };

    try {
        if(solution is null || !solution.Exists) {
            throw new FileNotFoundException("Solution file not found", solution?.FullName);
        }

        if(options.VersionsBehind < 0) {
            throw new ArgumentException("--versions-behind must be nonnegative.");
        }
        
        if(!options.Batch && !string.IsNullOrWhiteSpace(options.SyncWith) && options.Projects.Length == 0) {
            throw new ArgumentException("--sync-with requires at least one --project.");
        }
        
        if(options.Batch && (options.Projects.Length > 0 || options.BumpOwnVersion || !string.IsNullOrWhiteSpace(options.SyncWith))) {
            throw new ArgumentException("--batch uses configuration policies instead of --project, --bump-own-version or --sync-with.");
        }
        
        Console.WriteLine($"Solution: {options.Solution}");
        Console.WriteLine($"Dry run: {options.DryRun}; batch: {options.Batch}");
        using var apiClient = new NuGetApiClient();
        var builder = new UpdatePlanBuilder(new DependencyDiscovery(new MsBuildProjectEvaluator()), apiClient);
        var plan = await builder.BuildAsync(options, cancellationToken);
        
        foreach (var warning in plan.Warnings) { 
            Console.WriteLine($"Warning: {warning}"); 
        }
        
        foreach (var change in plan.Dependencies) { 
            Console.WriteLine($"{Path.GetRelativePath(solution.DirectoryName!, change.Declaration.Key.Path)}: {change.Declaration.Package}: {change.Declaration.Version} -> {change.NewVersion}{(options.DryRun ? " (dry run)" : "")}"); 
        }
        
        foreach (var change in plan.Projects) { 
            Console.WriteLine($"{Path.GetFileName(change.Project)}: PackageVersion {change.OldVersion} -> {change.NewVersion} ({change.Reason}){(options.DryRun ? " (dry run)" : "")}"); 
        }
        
        UpdatePlanExecutor.Execute(plan, options.DryRun, cancellationToken);
        var count = plan.Dependencies.Count + plan.Projects.Count;
        Console.WriteLine(options.DryRun ? $"Dry run complete. {count} update(s) proposed." : $"Done. {count} updates applied across {plan.Files.Count} file(s) with 0 error(s).");
        
        return 0;
    } catch (OperationCanceledException) { 
        Console.Error.WriteLine("Cancelled."); 
        
        return 1; 
    }
    catch (Exception error) { 
        Console.Error.WriteLine($"Error: {error.Message}"); 
        
        return 1; 
    }
});

return await rootCommand.Parse(args).InvokeAsync();
