using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;

namespace Saucery.NuGet.Pipeline.Planning;

using Saucery.NuGet.Core;

public sealed record DiscoveryResult(string Root, 
                                     XmlWorkspace Workspace, 
                                     ToolConfiguration Configuration,
                                     IReadOnlyList<VersionDeclaration> Declarations, 
                                     IReadOnlyList<ProjectSnapshot> Projects, 
                                     List<string> Warnings, 
                                     IReadOnlyList<InputFile> Inputs);

public sealed class DependencyDiscovery(IProjectEvaluator evaluator) {
    static readonly StringComparer Ids = StringComparer.OrdinalIgnoreCase;
    
    public async Task<DiscoveryResult> DiscoverAsync(UpdateOptions options, CancellationToken ct) {
        var solution = Path.GetFullPath(options.Solution);
        
        if (!File.Exists(solution)) { 
            throw new FileNotFoundException("Solution not found.", solution); 
        }
        
        var root = Path.GetDirectoryName(solution)!;
        List<string> warnings = [];
        var allFiles = EnumerateFiles(root).ToArray();
        var configPath = ConfigPath(root);
        var inputs = allFiles.Where(f => new[] { ".csproj", ".props", ".targets" }.Contains(Path.GetExtension(f), Ids))
            .Concat(new[] { solution, configPath }.Where(File.Exists)).Distinct(PathRules.Comparer)
            .Select(f => new InputFile(f, File.ReadAllBytes(f))).ToArray();
        var config = LoadConfig(root, options.Batch, warnings);
        var registered = global::Saucery.NuGet.Pipeline.SolutionScanner.GetProjectPaths(solution).Distinct(PathRules.Comparer).ToArray();
        var scanOrphans = options.ScanUnregistered || (options.Batch && config.ScanUnregistered);
        var orphans = scanOrphans ? global::Saucery.NuGet.Pipeline.SolutionScanner.FindOrphanedCsprojs(solution) : [];
        // Legacy --scan-unregistered processed only orphans when any existed.
        // Batch intentionally includes both registered and unregistered projects.
        var paths = registered.Concat(orphans).Distinct(PathRules.Comparer).OrderBy(x => x, PathRules.Comparer).ToArray();
        var legacyOrphansOnly = !options.Batch && options.ScanUnregistered && orphans.Count > 0;
        var orphanSet = orphans.ToHashSet(PathRules.Comparer);
        var workspace = new XmlWorkspace();
        List<VersionDeclaration> declarations = [];
        
        foreach (var file in allFiles.Where(f => Path.GetFileName(f).Equals("Directory.Packages.props", StringComparison.OrdinalIgnoreCase))) {
            var doc = workspace.Read(file);
            declarations.AddRange(workspace.Declarations(file, true));
            WarnUnsupported(doc, file, "PackageVersion", warnings);
        }
        
        // Read source files first so dependency declarations and versions refer to a single snapshot.
        foreach (var path in paths) {
            ct.ThrowIfCancellationRequested();
            
            if (!PathRules.IsWithin(root, path)) { 
                throw new InvalidOperationException($"Project outside solution root is not supported: {path}"); 
            }
            
            if (!File.Exists(path)) { 
                throw new FileNotFoundException("Solution project is missing.", path); 
            }
            
            for (var cursor = path; !PathRules.Comparer.Equals(cursor, root); cursor = Path.GetDirectoryName(cursor)!) {
                if((File.GetAttributes(cursor) & FileAttributes.ReparsePoint) != 0) {
                    throw new InvalidOperationException($"Refusing symbolic link in project path: {cursor}");
                }
            }

            workspace.Read(path);
            declarations.AddRange(workspace.Declarations(path, false));
        }
        
        var byFile = declarations.GroupBy(d => d.Key.Path, PathRules.Comparer).ToDictionary(g => g.Key, g => g.ToArray(), PathRules.Comparer);
        List<ProjectSnapshot> projects = [];
        
        foreach (var path in paths) {
            ct.ThrowIfCancellationRequested();
            var targets = await evaluator.EvaluateAsync(path, ct);
            var optedIn = CsprojUpdater.IsOptedIn(path);
            bool selected = optedIn && (!legacyOrphansOnly || orphanSet.Contains(path)) && (options.Projects.Length == 0 || options.Projects.Any(p => PathRules.Matches(path, p))) && !options.ExcludeProjects.Any(x => PathRules.Matches(path, x));

            var policies = options.Batch 
                ? config.Projects.Where(p => PathRules.Matches(path, p.Project)).ToArray() 
                : [];
            
            if (policies.Length > 1) { 
                throw new InvalidOperationException($"Multiple batch policies match {path}."); 
            }
            
            var policy = policies.SingleOrDefault() ?? new ProjectVersionPolicy(path, !options.Batch && options.BumpOwnVersion, options.Batch ? null : options.SyncWith, options.VersionSegment);
            List<DependencySnapshot> dependencies = [];
            
            foreach (var target in targets) {
                foreach (var item in target.Packages) {
                    if (string.IsNullOrWhiteSpace(item.Identity)) { 
                        continue; 
                    }
                    
                    bool central = target.Central && string.IsNullOrWhiteSpace(item.VersionOverride);
                    var effective = item;
                    
                    if (central) {
                        var matches = target.CentralVersions.Where(x => Ids.Equals(x.Identity, item.Identity)).ToArray();
                        
                        if (matches.Length > 1) { 
                            throw new InvalidOperationException($"Duplicate evaluated central version for {item.Identity} in {path} ({target.Framework})."); 
                        }

                        if (matches.Length == 0) {    
                            if (selected) { 
                                warnings.Add($"No central declaration for {item.Identity} in {path} ({target.Framework})."); 
                            }

                            continue;
                        }
                        effective = matches[0];
                    }

                    var version = central 
                        ? effective.Version 
                        : !string.IsNullOrWhiteSpace(item.VersionOverride) 
                            ? item.VersionOverride 
                            : item.Version;
                    
                    if (string.IsNullOrWhiteSpace(version)) { 
                        continue; 
                    }
                    
                    var source = FindSource(byFile, effective.DefiningFile, item.Identity, version, central);
                    var behind = XmlWorkspace.Behind(item.VersionsBehind);
                    
                    // Preserve the original per-project XML override when MSBuild metadata was not returned.
                    if (behind == null && central) {
                        var matching = workspace.Read(path).Descendants().Where(e => e.Name.LocalName == "PackageReference" && Ids.Equals(XmlWorkspace.Identity(e), item.Identity)).ToArray();
                        
                        if (matching.Length == 1) { 
                            behind = XmlWorkspace.Behind(XmlWorkspace.Field(matching[0], "VersionsBehind")); 
                        }
                    }

                    dependencies.Add(new(path, target.Framework, item.Identity, version, source, central, behind));
                    
                    if (selected && source == null) { 
                        warnings.Add($"Cannot safely locate a literal source for {item.Identity} {version} in {path} ({target.Framework}); not directly editable."); 
                    }
                }
            }
            projects.Add(new(path, selected, targets, dependencies, policy));
        }

        if (options.Projects.Length > 0 && !projects.Any(p => p.Selected)) { 
            throw new InvalidOperationException("No opted-in projects matched the requested filters."); 
        }
        
        if (options.Batch) {
            foreach (var policy in config.Projects) {
                var matches = projects.Where(p => PathRules.Matches(p.Path, policy.Project)).ToArray();

                if (matches.Length != 1 || !CsprojUpdater.IsOptedIn(matches[0].Path)) { 
                    throw new InvalidOperationException($"Batch policy must match exactly one opted-in project: {policy.Project}."); 
                }
            }
        }

        return new(root, workspace, config, declarations, projects, warnings, inputs);
    }

    static SourceKey? FindSource(Dictionary<string, VersionDeclaration[]> byFile, string file, string package, string version, bool central) {
        if (string.IsNullOrWhiteSpace(file) || !byFile.TryGetValue(Path.GetFullPath(file), out var candidates)) { 
            return null; 
        }
        
        var matches = candidates.Where(x => x.Central == central && Ids.Equals(x.Package, package) && XmlWorkspace.Equal(x.Version, version)).ToArray();
        
        return matches.Length == 1 ? matches[0].Key : null;
    }
    static void WarnUnsupported(XDocument doc, string path, string element, List<string> warnings) {
        foreach (var e in doc.Descendants().Where(e => e.Name.LocalName == element && e.Parent?.Name.LocalName == "ItemGroup")) {
            var id = XmlWorkspace.Identity(e); var version = XmlWorkspace.Field(e, "Version");
            
            if (id != null && !XmlWorkspace.LiteralVersion(version)) { 
                warnings.Add($"Skipped nonliteral or missing version for {id} in {path}."); 
            }
        }
    }
    static ToolConfiguration LoadConfig(string root, bool batch, List<string> warnings) {
        var path = ConfigPath(root);
        if (!File.Exists(path)) {
            if (batch) { 
                throw new InvalidOperationException("--batch requires saucery-nuget.json next to the solution (use an empty projects array for dependencies-only mode)."); 
            }
            
            return new();
        }
        
        try {
            var jsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            jsonOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
            var config = JsonSerializer.Deserialize<ToolConfiguration>(File.ReadAllText(path), jsonOptions) ?? throw new JsonException("Empty configuration.");
            
            if (config.ExcludePackages == null || config.Projects == null || config.Projects.Any(p => p == null || string.IsNullOrWhiteSpace(p.Project))) { 
                throw new JsonException("Invalid project or exclusion configuration."); 
            }
            
            return config;
        } catch (JsonException ex) {
            if (batch) { 
                throw new InvalidOperationException($"Invalid batch configuration: {ex.Message}", ex); 
            }
            
            warnings.Add($"Ignoring invalid global configuration: {ex.Message}"); return new();
        }
    }
    static string ConfigPath(string root) {
        var documented = Path.Combine(root, "saucery-nuget.json");
        var legacy = Path.Combine(root, "saucery.nuget.json");
        
        if (File.Exists(documented) && File.Exists(legacy)) { 
            throw new InvalidOperationException("Both configuration filenames exist; merge them into one file before running."); 
        }
        
        return File.Exists(legacy) ? legacy : documented;
    }
    static IEnumerable<string> EnumerateFiles(string root) {
        var directories = new Stack<string>(); directories.Push(root);
        while (directories.TryPop(out var directory)) {
            foreach(var file in Directory.EnumerateFiles(directory)) {
                if((File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0) {
                    yield return Path.GetFullPath(file);
                }
            }

            foreach (var child in Directory.EnumerateDirectories(directory)) {
                var name = Path.GetFileName(child);

                if(name.StartsWith('.') || new[] { "bin", "obj", "node_modules", "TestResults", "artifacts", "packages" }.Contains(name, Ids) || (File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) {
                    continue;
                }
                
                directories.Push(child);
            }
        }
    }
}
