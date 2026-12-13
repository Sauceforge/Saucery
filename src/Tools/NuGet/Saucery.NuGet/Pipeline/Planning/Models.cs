namespace Saucery.NuGet.Pipeline.Planning;

using Saucery.NuGet.Core;

public sealed record ProjectVersionPolicy(string Project, 
                                          bool BumpOwnVersion = false,
                                          string? SyncWith = null, 
                                          VersionSegment VersionSegment = VersionSegment.Patch);

public sealed record UpdateOptions(string Solution) {
    public bool Batch { get; init; }
    public bool DryRun { get; init; }
    public bool IncludePrerelease { get; init; }
    public bool BumpOwnVersion { get; init; }
    public VersionSegment VersionSegment { get; init; }
    public string[] Projects { get; init; } = [];
    public string? SyncWith { get; init; }
    public bool ScanUnregistered { get; init; }
    public int? VersionsBehind { get; init; }
    public string[] ExcludePackages { get; init; } = [];
    public string[] ExcludeProjects { get; init; } = [];
}

public sealed class ToolConfiguration {
    public string[] ExcludePackages { get; init; } = [];
    public ProjectVersionPolicy[] Projects { get; init; } = [];
    public bool ScanUnregistered { get; init; }
}

public sealed record EvaluatedItem(string Identity, 
                                   string DefiningFile, 
                                   string? Version = null,
                                   string? VersionOverride = null, 
                                   string? VersionsBehind = null, 
                                   string? FullPath = null);

public sealed record EvaluatedTarget(string Framework, 
                                     bool OptIn, 
                                     bool Central,
                                     string? PackageVersion, 
                                     string? PackageId, 
                                     IReadOnlyList<EvaluatedItem> Packages,
                                     IReadOnlyList<EvaluatedItem> CentralVersions, 
                                     IReadOnlyList<EvaluatedItem> Projects);

public interface IProjectEvaluator {
    Task<IReadOnlyList<EvaluatedTarget>> EvaluateAsync(string path, CancellationToken cancellationToken);
}

public sealed record SourceKey(string Path, 
                               int ElementIndex, 
                               string Field);

public sealed record VersionDeclaration(SourceKey Key, 
                                        string Package, 
                                        string Version, 
                                        bool Central,
                                        int? VersionsBehind, 
                                        bool Excluded);

public sealed record DependencySnapshot(string Project, 
                                        string Framework, 
                                        string Package,
                                        string Version, 
                                        SourceKey? Source, 
                                        bool Central, 
                                        int? VersionsBehind);

public sealed record ProjectSnapshot(string Path, 
                                     bool Selected, 
                                     IReadOnlyList<EvaluatedTarget> Targets,
                                     IReadOnlyList<DependencySnapshot> Dependencies, 
                                     ProjectVersionPolicy Policy);

public sealed record DependencyChange(VersionDeclaration Declaration, string NewVersion);

public sealed record ProjectVersionChange(string Project, string OldVersion, string NewVersion, string Reason);

public sealed record InputFile(string Path, byte[] Original);

public sealed record PlannedFile(string Path, byte[] Original, byte[] Replacement);

public sealed record UpdatePlan(IReadOnlyList<DependencyChange> Dependencies,
                                IReadOnlyList<ProjectVersionChange> Projects, 
                                IReadOnlyList<PlannedFile> Files,
                                IReadOnlyDictionary<string, string[]> AffectedProjects, 
                                IReadOnlyList<string> Warnings,
                                IReadOnlyList<InputFile> Inputs);

public static class PathRules {
    public static StringComparer Comparer { get; } = OperatingSystem.IsWindows() 
        ? StringComparer.OrdinalIgnoreCase 
        : StringComparer.Ordinal;
    
    public static bool IsWithin(string root, string path) {
        var relative = Path.GetRelativePath(root, path);
        
        return !Path.IsPathRooted(relative) && 
               relative != ".." && 
               !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }
    public static string Resolve(string directory, string path) 
        => Path.GetFullPath(path.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar), directory);
    
    public static bool Matches(string path, string selector) 
        => string.Equals(Path.GetFileNameWithoutExtension(path), selector, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(Path.GetFileName(path), selector, StringComparison.OrdinalIgnoreCase) ||
        (Path.IsPathFullyQualified(selector) && Comparer.Equals(path, Path.GetFullPath(selector)));
}
