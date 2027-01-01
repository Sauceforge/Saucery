using System.Text.Json;
using RestSharp;
using RestSharp.Authenticators;
using Saucery.Core.RestAPI.TestStatus;
using Saucery.Core.Util;

namespace Saucery.Core.RestAPI.SupportedPlatforms;

public class SauceLabsRealDeviceAcquirer : RestBase {
    public SauceLabsRealDeviceAcquirer()
    {
        RestClientOptions clientOptions = new(SauceryConstants.SAUCE_REAL_DEVICE_REST_BASE)
        {
            Authenticator = new HttpBasicAuthenticator(UserName, AccessKey)
        };

        Client = new RestClient(clientOptions);
    }

    // Keep the published virtual method and its optional cancellation argument.
#pragma warning disable S2360
    public virtual async Task<List<SupportedPlatform>?> AcquireRealDevicePlatforms(CancellationToken ct = default) {
#pragma warning restore S2360
        var json = await GetJsonResponseAsync(SauceryConstants.SUPPORTED_REALDEVICE_PLATFORMS_REQUEST, ct).ConfigureAwait(false);
        var supportedPlatforms = JsonSerializer.Deserialize<List<SupportedPlatform>>(json!, JsonOptions);
        
        return supportedPlatforms;
    }

    // Keep the published virtual method and its optional cancellation argument.
#pragma warning disable S2360
    public virtual async Task<RealDeviceJobs?> AcquireRealDeviceJobs(CancellationToken ct = default) {
#pragma warning restore S2360
        var json = await GetJsonResponseAsync(SauceryConstants.RD_JOBS_REQUEST, ct).ConfigureAwait(false);
        var realDeviceJobs = JsonSerializer.Deserialize<RealDeviceJobs>(json!, JsonOptions);

        return realDeviceJobs;
    }
}
