using OpenQA.Selenium;
using Saucery.Core.Dojo;
using Saucery.Tests.Common.PageObjects;
using Saucery.TUnit;

namespace Merlin.TUnit;

[RetryRemoteWebDriverTimeout(1)]
public class GuineaPigTests : SauceryTBase {
    [Test]
    [MethodDataSource(typeof(RequestedPlatformData), nameof(RequestedPlatformData.AllPlatforms))]
    public async Task ClickLinkTest(BrowserVersion requestedPlatform) {
        await InitialiseDriver(requestedPlatform);
        var guineaPigPage = new GuineaPigPage(SauceryDriver(), "https://saucelabs.com/");
        guineaPigPage.ClickLink(SauceryDriver());
        await Assert.That(Driver!.Url).Contains("saucelabs.com/test-guinea-pig2.html");
    }

    [Test]
    [MethodDataSource(nameof(AllCombinations), Arguments = [new[] { 4, 5 }])]
    public async Task DataDrivenTest(BrowserVersion requestedPlatform, int data) {
        await InitialiseDriver(requestedPlatform);
        var guineaPigPage = new GuineaPigPage(SauceryDriver(), "https://saucelabs.com/");
        guineaPigPage.TypeField(SauceryDriver(), "comments", data.ToString());
        var commentField = GuineaPigPage.GetField(SauceryDriver(), "comments");
        await Assert.That(commentField).IsNotNull();
        var commentText = commentField.GetDomProperty("value");
        await Assert.That(commentText).Contains(data.ToString());
    }

    public static IEnumerable<Func<(BrowserVersion, int)>> AllCombinations(int[] data) =>
        RequestedPlatformData.AllPlatforms().SelectMany(
            _ => data, (browserVersionFunc, datum) => new Func<(BrowserVersion, int)>(() => (browserVersionFunc(), datum))
        );
}

public sealed class RetryRemoteWebDriverTimeoutAttribute(int times) : RetryAttribute(times) {
    public override Task<bool> ShouldRetry(TestContext context, Exception exception, int currentRetryCount) {
        for(Exception? current = exception; current != null; current = current.InnerException) {
            if(current is WebDriverException &&
                current.Message.Contains("HTTP request to the remote WebDriver server", StringComparison.OrdinalIgnoreCase) &&
                current.Message.Contains("timed out", StringComparison.OrdinalIgnoreCase)) {
                Console.WriteLine("Retrying test after a Selenium remote WebDriver HTTP timeout.");
                return Task.FromResult(true);
            }
        }

        return Task.FromResult(false);
    }
}
