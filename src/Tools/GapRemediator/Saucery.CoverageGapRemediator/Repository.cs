using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Text;

namespace Saucery.CoverageGapRemediator;

internal static class RepositoryLocator
{
    public static string Resolve(string? configured)
    {
        if(!string.IsNullOrWhiteSpace(configured))
        {
            var root = Path.GetFullPath(configured);
            Validate(root);
            return root;
        }

        foreach(var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory }.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            for(var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                if (IsRoot(dir.FullName))
                {
                    return dir.FullName;
                }
            }
        }

        throw new DirectoryNotFoundException($"Could not locate a Saucery repository root containing {RepositoryContext.SourceDirectory}/{RepositoryContext.CoreDirectory} and {RepositoryContext.SourceDirectory}/{RepositoryContext.TestsDirectory}. Supply --repo-root <path>.");
    }

    private static void Validate(string root)
    {
        if (!IsRoot(root))
        {
            throw new DirectoryNotFoundException(
                $"'{root}' does not contain {RepositoryContext.SourceDirectory}/{RepositoryContext.CoreDirectory} and {RepositoryContext.SourceDirectory}/{RepositoryContext.TestsDirectory}.");
        }
    }

    private static bool IsRoot(string root) =>
        Directory.Exists(Path.Combine(root, RepositoryContext.SourceDirectory, RepositoryContext.CoreDirectory)) &&
        Directory.Exists(Path.Combine(root, RepositoryContext.SourceDirectory, RepositoryContext.TestsDirectory));
}

/// <summary>
/// Repository layout: <see cref="Root"/> holds README.md and the coverage report, and every
/// project folder lives under <see cref="Source"/>, grouped by solution folder. Paths given to
/// <see cref="PathFromSource"/> and returned by <see cref="RelativeToSource"/> are relative to
/// <see cref="Source"/>, for example "Core/Saucery.Core/Dojo/DojoExtensions.cs".
/// </summary>
internal sealed class RepositoryContext(string root)
{
    public const string SourceDirectory = "src";
    public const string CoreDirectory = "Core/Saucery.Core";
    public const string TestsParentDirectory = "Testing/Core";
    public const string TestsDirectory = TestsParentDirectory + "/Saucery.Core.Tests";
    public const string XUnit3TestsDirectory = TestsParentDirectory + "/Saucery.Core.Tests.XUnitv3";
    public const string ReporterDirectory = "Tools/GapReporter/Saucery.CoverageGapReporter";

    public string Root { get; } = root;
    public string Source => Path.Combine(Root, SourceDirectory);
    public string Core => PathFromSource(CoreDirectory);
    public string Tests => PathFromSource(TestsDirectory);
    public string XUnit3Tests => PathFromSource(XUnit3TestsDirectory);
    public string ReporterProject => PathFromSource($"{ReporterDirectory}/Saucery.CoverageGapReporter.csproj");

    public IReadOnlyList<string> TestRoots =>
        Directory.EnumerateDirectories(PathFromSource(TestsParentDirectory), "Saucery.Core.Tests*", SearchOption.TopDirectoryOnly)
            .Where(path => Directory.EnumerateFiles(path, "*.csproj", SearchOption.TopDirectoryOnly).Any())
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public IReadOnlyList<string> TestProjects =>
        TestRoots
            .SelectMany(path => Directory.EnumerateFiles(path, "*.csproj", SearchOption.TopDirectoryOnly))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public string PathFromSource(string relative) => Path.GetFullPath(Path.Combine(Source, relative.Replace('/', Path.DirectorySeparatorChar)));
    public string RelativeToSource(string path) => Path.GetRelativePath(Source, path).Replace('\\', '/');
}

internal sealed class RepositoryTransaction
{
    private readonly Dictionary<string, byte[]?> originals = new(StringComparer.OrdinalIgnoreCase);
    private bool completed;

    public void Capture(string path)
    {
        path = Path.GetFullPath(path);
        if(!originals.ContainsKey(path))
        {
            originals[path] = File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
    }

    public void WriteText(string path, string text)
    {
        Capture(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, new UTF8Encoding(false));
    }

    public void Delete(string path)
    {
        Capture(path);
        if(File.Exists(path))
        {
            File.Delete(path);
        }
    }

    public void Rollback() {
        if(completed) {
            return;
        }

        foreach(var (path, bytes) in originals.Reverse())
        {
            if(bytes is null)
            {
                if(File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            else { 
                Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, bytes); 
            }
        }
        completed = true;
    }

    public void Commit() => completed = true;
}

internal sealed class ChangeCollector(RepositoryContext context, RepositoryTransaction transaction)
{
    private readonly HashSet<string> changed = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> created = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> deleted = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<string> ChangedFiles => changed;
    public IReadOnlyCollection<string> CreatedFiles => created;
    public IReadOnlyCollection<string> DeletedFiles => deleted;

    public string Read(string relative) => File.ReadAllText(context.PathFromSource(relative));

    public void Write(string relative, string content)
    {
        var path = context.PathFromSource(relative);
        var existed = File.Exists(path);
        if(path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        {
            CSharpGuard.AssertValid(content, path);
        }
        var old = existed ? File.ReadAllText(path) : null;
        if(old == content)
        {
            return;
        }
        transaction.WriteText(path, content);
        (existed ? changed : created).Add(context.RelativeToSource(path));
    }

    public void Modify(string relative, Func<string, string> edit)
    {
        var path = context.PathFromSource(relative);
        if(!File.Exists(path))
        {
            throw new FileNotFoundException($"Required source file was not found: {relative}", path);
        }
        Write(relative, edit(File.ReadAllText(path)));
    }

    public void Delete(string relative)
    {
        var path = context.PathFromSource(relative);
        if(!File.Exists(path))
        {
            return;
        }
        transaction.Delete(path);
        deleted.Add(context.RelativeToSource(path));
    }
}

internal static class CSharpGuard
{
    public static void AssertValid(string source, string file)
    {
        var errors = CSharpSyntaxTree.ParseText(source, path: file).GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error).ToArray();
        if(errors.Length > 0)
        {
            throw new InvalidDataException($"Generated invalid C# in {file}:{Environment.NewLine}{string.Join(Environment.NewLine, errors)}");
        }
    }
}
