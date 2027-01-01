using System.Text.RegularExpressions;

namespace Saucery.CoverageGapRemediator;

internal sealed class RepositoryModel
{
    private readonly RepositoryContext context;
    private readonly Dictionary<string, string[]> lines;

    public RepositoryModel(RepositoryContext context, Dictionary<string, string[]> lines, IReadOnlyList<PlatformPrototype> prototypes)
    {
        this.context = context;
        this.lines = lines;
        Prototypes = prototypes;
    }

    public IReadOnlyList<PlatformPrototype> Prototypes { get; }

    public static RepositoryModel Build(RepositoryContext context)
    {
        var files = Directory.EnumerateFiles(context.Core, "*.cs", SearchOption.AllDirectories)
            .Concat(context.TestRoots.SelectMany(root => Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var lines = files.ToDictionary(context.RelativeToSource, File.ReadAllLines, StringComparer.OrdinalIgnoreCase);
        var products = files.Where(x => x.Replace('\\', '/').Contains("/ConcreteProducts/", StringComparison.OrdinalIgnoreCase)).ToArray();
        var prototypes = new List<PlatformPrototype>();

        foreach(var productFile in products)
        {
            var source = File.ReadAllText(productFile);
            var typeMatch = Regex.Match(source, @"\bclass\s+(?<type>[A-Za-z_][A-Za-z0-9_]*Platform)\b");
            if(!typeMatch.Success)
            {
                continue;
            }

            var productType = typeMatch.Groups["type"].Value;
            var stem = productType[..^"Platform".Length];
            var stemMatch = Regex.Match(stem, @"^(?<prefix>[A-Za-z_]+?)(?<digits>\d+)?$");
            if(!stemMatch.Success)
            {
                continue;
            }

            var prefix = stemMatch.Groups["prefix"].Value;
            var digits = stemMatch.Groups["digits"].Value;
            var family = FamilyFromPrefix(prefix);
            var creatorType = productType + "Creator";
            var creatorFile = FindFileContaining(files, $"class {creatorType}");
            var browserCreatorType = string.IsNullOrEmpty(digits) ? prefix + "BrowserCreator" : null;
            var browserCreatorFile = browserCreatorType is null ? null : FindFileContaining(files, $"class {browserCreatorType}");
            var helpers = FindHelpers(lines, prefix, family);
            var refs = FindRegistrations(lines, productType, creatorType, browserCreatorType, family, digits, helpers);
            var version = InferVersion(refs, prefix, digits);
            var kind = prefix.Equals("IOS", StringComparison.OrdinalIgnoreCase) || prefix.Equals("Android", StringComparison.OrdinalIgnoreCase)
                ? PlatformRequirementKind.MobileExactVersion
                : PlatformRequirementKind.DesktopPlatform;

            prototypes.Add(new PlatformPrototype(
                family, prefix, version, kind, productType, context.RelativeToSource(productFile),
                creatorFile is null ? null : creatorType, creatorFile is null ? null : context.RelativeToSource(creatorFile),
                browserCreatorFile is null ? null : browserCreatorType, browserCreatorFile is null ? null : context.RelativeToSource(browserCreatorFile),
                refs, helpers, VersionNumber(version)));
        }

        return new RepositoryModel(context, lines, prototypes);
    }

    public PlatformPrototype FindBestAnalogue(CoverageDiscrepancy target)
    {
        var candidates = Prototypes.Where(p => KindCompatible(p, target)).ToArray();
        if(candidates.Length == 0)
        {
            throw new InvalidDataException($"No repository prototype can model {target.DisplayName}.");
        }

        var targetNumber = VersionNumber(target.Version);
        var targetIsVersioned = !string.IsNullOrWhiteSpace(target.Version);

        return candidates
            .OrderByDescending(p => FamilyEquivalent(p.Family, target.Family))
            // Architecture shape is more important than how many registrations a prototype happens to have.
            // An unversioned desktop family (for example ChromiumOS) should be modelled from an
            // unversioned desktop family (for example Linux), not from Mac27/Windows11.
            .ThenByDescending(p => target.Kind != PlatformRequirementKind.DesktopPlatform ||
                                   targetIsVersioned == !string.IsNullOrWhiteSpace(p.Version))
            .ThenBy(p => IsZeroVersion(targetNumber) || IsZeroVersion(p.VersionNumber) ? 0 : Math.Abs(p.VersionNumber - targetNumber))
            .ThenByDescending(p => p.Registrations.Count)
            .First();
    }

    public PlatformPrototype FindObsoletePrototype(CoverageDiscrepancy target)
    {
        var candidates = Prototypes
            .Where(p => FamilyEquivalent(p.Family, target.Family))
            .ToArray();

        if(candidates.Length == 0)
        {
            throw new InvalidDataException($"No repository prototype matches obsolete platform {target.DisplayName}.");
        }

        var targetMajor = Major(target.Version);
        var targetNumber = VersionNumber(target.Version);
        var wildcard = target.Kind == PlatformRequirementKind.MobileMajorWildcard;

        var best = candidates
            .OrderByDescending(p =>
                wildcard
                    ? Major(p.Version) == targetMajor
                    : VersionsEquivalent(p.Version, target.Version))
            .ThenBy(p =>
                IsZeroVersion(targetNumber) || IsZeroVersion(p.VersionNumber)
                    ? double.MaxValue
                    : Math.Abs(p.VersionNumber - targetNumber))
            .ThenByDescending(p => p.Registrations.Count)
            .First();

        if(wildcard && Major(best.Version) != targetMajor)
        {
            throw new InvalidDataException($"No repository prototype matches obsolete major version {target.DisplayName}.");
        }

        if(!wildcard && !VersionsEquivalent(best.Version, target.Version))
        {
            throw new InvalidDataException($"No repository prototype matches obsolete exact version {target.DisplayName}.");
        }

        return best;
    }

    private static string Major(string version) =>
        Regex.Match(version ?? string.Empty, @"^\d+").Value;

    private static bool VersionsEquivalent(string a, string b)
    {
        static string NormalizeVersion(string value) =>
            (value ?? string.Empty)
                .Trim()
                .Replace(".x", ".0", StringComparison.OrdinalIgnoreCase);

        return double.TryParse(NormalizeVersion(a), System.Globalization.NumberStyles.Number,
            System.Globalization.CultureInfo.InvariantCulture, out var av) &&
           double.TryParse(NormalizeVersion(b), System.Globalization.NumberStyles.Number,
            System.Globalization.CultureInfo.InvariantCulture, out var bv)
            ? Math.Abs(av - bv) < 0.0001
            : NormalizeVersion(a).Equals(NormalizeVersion(b), StringComparison.OrdinalIgnoreCase);
    }

    public IEnumerable<RegistrationSite> FindTargetSites(CoverageDiscrepancy discrepancy)
    {
        var tokens = TargetTokens(discrepancy).Where(x => x.Length >= 2).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach(var (file, fileLines) in lines)
        {
            for(var i = 0; i < fileLines.Length; i++)
            {
                if(tokens.Any(t => fileLines[i].Contains(t, StringComparison.OrdinalIgnoreCase)))
                {
                    yield return new RegistrationSite(file, i, fileLines[i]);
                }
            }
        }
    }

    private static bool KindCompatible(PlatformPrototype p, CoverageDiscrepancy target) 
        => target.Kind == PlatformRequirementKind.DesktopPlatform
            ? p.Kind == PlatformRequirementKind.DesktopPlatform
            : p.Family is "Android" or "iOS" || p.Kind == PlatformRequirementKind.MobileExactVersion;

    private static bool FamilyEquivalent(string a, string b) => Normalize(a) == Normalize(b);
    private static string Normalize(string value) => Regex.Replace(value, "[^A-Za-z0-9]", "").ToUpperInvariant();

    private static string FamilyFromPrefix(string prefix) => prefix.ToUpperInvariant() switch
    {
        "IOS" => "iOS",
        "MAC" or "MACOS" => "macOS",
        _ => prefix
    };

    private static string? FindFileContaining(IEnumerable<string> files, string needle) =>
        files.FirstOrDefault(f => File.ReadAllText(f).Contains(needle, StringComparison.Ordinal));

    private static IReadOnlyList<RegistrationSite> FindRegistrations(
        IReadOnlyDictionary<string, string[]> files,
        string productType,
        string creatorType,
        string? browserCreatorType,
        string family,
        string digits,
        IReadOnlyList<MethodSite> helpers)
    {
        var helperRanges = helpers
            .GroupBy(h => h.File, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => g.Select(h => (h.StartLine, h.EndLine)).ToArray(),
                StringComparer.OrdinalIgnoreCase);

        var helperNames = helpers
            .Select(h => Regex.Match(h.Text, @"\b(?:private|internal|public|protected)\s+(?:static\s+)?[^\r\n(]+\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*\("))
            .Where(m => m.Success)
            .Select(m => m.Groups["name"].Value)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var result = new List<RegistrationSite>();
        foreach(var (file, lines) in files)
        {
            if(file.Contains("/ConcreteProducts/", StringComparison.OrdinalIgnoreCase) ||
               file.Contains("/ConcreteCreators/", StringComparison.OrdinalIgnoreCase) ||
               file.Contains("/Browsers/ConcreteCreators/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var isTestFile = file.StartsWith(RepositoryContext.TestsDirectory, StringComparison.OrdinalIgnoreCase);

            for(var i = 0; i < lines.Length; i++)
            {
                if(helperRanges.TryGetValue(file, out var ranges) && ranges.Any(r => i >= r.StartLine && i <= r.EndLine))
                {
                    continue;
                }

                var line = lines[i];
                var direct = line.Contains(productType, StringComparison.Ordinal) ||
                             line.Contains(creatorType, StringComparison.Ordinal) ||
                             (browserCreatorType is not null && line.Contains(browserCreatorType, StringComparison.Ordinal));

                // A Core registration must have structural evidence: either a direct type/creator
                // reference or an invocation of a helper method that belongs to this prototype.
                // Never use family-name heuristics in production code; that is what caused an
                // inferred ChromiumOS repair to corrupt OnDemand/AndroidPlatform.cs.
                var helperInvocation = helperNames.Any(name =>
                    line.Contains(name + "(", StringComparison.Ordinal));

                // Test data often contains only literal platform names/versions, so a narrow
                // semantic fallback is permitted there only.
                var semanticTest = isTestFile &&
                                   line.Contains(family, StringComparison.OrdinalIgnoreCase) &&
                                   (line.Contains("Platform", StringComparison.OrdinalIgnoreCase) ||
                                    line.Contains("Browser", StringComparison.OrdinalIgnoreCase) ||
                                    line.Contains("Device", StringComparison.OrdinalIgnoreCase));
                var versionedTest = isTestFile &&
                                    !string.IsNullOrEmpty(digits) && line.Any(char.IsDigit) &&
                                    (line.Contains("Platform", StringComparison.OrdinalIgnoreCase) ||
                                     line.Contains("Device", StringComparison.OrdinalIgnoreCase));

                if(direct || helperInvocation || semanticTest || versionedTest)
                {
                    result.Add(new RegistrationSite(file, i, line));
                }
            }
        }
        return result;
    }

    private static string InferVersion(IReadOnlyList<RegistrationSite> refs, string prefix, string digits)
    {
        if(string.IsNullOrEmpty(digits))
        {
            return string.Empty;
        }
        var quoted = refs.SelectMany(r => Regex.Matches(r.Line, "\\\"(?<v>\\d+(?:\\.\\d+)?)(?:\\.x)?\\\"").Select(m => m.Groups["v"].Value))
            .Where(v => VersionDigits(v) == digits || v.Split('.')[0] == digits)
            .OrderByDescending(v => v.Contains('.'))
            .FirstOrDefault();
        
        return quoted is not null
            ? quoted.Contains('.') ? quoted : quoted + (prefix is "IOS" or "Android" ? ".0" : "")
            : DecodeDigits(prefix, digits);
    }

    private static string DecodeDigits(string prefix, string digits) 
        => prefix is "IOS" or "Android"
            ? digits.Length >= 3
                ? digits[..^1] + "." + digits[^1]
                : digits is "51" or "71" or "81"
                    ? digits[0] + "." + digits[1]
                    : digits + ".0"
            : prefix.Equals("Windows", StringComparison.OrdinalIgnoreCase) &&
               digits == "81"
                ? "8.1"
                : digits;

    internal static string VersionDigits(string version)
    {
        var clean = version.Trim().Replace(".x", "", StringComparison.OrdinalIgnoreCase);
        var parts = clean.Split('.', StringSplitOptions.RemoveEmptyEntries);
        
        return parts.Length == 0 
            ? string.Empty 
            : parts.Length == 1 || parts[1] == "0" ? parts[0] : parts[0] + parts[1];
    }

    // Zero is the sentinel for an unknown version; use the smallest positive double
    // so this check preserves the original exact-zero semantics, including negative zero.
    private static bool IsZeroVersion(double value) => Math.Abs(value) < double.Epsilon;

    internal static double VersionNumber(string version)
    {
        var clean = version.Replace(".x", ".0", StringComparison.OrdinalIgnoreCase);
        return double.TryParse(clean, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : 0;
    }

    private static IReadOnlyList<MethodSite> FindHelpers(IReadOnlyDictionary<string, string[]> files, string prefix, string family)
    {
        var result = new List<MethodSite>();
        foreach(var (file, lines) in files.Where(x => x.Key.StartsWith(RepositoryContext.CoreDirectory + "/", StringComparison.OrdinalIgnoreCase)))
        {
            var i = 0;
            while(i < lines.Length)
            {
                if(!lines[i].Contains(prefix, StringComparison.OrdinalIgnoreCase) && !lines[i].Contains(family, StringComparison.OrdinalIgnoreCase))
                {
                    i++;
                    continue;
                }

                if(!Regex.IsMatch(lines[i], @"\b(?:private|internal|public)\s+static\b") || !lines[i].Contains('('))
                {
                    i++;
                    continue;
                }
                var end = FindMethodEnd(lines, i);
                result.Add(new MethodSite(file, i, end, string.Join(Environment.NewLine, lines[i..(end + 1)])));
                i = end + 1;
            }
        }
        return result;
    }

    private static int FindMethodEnd(string[] lines, int start)
    {
        if(lines[start].Contains("=>"))
        {
            for(var i = start; i < lines.Length; i++)
            {
                if(lines[i].TrimEnd().EndsWith(';'))
                {
                    return i;
                }
            }
            return start;
        }

        var depth = 0;
        var opened = false;
        for(var i = start; i < lines.Length; i++)
        {
            depth += lines[i].Count(c => c == '{');
            if(lines[i].Contains('{'))
            {
                opened = true;
            }
            depth -= lines[i].Count(c => c == '}');
            if(opened && depth <= 0)
            {
                return i;
            }
        }
        return start;
    }

    private static IEnumerable<string> TargetTokens(CoverageDiscrepancy d)
    {
        yield return d.Family;
        yield return d.DisplayName;
        if(!string.IsNullOrEmpty(d.Version))
        {
            yield return d.Version.Replace(".x", "", StringComparison.OrdinalIgnoreCase);
        }
        var id = Regex.Replace(d.Family, "[^A-Za-z0-9]", "");
        if(id.Length > 0)
        {
            yield return id;
        }
    }
}
