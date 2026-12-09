namespace Saucery.NuGet.Pipeline.Planning;

using Saucery.NuGet.Core;

public static class DependencyImpactAnalyzer {
    public static IReadOnlyDictionary<string, string[]> Analyze(IEnumerable<ProjectSnapshot> projects, IEnumerable<DependencyChange> changes) {
        var map = changes.ToDictionary(c => c.Declaration.Key);
        return projects.Select(p => (p.Path, Affected: p.Dependencies.Where(d => d.Source != null && map.ContainsKey(d.Source))
            .Select(d => d.Package).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray()))
            .Where(x => x.Affected.Length > 0).ToDictionary(x => x.Path, x => x.Affected, PathRules.Comparer);
    }
}
