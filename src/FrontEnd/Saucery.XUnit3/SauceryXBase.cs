using OpenQA.Selenium;
using Saucery.Core.DataSources;
using Saucery.Core.Dojo;
using Saucery.Core.OnDemand;
using Saucery.Core.Options;
using Saucery.Core.Util;
using Xunit;
using Xunit.Sdk;

namespace Saucery.XUnit3;

public class SauceryXBase : IClassFixture<BaseFixture>, IDisposable {
    protected readonly BaseFixture _baseFixture;
    private string? _testName;
    private BrowserVersion? _browserVersion;
    protected readonly ITestContextAccessor _testContextAccessor;

    protected SauceryXBase(ITestContextAccessor contextAccessor, BaseFixture baseFixture) {
        _testContextAccessor = contextAccessor;
        _baseFixture = baseFixture;

    }

    protected async Task InitialiseDriver(BrowserVersion browserVersion, ITest test) {
        _browserVersion = browserVersion;
        _testName = BrowserVersion.GenerateTestName(browserVersion, test.TestCase.TestMethod?.MethodName!);

        // set up the desired options
        _baseFixture.OptionFactory = new OptionFactory(browserVersion);
        var tuple = _baseFixture.OptionFactory.CreateOptions(_testName);

        var driverInitialised = await _baseFixture.InitialiseDriver(tuple!, SauceryConstants.SELENIUM_COMMAND_TIMEOUT);

        while(!driverInitialised) {
            Console.WriteLine($"Driver failed to initialise: {_testName}.");
            driverInitialised = await _baseFixture.InitialiseDriver(tuple!, SauceryConstants.SELENIUM_COMMAND_TIMEOUT);
        }
        Console.WriteLine($"Driver successfully initialised: {_testName}.");
    }

    // IDisposable must finish teardown before returning to the test runner.
    public void Dispose() {
        try {
            if (_baseFixture.Driver != null) {
                var passed = _testContextAccessor.Current?.TestState?.Result == TestResult.Passed;
                var testName = _testName;

                if (_browserVersion!.IsARealDevice()) {
                    // Do not block a continuation that needs the test runner's synchronization context.
                    Task.Run(async () => {
                        var realDeviceJobs = await _baseFixture.SauceLabsRealDeviceAcquirer.AcquireRealDeviceJobs().ConfigureAwait(false);
                        var jobs = realDeviceJobs?.entities?.FindAll(x => string.Equals(x.name, testName, StringComparison.Ordinal));
                        if (jobs != null) {
                            foreach (var job in jobs) {
                                await _baseFixture.SauceLabsRealDeviceStatusNotifier.NotifyRealDeviceStatus(job.id, passed).ConfigureAwait(false);
                            }
                        }
                    }).GetAwaiter().GetResult();
                } else {
                    var sessionId = _baseFixture.Driver.SessionId.ToString();
                    Task.Run(() => _baseFixture.SauceLabsEmulatedStatusNotifier.NotifyEmulatedStatus(sessionId, passed))
                        .GetAwaiter().GetResult();
                }

                _baseFixture.Driver.Quit();
                GC.SuppressFinalize(this);
            }
        } catch (WebDriverException) {
            Console.WriteLine("Caught WebDriverException, quitting driver.");
            _baseFixture.Driver?.Quit();
        } finally {
            _testName = null;
        }
    }

    protected static IEnumerable<object[]> GetAllCombinations(object[] data) {
        List<object[]> allCombinations = [];

        foreach(var platform in SauceryTestData.Items) {
            allCombinations
                .AddRange(data
                    .Select(datum => (object[])[platform, datum]));
        }

        return allCombinations;
    }
}

/*
* Copyright Andrew Gray, SauceForge
* Date: 31st May 2025
* 
*/
