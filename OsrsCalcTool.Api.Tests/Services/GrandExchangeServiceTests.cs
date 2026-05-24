using System.Net;
using System.Text.Json;
using OsrsCalcTool.Api.Services;
using Xunit;

namespace OsrsCalcTool.Api.Tests.Services;

public class GrandExchangeServiceTests
{
    private static OsrsGrandExchangeService CreateService(Dictionary<int, object> data)
    {
        var json = JsonSerializer.Serialize(new { data });
        var handler = new FakeHttpHandler(json);
        return new OsrsGrandExchangeService(new HttpClient(handler));
    }

    [Fact]
    public async Task GetPriceAsync_ReturnsHighPriceWhenAvailable()
    {
        var service = CreateService(new() { [1234] = new { high = 500, low = 400 } });

        var price = await service.GetPriceAsync(1234);

        Assert.Equal(500, price);
    }

    [Fact]
    public async Task GetPriceAsync_FallsBackToLowWhenHighIsNull()
    {
        var service = CreateService(new() { [1234] = new { high = (int?)null, low = 400 } });

        var price = await service.GetPriceAsync(1234);

        Assert.Equal(400, price);
    }

    [Fact]
    public async Task GetPriceAsync_ReturnsNullForUnknownItem()
    {
        var service = CreateService(new() { [1234] = new { high = 500, low = 400 } });

        var price = await service.GetPriceAsync(9999);

        Assert.Null(price);
    }

    [Fact]
    public async Task GetPriceAsync_ReturnsNullWhenItemIdIsNull()
    {
        var service = CreateService(new());

        var price = await service.GetPriceAsync(null);

        Assert.Null(price);
    }

    [Fact]
    public async Task GetAllPricesAsync_ExcludesItemsWithNullPrices()
    {
        var service = CreateService(new()
        {
            [1] = new { high = 100, low = 90 },
            [2] = new { high = (int?)null, low = (int?)null },
            [3] = new { high = (int?)null, low = 50 },
        });

        var prices = await service.GetAllPricesAsync();

        Assert.Equal(2, prices.Count);
        Assert.True(prices.ContainsKey(1));
        Assert.True(prices.ContainsKey(3));
        Assert.False(prices.ContainsKey(2));
    }

    [Fact]
    public async Task GetPricesAsync_ReturnsOnlyRequestedItems()
    {
        var service = CreateService(new()
        {
            [1] = new { high = 100, low = 90 },
            [2] = new { high = 200, low = 190 },
            [3] = new { high = 300, low = 290 },
        });

        var prices = await service.GetPricesAsync([1, 3]);

        Assert.Equal(2, prices.Count);
        Assert.Equal(100, prices[1]);
        Assert.Equal(300, prices[3]);
        Assert.False(prices.ContainsKey(2));
    }

    private sealed class FakeHttpHandler(string responseJson) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, System.Text.Encoding.UTF8, "application/json")
            });
    }
}
