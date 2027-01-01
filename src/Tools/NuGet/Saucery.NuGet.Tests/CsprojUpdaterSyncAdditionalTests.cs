using Saucery.NuGet.Core;

namespace Saucery.NuGet.Tests;

public class CsprojUpdaterSyncAdditionalTests
{
    private const string OptedInCsprojWithDependencyOnly = """
        <?xml version="1.0" encoding="utf-8"?>
        <Project Sdk="Microsoft.NET.Sdk">
          <ItemGroup>
            <PackageReference Include="Saucery.NuGet" Version="1.0.0" />
            <PackageReference Include="TUnit" Version="2.0.0" />
          </ItemGroup>
        </Project>
        """;

    private static readonly string[] tunitVersions = ["2.0.0", "3.0.0"];

    [Fact]
    public async Task UpdateAsync_SyncWithDependency_DryRun_DoesNotModifyFile_ButReportsNewPackageVersion() {
        var path = WriteTempCsproj(OptedInCsprojWithDependencyOnly);
        try {
            var original = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
            var apiClient = new StubNuGetApiClient(new Dictionary<string, string[]> {
            { "TUnit", tunitVersions }
        });

            var updater = new CsprojUpdater(apiClient);
            var result = await updater.UpdateAsync(
                path,
                dryRun: true,
                syncWithPackageId: "TUnit",
                ct: TestContext.Current.CancellationToken);

            Assert.True(result.Success);
            Assert.Equal("3.0.0", result.NewPackageVersion);

            Assert.Equal(2, result.Updates.Count);

            var dependencyUpdate = Assert.Single(result.Updates, x => x.PackageId == "TUnit");
            Assert.Equal("2.0.0", dependencyUpdate.FromVersion);
            Assert.Equal("3.0.0", dependencyUpdate.ToVersion);

            var packageVersionUpdate = Assert.Single(result.Updates, x => x.PackageId == "PackageVersion");
            Assert.Equal(string.Empty, packageVersionUpdate.FromVersion);
            Assert.Equal("3.0.0", packageVersionUpdate.ToVersion);

            var written = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
            Assert.Equal(original, written);
        } finally {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task UpdateAsync_SyncWithDependency_DependencyNotPresent_NoChange()
    {
        var content = """
        <?xml version="1.0" encoding="utf-8"?>
        <Project Sdk="Microsoft.NET.Sdk">
          <ItemGroup>
            <PackageReference Include="Saucery.NuGet" Version="1.0.0" />
            <PackageReference Include="Other" Version="1.2.3" />
          </ItemGroup>
        </Project>
        """;

        var path = WriteTempCsproj(content);
        try {
            var apiClient = new StubNuGetApiClient(new Dictionary<string, string[]> {
                { "TUnit", tunitVersions }
            });

            var updater = new CsprojUpdater(apiClient);
            var result = await updater.UpdateAsync(path, syncWithPackageId: "TUnit", ct: TestContext.Current.CancellationToken);

            Assert.True(result.Success);
            Assert.Empty(result.Updates);
            Assert.Null(result.NewPackageVersion);
            var written = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
            Assert.DoesNotContain("<PackageVersion>", written);
        } finally {
            File.Delete(path);
        }
    }

    private static string WriteTempCsproj(string content) {
        var path = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.csproj");
        File.WriteAllText(path, content);
        return path;
    }

    private sealed class StubNuGetApiClient(Dictionary<string, string[]> data) : INuGetApiClient {
        public Task<IReadOnlyList<string>> GetAvailableVersionsAsync(string packageId, CancellationToken cancellationToken = default) {
            cancellationToken.ThrowIfCancellationRequested();
            var versions = data.TryGetValue(packageId, out var list) ? list : [];
            return Task.FromResult<IReadOnlyList<string>>(versions);
        }
    }
}
