using System.Text;
using System.Xml;
using System.Xml.Linq;
using NuGet.Versioning;

namespace Saucery.NuGet.Pipeline.Planning;

public sealed class XmlWorkspace {
    sealed record Entry(byte[] Original, XDocument Document);
    readonly Dictionary<string, Entry> entries = new(PathRules.Comparer);
    readonly HashSet<string> changed = new(PathRules.Comparer);
    public XDocument Read(string path) {
        path = Path.GetFullPath(path);
        if (!entries.TryGetValue(path, out var entry)) {
            var bytes = File.ReadAllBytes(path);
            using var stream = new MemoryStream(bytes);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            entry = new(bytes, XDocument.Load(reader, LoadOptions.PreserveWhitespace));
            entries.Add(path, entry);
        }

        return entry.Document;
    }
    
    public static string? Attribute(XElement element, string name) => element.Attributes().FirstOrDefault(a => string.Equals(a.Name.LocalName, name, StringComparison.OrdinalIgnoreCase))?.Value;
    
    public static string? Field(XElement element, string name) => Attribute(element, name) ?? element.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value;
    
    public static string? Identity(XElement e) => Attribute(e, "Include") ?? Attribute(e, "Update");
    
    public static bool LiteralVersion(string? value) => !string.IsNullOrWhiteSpace(value) && NuGetVersion.TryParse(value, out _);
    
    public static int? Behind(string? text) => int.TryParse(text, out var value) && value >= 0 ? value : null;
    
    public static bool Equal(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    
    public static HashSet<string> Exclusions(XDocument doc) => doc.Descendants().Where(e => e.Name.LocalName is "SauceryNuGetExcludePackage" or "SauceryNuGetExclude").Select(e => Identity(e) ?? e.Value.Trim()).Where(x => !string.IsNullOrWhiteSpace(x)).ToHashSet(StringComparer.OrdinalIgnoreCase);
    
    public IEnumerable<VersionDeclaration> Declarations(string path, bool central) {
        var doc = Read(path);
        var excluded = Exclusions(doc);
        var elements = doc.Descendants().ToArray();
        for (int i = 0; i < elements.Length; i++) {
            var e = elements[i];

            if (e.Name.LocalName != (central ? "PackageVersion" : "PackageReference")) { 
                continue; 
            }
            
            var id = Identity(e);
            
            if (string.IsNullOrWhiteSpace(id) || id.Contains('$') || id.Contains(';') || id.Contains('*')) {
                continue; 
            }
            
            var field = !central && Field(e, "VersionOverride") != null ? "VersionOverride" : "Version";
            var version = Field(e, field);
            
            if (!LiteralVersion(version)) { 
                continue; 
            }
            
            yield return new(new(path, i, field), id, version!, central, Behind(Field(e, "VersionsBehind")), excluded.Contains(id));
        }
    }

    public SourceKey? FindOwnVersion(string path, string value) {
        var elements = Read(path).Descendants().ToArray();
        var matches = elements.Select((e, i) => (e, i)).Where(x => x.e.Name.LocalName == "PackageVersion" && x.e.Parent?.Name.LocalName == "PropertyGroup" && Equal(x.e.Value.Trim(), value) && LiteralVersion(x.e.Value.Trim())).ToArray();
        
        // Never write an ambiguous or inherited property.
        if (matches.Length != 1 || matches[0].e.AncestorsAndSelf().Any(e => Attribute(e, "Condition") != null)) { 
            return null; 
        }
        
        return new(path, matches[0].i, "#text");
    }
    
    public void AddOwnVersion(string path, string version) {
        var doc = Read(path);
        var root = doc.Root ?? throw new InvalidOperationException("Missing project root.");
        var group = root.Elements().FirstOrDefault(e => e.Name.LocalName == "PropertyGroup" && Attribute(e, "Condition") == null);
        
        if (group == null) {
            group = new XElement(root.Name.Namespace + "PropertyGroup"); root.Add(group); 
        }
        
        group.Add(new XElement(root.Name.Namespace + "PackageVersion", version));
        changed.Add(path);
    }

    public void Replace(SourceKey key, string expected, string value) {
        var e = Read(key.Path).Descendants().ElementAt(key.ElementIndex);
        var actual = key.Field == "#text" ? e.Value : Field(e, key.Field);
        
        if (!Equal(actual?.Trim(), expected)) { 
            throw new InvalidOperationException($"Stale declaration: {key.Path}, {key.ElementIndex}."); 
        }
        
        if(key.Field == "#text") { 
            e.Value = value; 
        } else {
            var attr = e.Attributes().FirstOrDefault(a => Equal(a.Name.LocalName, key.Field));
            
            if(attr != null) {
                attr.Value = value;
            } else {
                e.Elements().Single(x => x.Name.LocalName == key.Field).Value = value;
            }
        }
        changed.Add(key.Path);
    }
    
    public IReadOnlyList<PlannedFile> GetPlannedFiles() 
        => [.. changed.OrderBy(x => x, PathRules.Comparer).Select(path => {
            var entry = entries[path];
        
            // Preserve whitespace, newline style and the original encoding/BOM where practical.
            var bytes = entry.Original;
            var declarationEncoding = entry.Document.Declaration?.Encoding;

            Encoding encoding = bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xfe }) 
                ? new UnicodeEncoding(false, true) 
                : bytes.AsSpan().StartsWith(new byte[] { 0xfe, 0xff }) 
                    ? new UnicodeEncoding(true, true) 
                    : string.Equals(declarationEncoding, "utf-16", StringComparison.OrdinalIgnoreCase) 
                        ? new UnicodeEncoding(false, false) 
                        : new UTF8Encoding(bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }));
        
            if (declarationEncoding != null && !new[] { "utf-8", "utf-16", "utf-16le", "utf-16be" }.Contains(declarationEncoding, StringComparer.OrdinalIgnoreCase)) {
                throw new InvalidOperationException($"Unsupported XML encoding {declarationEncoding} in {path}.");
            }

            using var stream = new MemoryStream();
            using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = encoding, OmitXmlDeclaration = entry.Document.Declaration == null, Indent = false, NewLineHandling = NewLineHandling.Replace, NewLineChars = encoding.GetString(bytes).Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n" })) entry.Document.Save(writer);
        
            return new PlannedFile(path, bytes, stream.ToArray());
        })];
}
