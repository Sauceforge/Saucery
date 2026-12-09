using System.Text.Json;
using System.Xml.Linq;
using Saucery.NuGet.Pipeline.Planning;
using Saucery.NuGet.Core;

namespace Saucery.NuGet.Tests;

internal sealed class PlanningFakeVersions : INuGetApiClient {
    readonly Dictionary<string, IReadOnlyList<string>> versions = new(StringComparer.OrdinalIgnoreCase);
    
    public Dictionary<string, int> Calls { get; } = new(StringComparer.OrdinalIgnoreCase);
    
    public string? FailOn { get; init; }
    
    public PlanningFakeVersions Add(string package, params string[] values) { 
        versions[package] = values; 
        
        return this; 
    }
    
    public Task<IReadOnlyList<string>> GetAvailableVersionsAsync(string package, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        Calls[package] = Calls.GetValueOrDefault(package) + 1;
        if (string.Equals(package, FailOn, StringComparison.OrdinalIgnoreCase)) { 
            throw new HttpRequestException("Injected NuGet failure."); 
        }
        
        return Task.FromResult(versions.GetValueOrDefault(package) ?? (IReadOnlyList<string>)[]);
    }
}
internal sealed class PlanningTestRepository : IDisposable {
    readonly string root = Path.Combine(Path.GetTempPath(), "saucery-nuget-tests-" + Guid.NewGuid().ToString("N"));
    
    readonly List<string> registered = [];
    
    public PlanningTestRepository() { Directory.CreateDirectory(root); WriteSolution(); }
    
    public string PathOf(string path) => Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
    
    public UpdateOptions Options => new(PathOf("Test.slnx")) { Batch = true };
    
    public void Write(string path, string text) { var full = PathOf(path); Directory.CreateDirectory(Path.GetDirectoryName(full)!); File.WriteAllText(full, text); }
    
    public void Edit(string path, Action<XDocument> edit) { var doc = XDocument.Load(path); edit(doc); doc.Save(path); }
    
    void WriteSolution() => Write("Test.slnx", new XElement("Solution", registered.Select(p => new XElement("Project", new XAttribute("Path", p)))).ToString());
    
    public string Project(string name, string version, params string[] packages) {
        var relative = name + "/" + Path.GetFileName(name) + ".csproj";
        var doc = new XElement("Project", new XAttribute("Sdk", "Microsoft.NET.Sdk"), new XElement("PropertyGroup", new XElement("TargetFramework", "net11.0"), new XElement("PackageVersion", version), new XElement("SauceryNuGetOptIn", "true")), new XElement("ItemGroup", packages.Select(p => new XElement("PackageReference", new XAttribute("Include", p)))));
        Write(relative, doc.ToString()); registered.Add(relative); WriteSolution(); return PathOf(relative);
    }
    
    public void Central(string folder, params (string Package, string Version)[] packages) {
        var doc = new XElement("Project", new XElement("PropertyGroup", new XElement("ManagePackageVersionsCentrally", "true")), new XElement("ItemGroup", packages.Select(p => new XElement("PackageVersion", new XAttribute("Include", p.Package), new XAttribute("Version", p.Version)))));
        Write(Path.Combine(folder, "Directory.Packages.props"), doc.ToString());
    }
    
    public void Configure(params ProjectVersionPolicy[] policies) => Configure(new ToolConfiguration { Projects = policies });
    
    public void Configure(ToolConfiguration config) {
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        Write("saucery-nuget.json", JsonSerializer.Serialize(config, options));
    }
    
    public string Own(string path) => XDocument.Load(path).Descendants("PackageVersion").Single().Value;
    
    public string ReadVersion(string path, string package) => XDocument.Load(PathOf(path)).Descendants("PackageVersion").Single(e => (string?)e.Attribute("Include") == package).Attribute("Version")!.Value;
    
    public Task<UpdatePlan> Plan(PlanningFakeVersions source, UpdateOptions? options = null, IProjectEvaluator? evaluator = null) => new UpdatePlanBuilder(new DependencyDiscovery(evaluator ?? new PlanningFixtureEvaluator(root)), source).BuildAsync(options ?? Options);
    
    public void Dispose() { Directory.Delete(root, true); }
}
// Deterministic evaluator for simple XML fixtures. Real MSBuild integration is covered separately.

internal sealed class PlanningFixtureEvaluator(string root) : IProjectEvaluator {
    public Task<IReadOnlyList<EvaluatedTarget>> EvaluateAsync(string path, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        var doc = XDocument.Load(path);
        string? Prop(string n) => doc.Descendants(n).FirstOrDefault(e => e.Parent?.Name.LocalName == "PropertyGroup")?.Value;
        var current = Path.GetDirectoryName(path)!;
        string? centralPath = null;
        
        while (PathRules.IsWithin(root, current)) {
            var candidate = Path.Combine(current, "Directory.Packages.props");
            
            if (File.Exists(candidate)) { 
                centralPath = candidate; 
                break; 
            }
            
            if (PathRules.Comparer.Equals(current, root)) { 
                break; 
            }
            
            current = Path.GetDirectoryName(current)!;
        }
        
        var props = centralPath == null 
            ? null 
            : XDocument.Load(centralPath);
        
        var central = props?.Descendants("ManagePackageVersionsCentrally").Any(e => e.Value == "true") == true;
        EvaluatedItem Item(XElement e, string file) => new(XmlWorkspace.Identity(e)!, file, XmlWorkspace.Field(e, "Version"), XmlWorkspace.Field(e, "VersionOverride"), XmlWorkspace.Field(e, "VersionsBehind"));
        var packages = doc.Descendants("PackageReference").Select(e => Item(e, path)).ToArray();
        var centralVersions = props?.Descendants("PackageVersion").Select(e => Item(e, centralPath!)).ToArray() ?? [];
        var references = doc.Descendants("ProjectReference").Select(e => Item(e, path) with { FullPath = PathRules.Resolve(Path.GetDirectoryName(path)!, XmlWorkspace.Identity(e)!) }).ToArray();
        var frameworks = (Prop("TargetFrameworks") ?? Prop("TargetFramework") ?? "").Split(';');
        IReadOnlyList<EvaluatedTarget> targets = frameworks.Select(t => new EvaluatedTarget(t, Prop("SauceryNuGetOptIn") == "true", central, Prop("PackageVersion"), Path.GetFileNameWithoutExtension(path), packages, centralVersions, references)).ToArray();
        
        return Task.FromResult(targets);
    }
}
