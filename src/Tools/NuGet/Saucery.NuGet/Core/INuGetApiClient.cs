namespace Saucery.NuGet.Core; 

public interface INuGetApiClient {
    Task<IReadOnlyList<string>> GetAvailableVersionsAsync(string packageId) =>
        GetAvailableVersionsAsync(packageId, CancellationToken.None);

    Task<IReadOnlyList<string>> GetAvailableVersionsAsync(string packageId, CancellationToken ct);
}
