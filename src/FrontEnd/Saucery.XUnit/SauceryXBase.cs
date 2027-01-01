using System.Reflection;
using OpenQA.Selenium;
using Saucery.Core.DataSources;
using Saucery.Core.Dojo;
using Saucery.Core.OnDemand;
using Saucery.Core.Options;
using Saucery.Core.Util;

namespace Saucery.XUnit;

public class SauceryXBase : XunitContextBase, IClassFixture<BaseFixture>, IDisposable {
    protected readonly BaseFixture BaseFixture;
    private string? _testName;
    private readonly ITestOutputHelper _outputHelper;
    private BrowserVersion? _browserVersion;

    protected SauceryXBase(ITestOutputHelper outputHelper, BaseFixture baseFixture) : base(outputHelper) {
        BaseFixture = baseFixture;
        _outputHelper = outputHelper;
    }

    // Return Task so callers can await driver initialization.
    protected async Task InitialiseDriver(BrowserVersion browserVersion)
    {
        _browserVersion = browserVersion;
        _testName = BrowserVersion.GenerateTestName(browserVersion, GetTestName());

        // set up the desired options
        BaseFixture.OptionFactory = new OptionFactory(browserVersion);
        var tuple = BaseFixture.OptionFactory.CreateOptions(_testName);

        var driverInitialised = await BaseFixture.InitialiseDriver(tuple!, SauceryConstants.SELENIUM_COMMAND_TIMEOUT);

        while (!driverInitialised)
        {
            Console.WriteLine($"Driver failed to initialise: {_testName}.");
            driverInitialised = await BaseFixture.InitialiseDriver(tuple!, SauceryConstants.SELENIUM_COMMAND_TIMEOUT);
        }
        Console.WriteLine($"Driver successfully initialised: {_testName}.");
    }

    // IDisposable must finish teardown before returning to the test runner.
    public new void Dispose() {
        try {
            if (BaseFixture.Driver != null) {
                var passed = Context.TestException == null;
                var testName = _testName;

                if (_browserVersion!.IsARealDevice()) {
                    // Do not block a continuation that needs the test runner's synchronization context.
                    Task.Run(async () => {
                        var realDeviceJobs = await BaseFixture.SauceLabsRealDeviceAcquirer.AcquireRealDeviceJobs().ConfigureAwait(false);
                        var jobs = realDeviceJobs?.entities?.FindAll(x => string.Equals(x.name, testName, StringComparison.Ordinal));
                        if (jobs != null) {
                            foreach (var job in jobs) {
                                await BaseFixture.SauceLabsRealDeviceStatusNotifier.NotifyRealDeviceStatus(job.id, passed).ConfigureAwait(false);
                            }
                        }
                    }).GetAwaiter().GetResult();
                } else {
                    var sessionId = BaseFixture.Driver.SessionId.ToString();
                    Task.Run(() => BaseFixture.SauceLabsEmulatedStatusNotifier.NotifyEmulatedStatus(sessionId, passed))
                        .GetAwaiter().GetResult();
                }

                BaseFixture.Driver.Quit();
                GC.SuppressFinalize(this);
            }
        } catch (WebDriverException) {
            Console.WriteLine("Caught WebDriverException, quitting driver.");
            BaseFixture.Driver?.Quit();
        } finally {
            _testName = null;
            base.Dispose();
        }
    }

    private string GetTestName()
    {
        var type = _outputHelper.GetType();
        var testMember = type.GetField("test", BindingFlags.Instance | BindingFlags.NonPublic);
        return ((ITest)testMember!.GetValue(_outputHelper)!).TestCase.TestMethod.Method.Name;
    }

    protected static IEnumerable<object[]> GetAllCombinations(object[] data) {
        List<object[]> allCombinations = [];

        foreach(var platform in SauceryTestData.Items)
        {
            allCombinations
                .AddRange(data
                    .Select(datum => (object[]) [platform, datum]));
        }

        return allCombinations;
    }
}

/*
* Copyright Andrew Gray, SauceForge
* Date: 16th April 2023
* 
*/
