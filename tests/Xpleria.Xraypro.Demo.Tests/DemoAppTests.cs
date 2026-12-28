using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Demo.Tests;

public sealed class DemoAppTests
{
    // Above this a JavaScript number no longer holds every whole number.
    private const ulong LargestExactNumber = 1UL << 53;

    private static async Task<T> WithApp<T>(Func<HttpClient, Task<T>> ask)
    {
        await using WebApplication app = DemoApp.Create(["--urls", "http://127.0.0.1:0"]);
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        return await ask(client);
    }

    [Fact]
    public async Task SixtyFourBitNumbersReachThePageAsText()
    {
        string answer = await WithApp(client =>
            client.GetStringAsync("/api/mti?type=air", TestContext.Current.CancellationToken));

        using JsonDocument json = JsonDocument.Parse(answer);
        JsonElement product = json.RootElement.GetProperty("product");
        JsonElement[] numbers =
        [
            .. product.GetProperty("tracks").EnumerateArray().Select(track => track.GetProperty("number")),
            .. product.GetProperty("info").GetProperty("seeds").EnumerateArray().Select(seed => seed.GetProperty("value")),
        ];
        Assert.All(numbers, number => Assert.Equal(JsonValueKind.String, number.ValueKind));
        ulong[] values = [.. numbers.Select(number => ulong.Parse(number.GetString()!, CultureInfo.InvariantCulture))];
        // The case that matters is there: a number that JavaScript would round.
        Assert.Contains(values, value => value > LargestExactNumber);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/api/status")]
    [InlineData("/api/aircraft")]
    [InlineData("/api/weather")]
    public async Task TheReadyExampleAnswersWithoutData(string path)
    {
        using HttpResponseMessage response = await WithApp(client =>
            client.GetAsync(path, TestContext.Current.CancellationToken));

        response.EnsureSuccessStatusCode();
    }

    [Theory]
    [InlineData("/api/mti?type=ground")]
    [InlineData("/api/mti?type=sea")]
    [InlineData("/api/water")]
    [InlineData("/api/ppi")]
    public async Task WithoutDataTheMapProductsSayWhatIsMissing(string path)
    {
        (int status, string body) = await WithApp(async client =>
        {
            using HttpResponseMessage response = await client.GetAsync(path, TestContext.Current.CancellationToken);
            return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        });

        // Asking again would not help, so this is not 503.
        Assert.Equal(404, status);
        Assert.Contains("No map data", body, StringComparison.Ordinal);
    }

    [Fact]
    public void AWrongValueForTheGraphicsCardStopsTheStartInPlainWords()
    {
        InvalidRequestException error =
            Assert.Throws<InvalidRequestException>(() => DemoApp.Create(["--graphics-card", "maybe"]));

        Assert.Contains("--graphics-card takes true or false", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutDataNoRadarImageIsStarted()
    {
        (int status, string body) = await WithApp(async client =>
        {
            using HttpResponseMessage response = await client.PostAsync("/api/sar", null, TestContext.Current.CancellationToken);
            return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        });

        Assert.Equal(404, status);
        Assert.Contains("No map data", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AWrongRequestIsAnsweredInPlainWords()
    {
        (int status, string body) = await WithApp(async client =>
        {
            using HttpResponseMessage response = await client.GetAsync(
                "/api/weather?time=soon", TestContext.Current.CancellationToken);
            return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        });

        Assert.Equal(400, status);
        Assert.Contains("is expected", body, StringComparison.Ordinal);
        Assert.DoesNotContain(" at Xpleria", body, StringComparison.Ordinal);
    }
}
