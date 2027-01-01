namespace Saucery.NuGet.Pipeline.Planning;

using Saucery.NuGet.Core;

public sealed class UpdatePlanBuilder(DependencyDiscovery scanner, INuGetApiClient versions) {
    static readonly StringComparer Ids = StringComparer.OrdinalIgnoreCase;
    
    public Task<UpdatePlan> BuildAsync(UpdateOptions options) =>
        BuildAsync(options, CancellationToken.None);

    public async Task<UpdatePlan> BuildAsync(UpdateOptions options, CancellationToken ct) {
        // DISCOVER: no writes; immutable source identities and effective dependency snapshots.
        var discovery = await scanner.DiscoverAsync(options, ct);

        if(options.VersionsBehind < 0) {
            throw new ArgumentOutOfRangeException(nameof(options.VersionsBehind));
        }
        
        var selected = discovery.Projects.Where(p => p.Selected).ToArray();
        var selectedPaths = selected.Select(p => p.Path).ToHashSet(PathRules.Comparer);
        var globalExclusions = options.ExcludePackages.Concat(discovery.Configuration.ExcludePackages).ToHashSet(Ids);
        var consumers = discovery.Projects.SelectMany(p => p.Dependencies).Where(d => d.Source != null).GroupBy(d => d.Source!).ToDictionary(g => g.Key, g => g.ToArray());
        
        // PLAN: a single next-version decision per declaration, one fetch per package ID.
        var cache = new Dictionary<string, IReadOnlyList<string>>(Ids);
        List<DependencyChange> changes = [];
        
        foreach (var declaration in discovery.Declarations.Where(_ => selected.Length > 0).OrderBy(d => d.Key.Path, PathRules.Comparer).ThenBy(d => d.Key.ElementIndex)) {
            ct.ThrowIfCancellationRequested();

            if(declaration.Excluded || globalExclusions.Contains(declaration.Package) || (!declaration.Central && Ids.Equals(declaration.Package, Constants.Package.OptInPackageId))) { 
                continue; 
            }
            
            var references = consumers.GetValueOrDefault(declaration.Key) ?? [];
            
            if (declaration.Central && references.Any(r => XmlWorkspace.Exclusions(discovery.Workspace.Read(r.Project)).Contains(declaration.Package))) { 
                continue; 
            }
            
            // Preserve automatic CPM processing in unfiltered mode, including unused entries.
            // For filtered invocations, do not consume upgrades belonging exclusively to other projects.
            bool filtered = options.Projects.Length > 0 || options.ExcludeProjects.Length > 0 || (!options.Batch && options.ScanUnregistered);

            if(declaration.Central) {
                if(filtered && !references.Any(r => selectedPaths.Contains(r.Project))) {
                    continue;
                }
            } else if(!selectedPaths.Contains(declaration.Key.Path) || !references.Any(r => selectedPaths.Contains(r.Project))) { 
                continue; 
            }
            
            // A project exclusion is not an independent CPM override. A shared central
            // declaration must respect the strictest explicit cap among all consumers.
            var explicitCaps = references.Select(r => r.VersionsBehind).Where(n => n.HasValue).Select(n => n!.Value).ToArray();
            int? behind = explicitCaps.Length > 0 ? explicitCaps.Max() : declaration.VersionsBehind ?? options.VersionsBehind;
            
            if (!cache.TryGetValue(declaration.Package, out var available)) {
                available = await versions.GetAvailableVersionsAsync(declaration.Package, ct);
                cache.Add(declaration.Package, available);
            }
            
            var next = VersionResolver.FindNextVersion(declaration.Version, available, options.IncludePrerelease, behind);
            
            if (next != null) { 
                changes.Add(new(declaration, next));
            }
        }
        
        // ATTRIBUTION: never silently miss a bump if evaluated versions cannot be traced to a changed declaration.
        foreach (var p in discovery.Projects) {
            foreach (var d in p.Dependencies.Where(d => d.Source == null)) {
                if(changes.Any(c => Ids.Equals(c.Declaration.Package, d.Package) && (d.Central ? c.Declaration.Central : PathRules.Comparer.Equals(c.Declaration.Key.Path, p.Path)))) {
                    throw new InvalidOperationException($"Cannot safely attribute planned change for {d.Package} to {p.Path} ({d.Framework}); ambiguous or unsupported declaration.");
                }
            }
        }
        
        var impact = DependencyImpactAnalyzer.Analyze(discovery.Projects, changes);
        
        if(!options.Batch && changes.Any(c => c.Declaration.Central) && discovery.Projects.Any(p => !p.Selected && CsprojUpdater.IsOptedIn(p.Path) && impact.ContainsKey(p.Path))) {
            discovery.Warnings.Add("A shared central dependency affects other opted-in projects. Use --batch with all version policies to avoid losing their version increments between invocations.");
        }

        var newVersions = changes.ToDictionary(c => c.Declaration.Key, c => c.NewVersion);
        var policyPlanner = new ProjectVersionPlanner(discovery, newVersions, impact);
        var projectChanges = policyPlanner.Plan();

        // Materialise in-memory changes only after all decisions are known.
        foreach (var c in changes) { 
            discovery.Workspace.Replace(c.Declaration.Key, c.Declaration.Version, c.NewVersion); 
        }
        
        foreach (var c in projectChanges) {
            if (c.OldVersion.Length == 0) { 
                discovery.Workspace.AddOwnVersion(c.Project, c.NewVersion); 
                continue; 
            }

            var key = discovery.Workspace.FindOwnVersion(c.Project, c.OldVersion) ?? throw new InvalidOperationException($"Cannot safely update PackageVersion in {c.Project}. It must be one unconditional literal project property.");
            discovery.Workspace.Replace(key, c.OldVersion, c.NewVersion);
        }
        
        var plan = new UpdatePlan(changes, projectChanges, discovery.Workspace.GetPlannedFiles(), impact, discovery.Warnings.Distinct().ToArray(), discovery.Inputs);
        
        // VALIDATE: no disk writes before this succeeds. Executor repeats freshness validation.
        UpdatePlanExecutor.Validate(plan);
        
        return plan;
    }
}
