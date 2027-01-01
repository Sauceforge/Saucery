using System.Xml.Linq;
using NuGet.Versioning;

namespace Saucery.NuGet.Pipeline.Planning;

public static class UpdatePlanExecutor {
    public static void Validate(UpdatePlan plan) {
        if (plan.Dependencies.Select(c => c.Declaration.Key).Distinct().Count() != plan.Dependencies.Count) { 
            throw new InvalidOperationException("Duplicate dependency changes."); 
        }
        
        if (plan.Projects.Select(c => c.Project).Distinct(PathRules.Comparer).Count() != plan.Projects.Count) { 
            throw new InvalidOperationException("Duplicate project version changes."); 
        }
        
        if (plan.Files.Select(f => f.Path).Distinct(PathRules.Comparer).Count() != plan.Files.Count) { 
            throw new InvalidOperationException("Duplicate planned files."); 
        }

        foreach(var change in plan.Dependencies) {
            if(VersionComparer.VersionRelease.Compare(NuGetVersion.Parse(change.NewVersion), NuGetVersion.Parse(change.Declaration.Version)) <= 0) { 
                throw new InvalidOperationException("Dependency plan is not strictly increasing."); 
            }
        }
        
        foreach (var change in plan.Projects) { 
            if (change.OldVersion.Length > 0) {
                _ = NuGetVersion.Parse(change.OldVersion); _ = NuGetVersion.Parse(change.NewVersion); 
            }
        }

        foreach(var input in plan.Inputs) {
            if(!File.Exists(input.Path) || !File.ReadAllBytes(input.Path).AsSpan().SequenceEqual(input.Original)) {
                throw new InvalidOperationException($"Input changed since discovery: {input.Path}. Rerun to generate a new plan.");
            }
        }

        foreach(var file in plan.Files) {
            if((File.GetAttributes(file.Path) & FileAttributes.ReparsePoint) != 0) { 
                throw new InvalidOperationException($"Refusing to modify symbolic link: {file.Path}"); 
            }
            
            if (!File.ReadAllBytes(file.Path).AsSpan().SequenceEqual(file.Original)) { 
                throw new InvalidOperationException($"Source changed since discovery: {file.Path}. Rerun to generate a new plan."); 
            }
            
            using var stream = new MemoryStream(file.Replacement);
            _ = XDocument.Load(stream);
        }
    }
    public static void Execute(UpdatePlan plan) => Execute(plan, false, CancellationToken.None);

    public static void Execute(UpdatePlan plan, bool dryRun) => Execute(plan, dryRun, CancellationToken.None);

    public static void Execute(UpdatePlan plan, CancellationToken ct) => Execute(plan, false, ct);

    public static void Execute(UpdatePlan plan, bool dryRun, CancellationToken ct) {
        Validate(plan);
        
        if (dryRun || plan.Files.Count == 0) { 
            return; 
        }
        
        List<(PlannedFile File, string Stage, string Backup)> staged = [];
        List<(PlannedFile File, string Stage, string Backup)> committed = [];
        bool retainBackups = false;
        
        try {
            foreach (var file in plan.Files) {
                ct.ThrowIfCancellationRequested();
                var token = Guid.NewGuid().ToString("N");
                var stage = file.Path + ".saucery-" + token + ".tmp";
                var backup = file.Path + ".saucery-" + token + ".bak";
                staged.Add((file, stage, backup));
                File.WriteAllBytes(stage, file.Replacement);
                File.WriteAllBytes(backup, file.Original);
                
                if (!OperatingSystem.IsWindows()) {
                    var mode = File.GetUnixFileMode(file.Path);
                    File.SetUnixFileMode(stage, mode); File.SetUnixFileMode(backup, mode);
                }
            }
            
            Validate(plan);
            
            foreach (var item in staged) {
                ct.ThrowIfCancellationRequested();
                
                if (!File.ReadAllBytes(item.File.Path).AsSpan().SequenceEqual(item.File.Original)) { 
                    throw new InvalidOperationException($"Source changed during apply: {item.File.Path}."); 
                }
                
                File.Move(item.Stage, item.File.Path, true);
                committed.Add(item);
            }
        } catch (Exception failure) {
            List<Exception> rollbackErrors = [];
            foreach (var item in committed.AsEnumerable().Reverse()) {
                try {
                    if (!File.ReadAllBytes(item.File.Path).AsSpan().SequenceEqual(item.File.Replacement)) { 
                        throw new IOException($"Concurrent modification prevents rollback of {item.File.Path}; original backup: {item.Backup}"); 
                    }
                    File.Move(item.Backup, item.File.Path, true);
                } catch (Exception error) { rollbackErrors.Add(error); }
            }
            
            if (rollbackErrors.Count > 0) { 
                retainBackups = true; 
                throw new AggregateException("Apply failed and rollback was incomplete. Backups have been retained.", new[] { failure }.Concat(rollbackErrors)); 
            }

            throw;
        } finally {
            foreach (var item in staged) {
                TryDelete(item.Stage);
                
                if (!retainBackups) { 
                    TryDelete(item.Backup); 
                }
            }
        }
    }

    static void TryDelete(string path) { 
        try { 
            File.Delete(path); 
        } catch (IOException) {
            // Best-effort cleanup: preserve the original apply or rollback outcome.
        } catch (UnauthorizedAccessException) {
            // A locked or inaccessible temporary file must not mask the original outcome.
        } 
    }
}
