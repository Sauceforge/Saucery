namespace Saucery.NuGet.Pipeline.Planning;

using Core;

public sealed class ProjectVersionPlanner(DiscoveryResult discovery, IReadOnlyDictionary<SourceKey, string> updated,
    IReadOnlyDictionary<string, string[]> impact) {
    
    static readonly StringComparer Ids = StringComparer.OrdinalIgnoreCase;
    
    readonly Dictionary<string, ProjectSnapshot> projects = discovery.Projects.ToDictionary(p => p.Path, PathRules.Comparer);
    
    readonly Dictionary<string, string?> finalVersions = new(PathRules.Comparer);
    
    readonly HashSet<string> visiting = new(PathRules.Comparer);
    
    readonly List<ProjectVersionChange> changes = [];
    
    public IReadOnlyList<ProjectVersionChange> Plan() {
        foreach(var project in discovery.Projects.Where(p => p.Selected).OrderBy(p => p.Path, PathRules.Comparer)) {
            Resolve(project);
        }
        
        return [.. changes];
    }
    
    static string? Unique(IEnumerable<string?> values, string description) {
        var versions = values.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct(Ids).ToArray();
        if(versions.Length > 1) {
            throw new InvalidOperationException($"Conflicting versions for {description}: {string.Join(", ", versions)}.");
        }
        
        return versions.SingleOrDefault();
    }
    
    string? Current(ProjectSnapshot p) => PackageVersionBumper.ReadPackageVersion(p.Path);
    
    string? Resolve(ProjectSnapshot project) {
        if(finalVersions.TryGetValue(project.Path, out var cached)) {
            return cached;
        }
        
        var oldVersion = Current(project);
        if (!project.Selected || (!project.Policy.BumpOwnVersion && string.IsNullOrWhiteSpace(project.Policy.SyncWith))) { 
            return finalVersions[project.Path] = oldVersion;
        }

        if (oldVersion == null && string.IsNullOrWhiteSpace(project.Policy.SyncWith)) {
            discovery.Warnings.Add($"No explicit own PackageVersion in {project.Path}; version policy skipped.");

            return finalVersions[project.Path] = oldVersion;
        }

        if(!visiting.Add(project.Path)) {
            throw new InvalidOperationException($"Circular version policy involving {project.Path}.");
        }
        
        try {
            string? next = oldVersion; string reason = "";
            // Synchronisation takes precedence, even when the target cannot be resolved.
            if (!string.IsNullOrWhiteSpace(project.Policy.SyncWith)) {
                var sync = project.Policy.SyncWith;
                var candidates = project.Dependencies.Where(d => Ids.Equals(d.Package, sync)).Select(d => d.Source != null && updated.TryGetValue(d.Source, out var version) ? version : d.Version).ToList();
                if(candidates.Count == 0) {
                    candidates = References(project)
                        .Where(reference =>
                            Ids.Equals(Path.GetFileNameWithoutExtension(reference.Path), sync) ||
                            reference.Targets.Any(t => Ids.Equals(t.PackageId, sync)))
                        .Select(reference => Resolve(reference)!)
                        .ToList();
                }

                // Legacy central sync fallback, only when neither a package nor a project reference matches.
                // A referenced project's planned version must win over a stale central PackageVersion entry
                // for the same id (e.g. one kept for a separate project that consumes the published package).
                if(candidates.Count == 0) {
                    foreach(var item in project.Targets.SelectMany(t => t.CentralVersions).Where(i => Ids.Equals(i.Identity, sync))) {
                        var declaration = discovery.Declarations.SingleOrDefault(d => d.Central &&
                                                                                        PathRules.Comparer.Equals(d.Key.Path, item.DefiningFile) &&
                                                                                        Ids.Equals(d.Package, sync) &&
                                                                                        Ids.Equals(d.Version, item.Version));
                        candidates.Add(declaration != null && updated.TryGetValue(declaration.Key, out var v) ? v : item.Version!);
                    }
                }

                var resolved = Unique(candidates, $"{project.Path} sync-with {sync}");
                
                if(resolved == null) {
                    discovery.Warnings.Add($"Cannot resolve sync-with '{sync}' for {project.Path}; version unchanged.");
                } else if(!XmlWorkspace.LiteralVersion(resolved)) {
                    discovery.Warnings.Add($"Cannot synchronise to nonliteral version '{resolved}' for {project.Path}.");
                } else {
                    next = resolved; reason = $"sync with {sync}";
                }
            } else if (project.Policy.BumpOwnVersion) {
                bool changed = impact.ContainsKey(project.Path);
                
                if (changed && oldVersion != null) { 
                    next = PackageVersionBumper.IncrementVersion(oldVersion, project.Policy.VersionSegment); reason = "effective dependencies changed"; 
                }
            }
            if (!Ids.Equals(oldVersion, next)) {
                if (oldVersion != null && project.Targets.Any(t => !string.IsNullOrWhiteSpace(t.PackageVersion) && !Ids.Equals(t.PackageVersion, oldVersion))) { 
                    throw new InvalidOperationException($"Evaluated PackageVersion differs from explicit project value in {project.Path}; refusing ambiguous write."); 
                }

                if(next == null || (oldVersion != null && discovery.Workspace.FindOwnVersion(project.Path, oldVersion) == null)) {
                    throw new InvalidOperationException($"Cannot safely change own PackageVersion in {project.Path}; define one unconditional literal property.");
                }
                
                changes.Add(new(project.Path, oldVersion ?? "", next, reason));
            }

            return finalVersions[project.Path] = next;
        } finally { visiting.Remove(project.Path); }
    }
    IEnumerable<ProjectSnapshot> References(ProjectSnapshot project) {
        var seen = new HashSet<string>(PathRules.Comparer);
        foreach (var item in project.Targets.SelectMany(t => t.Projects)) {
            var path = string.IsNullOrWhiteSpace(item.FullPath) 
                ? PathRules.Resolve(Path.GetDirectoryName(project.Path)!, item.Identity) 
                : Path.GetFullPath(item.FullPath);

            if(!seen.Add(path)) {
                continue;
            }

            if(projects.TryGetValue(path, out var reference)) { 
                yield return reference; 
            }
            else if(PathRules.IsWithin(discovery.Root, path) && File.Exists(path)) {
                // Preserve sync with an existing unregistered referenced project without selecting it for edits.
                var own = PackageVersionBumper.ReadPackageVersion(path);
                var id = discovery.Workspace.Read(path).Descendants().FirstOrDefault(e => e.Name.LocalName == "PackageId")?.Value;

                yield return new ProjectSnapshot(path, false, [new EvaluatedTarget("", false, false, own, id, [], [], [])], [], new ProjectVersionPolicy(path));
            } else {
                discovery.Warnings.Add($"Project reference outside discovered project set: {path} (from {project.Path}).");
            }
        }
    }
}
