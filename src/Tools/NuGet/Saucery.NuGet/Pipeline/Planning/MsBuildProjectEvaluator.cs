using System.Diagnostics;
using System.Text.Json;

namespace Saucery.NuGet.Pipeline.Planning;

public sealed class MsBuildProjectEvaluator : IProjectEvaluator {
    public async Task<IReadOnlyList<EvaluatedTarget>> EvaluateAsync(string path, CancellationToken cancellationToken) {
        using var outer = await Evaluate(path, null, false, cancellationToken);
        var properties = outer.RootElement.GetProperty("Properties");
        var frameworks = (Get(properties, "TargetFrameworks") ?? "").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        
        if(frameworks.Length == 0) {
            frameworks = [Get(properties, "TargetFramework") ?? ""];
        }
        
        List<EvaluatedTarget> result = [];
        
        foreach (var framework in frameworks.Distinct(StringComparer.OrdinalIgnoreCase)) {
            using var doc = await Evaluate(path, framework, true, cancellationToken);
            var root = doc.RootElement;
            var props = root.GetProperty("Properties");
            var items = root.GetProperty("Items");
            result.Add(new(framework, IsTrue(Get(props, "SauceryNuGetOptIn")), IsTrue(Get(props, "ManagePackageVersionsCentrally")),
                Get(props, "PackageVersion"), Get(props, "PackageId"), ReadItems(items, "PackageReference"),
                ReadItems(items, "PackageVersion"), ReadItems(items, "ProjectReference")));
        }
        
        return result;
    }

    static bool IsTrue(string? value) 
        => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    
    static string? Get(JsonElement node, string key) 
        => node.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    
    static EvaluatedItem[] ReadItems(JsonElement items, string name) 
        => items.TryGetProperty(name, out var list) 
            ? [.. list.EnumerateArray().Select(i => new EvaluatedItem(Get(i, "Identity") ?? "", Get(i, "DefiningProjectFullPath") ?? "", Get(i, "Version"), Get(i, "VersionOverride"), Get(i, "VersionsBehind"), Get(i, "FullPath")))]
            : [];
    
    static async Task<JsonDocument> Evaluate(string path, string? framework, bool items, CancellationToken ct) {
        var psi = new ProcessStartInfo("dotnet") 
        {
            RedirectStandardOutput = true, 
            RedirectStandardError = true, 
            UseShellExecute = false, 
            CreateNoWindow = true, 
            WorkingDirectory = Path.GetDirectoryName(path)! 
        };

        foreach(var arg in new[]
        {
            "msbuild",
            path,
            "-nologo",
            "-verbosity:quiet",
            "-getProperty:TargetFramework,TargetFrameworks,SauceryNuGetOptIn,ManagePackageVersionsCentrally,PackageVersion,PackageId"
        }) {
            psi.ArgumentList.Add(arg);
        }

        if(items) {
            psi.ArgumentList.Add("-getItem:PackageReference,PackageVersion,ProjectReference");
        }

        if(!string.IsNullOrWhiteSpace(framework)) {
            psi.ArgumentList.Add("-property:TargetFramework=" + framework);
        }

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Cannot start dotnet msbuild.");
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        try {
            await process.WaitForExitAsync(ct);
        } catch(OperationCanceledException) {
            if(!process.HasExited) {
                process.Kill(true); 
                throw;
            }
        }
        var output = await stdout; 
        var error = await stderr;
        
        if (process.ExitCode != 0) { 
            throw new InvalidOperationException($"MSBuild evaluation failed for {path} ({framework}): {error}\n{output}"); 
        }

        // SDK first-run banners may precede the JSON. No targets are executed.
        int start = output.IndexOf('{'); 
        var end = output.LastIndexOf('}');
        
        if (start < 0 || end < start) { 
            throw new InvalidOperationException($"Expected MSBuild JSON for {path}: {output}"); 
        }
        
        return JsonDocument.Parse(output[start..(end + 1)]);
    }
}
