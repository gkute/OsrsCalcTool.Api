using System.Net;
using System.Text.Json;
using OsrsCalcTool.Api.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OsrsCalcTool.Api.Tests.TestHelpers;
using Xunit;

namespace OsrsCalcTool.Api.Tests.Services;

public class GrandExchangeServiceTests
{
    private static OsrsGrandExchangeService CreateService(Dictionary<int, object> data)
    {
        var json = JsonSerializer.Serialize(new { data });
        return CreateServiceFromJson(json);
    }

    private static OsrsGrandExchangeService CreateServiceFromJson(string json) =>
        CreateServiceWithHandler(new FakeHttpHandler(json));

    private static OsrsGrandExchangeService CreateServiceWithHandler(FakeHttpHandler handler) =>
        new(new HttpClient(handler), NullLogger<OsrsGrandExchangeService>.Instance);

    private static OsrsGrandExchangeService CreateServiceWithHandler(
        FakeHttpHandler handler, CapturingLogger<OsrsGrandExchangeService> logger) =>
        new(new HttpClient(handler), logger);

    private static FakeHttpHandler UpstreamFailureHandler(string scenario) => scenario switch
    {
        "http500" => new FakeHttpHandler("{}", HttpStatusCode.InternalServerError),
        "notjson" => new FakeHttpHandler("not json"),
        "dataNotObject" => new FakeHttpHandler("{\"data\":5}"),
        "httpRequestException" => FakeHttpHandler.Throwing(() => new HttpRequestException("network down")),
        _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "Unknown upstream failure scenario."),
    };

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

    private static Dictionary<int, object> OverRangeFeed() => new()
    {
        [20014] = new { high = 8497999996L, highTime = 1797303927L, low = 8500000000L, lowTime = 1797194165L },
        [2] = new { high = 200, low = 190 },
    };

    [Fact]
    public async Task GetPricesAsync_ReturnsExactPriceAboveInt32Max()
    {
        var service = CreateService(OverRangeFeed());

        var prices = await service.GetPricesAsync([20014, 2]);

        Assert.Equal(8497999996L, prices[20014]);
        Assert.Equal(200L, prices[2]);
    }

    [Fact]
    public async Task GetPricesAsync_OverRangeItemInFeed_DoesNotBreakUnrelatedItems()
    {
        var service = CreateService(OverRangeFeed());

        var prices = await service.GetPricesAsync([2]);

        Assert.Single(prices);
        Assert.Equal(200L, prices[2]);
    }

    [Fact]
    public async Task GetPriceAsync_ReturnsPriceAboveInt32Max()
    {
        var service = CreateService(OverRangeFeed());

        var price = await service.GetPriceAsync(20014);

        Assert.Equal(8497999996L, price);
    }

    [Fact]
    public async Task GetPriceAsync_FallsBackToLowAboveInt32MaxWhenHighIsNull()
    {
        var service = CreateService(new() { [20014] = new { high = (long?)null, low = 8500000000L } });

        var price = await service.GetPriceAsync(20014);

        Assert.Equal(8500000000L, price);
    }

    [Fact]
    public async Task GetAllPricesAsync_IncludesPriceAboveInt32Max()
    {
        var service = CreateService(OverRangeFeed());

        var prices = await service.GetAllPricesAsync();

        Assert.Equal(2, prices.Count);
        Assert.Equal(8497999996L, prices[20014]);
    }

    [Theory]
    [InlineData("\"2\":{\"high\":\"abc\",\"low\":1}")]
    [InlineData("\"2\":{\"high\":1.5,\"low\":1}")]
    [InlineData("\"2\":{\"high\":99999999999999999999,\"low\":1}")]
    [InlineData("\"2\":\"oops\"")]
    [InlineData("\"2\":[]")]
    [InlineData("\"abc\":{\"high\":1,\"low\":1}")]
    [InlineData("\"2\":{\"high\":-1,\"low\":1}")]
    [InlineData("\"2\":{\"high\":1,\"low\":-5}")]
    public async Task GetPricesAsync_SkipsMalformedItem_ReturnsOthers(string badEntry)
    {
        var service = CreateServiceFromJson("{\"data\":{\"1\":{\"high\":10,\"low\":5}," + badEntry + "}}");

        var prices = await service.GetPricesAsync([1, 2]);

        Assert.Equal(10L, prices[1]);
        Assert.False(prices.ContainsKey(2));
    }

    [Fact]
    public async Task GetPricesAsync_MalformedTimestamp_DoesNotDropItem()
    {
        var service = CreateServiceFromJson("{\"data\":{\"1\":{\"high\":10,\"highTime\":\"x\",\"low\":5,\"lowTime\":1.5}}}");

        var prices = await service.GetPricesAsync([1]);

        Assert.Equal(10L, prices[1]);
    }

    [Fact]
    public async Task GetPricesAsync_AllItemsMalformed_ThrowsPriceFeedUnavailable()
    {
        var service = CreateServiceFromJson("{\"data\":{\"1\":{\"high\":\"abc\"},\"2\":\"oops\"}}");

        await Assert.ThrowsAsync<PriceFeedUnavailableException>(() => service.GetPricesAsync([1]));
    }

    public static TheoryData<string> UpstreamFailureCases => new()
    {
        "http500",
        "notjson",
        "dataNotObject",
        "httpRequestException",
    };

    [Theory]
    [MemberData(nameof(UpstreamFailureCases))]
    public async Task UpstreamFailure_ThrowsPriceFeedUnavailable(string scenario)
    {
        var service = CreateServiceWithHandler(UpstreamFailureHandler(scenario));

        await Assert.ThrowsAsync<PriceFeedUnavailableException>(() => service.GetPricesAsync([1]));
    }

    [Theory]
    [MemberData(nameof(UpstreamFailureCases))]
    public async Task UpstreamFailure_LogsExactlyOneError(string scenario)
    {
        var logger = new CapturingLogger<OsrsGrandExchangeService>();
        var service = CreateServiceWithHandler(UpstreamFailureHandler(scenario), logger);

        await Assert.ThrowsAsync<PriceFeedUnavailableException>(() => service.GetPricesAsync([1]));

        var error = Assert.Single(logger.Entries, e => e.Level == LogLevel.Error);
        Assert.NotNull(error.Exception);
        Assert.DoesNotContain(logger.Entries, e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public void UpstreamFailureHandler_UnknownScenario_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => UpstreamFailureHandler("typo"));
    }

    [Theory]
    [InlineData("{\"data\":null}")]
    [InlineData("{}")]
    [InlineData("null")]
    public async Task GetPricesAsync_MissingOrNullData_ThrowsPriceFeedUnavailable(string body)
    {
        var logger = new CapturingLogger<OsrsGrandExchangeService>();
        var service = CreateServiceWithHandler(new FakeHttpHandler(body), logger);

        await Assert.ThrowsAsync<PriceFeedUnavailableException>(() => service.GetPricesAsync([1]));

        Assert.Single(logger.Entries, e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task HttpClientTimeout_WithUncancelledToken_ThrowsPriceFeedUnavailableAndIsNotCached()
    {
        // HttpClient reports its own timeout as a TaskCanceledException even though the caller never cancelled.
        var handler = FakeHttpHandler
            .Throwing(() => new TaskCanceledException("timeout", new TimeoutException()))
            .ThenRespond("{\"data\":{\"1\":{\"high\":10,\"low\":5}}}");
        var service = CreateServiceWithHandler(handler);
        using var cts = new CancellationTokenSource();

        await Assert.ThrowsAsync<PriceFeedUnavailableException>(() => service.GetPricesAsync([1], cts.Token));
        var prices = await service.GetPricesAsync([1], cts.Token);

        Assert.Equal(10L, prices[1]);
        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public async Task GetPricesAsync_EmptyDataObject_ReturnsEmptyResultWithoutThrowing()
    {
        var logger = new CapturingLogger<OsrsGrandExchangeService>();
        var service = CreateServiceWithHandler(new FakeHttpHandler("{\"data\":{}}"), logger);

        var prices = await service.GetPricesAsync([1]);
        var all = await service.GetAllPricesAsync();

        Assert.Empty(prices);
        Assert.Empty(all);
        Assert.Empty(logger.Entries);
    }

    [Theory]
    [InlineData(" 1")]
    [InlineData("+1")]
    [InlineData("-1")]
    [InlineData("0")]
    public async Task GetAllPricesAsync_NonCanonicalOrNonPositiveItemKey_IsSkipped(string key)
    {
        var json = "{\"data\":{\"1\":{\"high\":10,\"low\":5},\"" + key + "\":{\"high\":999,\"low\":999}}}";
        var service = CreateServiceFromJson(json);

        var prices = await service.GetAllPricesAsync();

        var only = Assert.Single(prices);
        Assert.Equal(1, only.Key);
        Assert.Equal(10L, only.Value);
    }

    [Theory]
    [InlineData("2147483648", 2147483648L)]
    [InlineData("9223372036854775807", long.MaxValue)]
    public async Task GetPricesAsync_AcceptsPriceAtBoundary_ReturnsExactValue(string literal, long expected)
    {
        var service = CreateServiceFromJson("{\"data\":{\"7\":{\"high\":" + literal + ",\"low\":1}}}");

        var prices = await service.GetPricesAsync([7]);

        Assert.Equal(expected, prices[7]);
    }

    [Fact]
    public async Task GetPricesAsync_PriceAboveInt64Max_SkipsThatItemOnly()
    {
        var service = CreateServiceFromJson(
            "{\"data\":{\"1\":{\"high\":10,\"low\":5},\"7\":{\"high\":9223372036854775808,\"low\":1}}}");

        var prices = await service.GetPricesAsync([1, 7]);

        Assert.Equal(10L, prices[1]);
        Assert.False(prices.ContainsKey(7));
    }

    [Fact]
    public async Task MixedFeed_LogsExactlyOneWarningWithSkippedCount()
    {
        var logger = new CapturingLogger<OsrsGrandExchangeService>();
        var service = CreateServiceWithHandler(
            new FakeHttpHandler("{\"data\":{\"1\":{\"high\":10,\"low\":5},\"abc\":{\"high\":1}}}"), logger);

        var prices = await service.GetPricesAsync([1]);

        Assert.Equal(10L, prices[1]);
        var warning = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Equal(1, warning.State["SkippedCount"]);
        Assert.Equal(2, warning.State["TotalCount"]);
        Assert.Equal("abc", warning.State["SkippedKeys"]);
    }

    [Fact]
    public async Task SkippedKeysInWarning_ControlCharactersAreSanitized()
    {
        var logger = new CapturingLogger<OsrsGrandExchangeService>();
        var json = "{\"data\":{\"1\":{\"high\":10},\"a\\nb\":{\"high\":\"x\"}}}";
        var service = CreateServiceWithHandler(new FakeHttpHandler(json), logger);

        await service.GetPricesAsync([1]);

        var warning = Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.Equal(1, warning.State["SkippedCount"]);
        var logged = Assert.IsType<string>(warning.State["SkippedKeys"]);
        Assert.Equal("a?b", logged);
        Assert.DoesNotContain('\n', logged);
    }

    [Fact]
    public async Task OverlongSkippedKey_IsTruncatedInWarning()
    {
        var logger = new CapturingLogger<OsrsGrandExchangeService>();
        var json = "{\"data\":{\"1\":{\"high\":10},\"" + new string('x', 100) + "\":{\"high\":1}}}";
        var service = CreateServiceWithHandler(new FakeHttpHandler(json), logger);

        await service.GetPricesAsync([1]);

        var warning = Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.Equal(new string('x', 32), warning.State["SkippedKeys"]);
    }

    [Fact]
    public async Task FullyValidFeed_LogsNoWarningOrError()
    {
        var logger = new CapturingLogger<OsrsGrandExchangeService>();
        var service = CreateServiceWithHandler(
            new FakeHttpHandler("{\"data\":{\"1\":{\"high\":10,\"low\":5},\"2\":{\"high\":20,\"low\":null}}}"), logger);

        await service.GetAllPricesAsync();

        Assert.DoesNotContain(logger.Entries, e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task FetchFailure_IsNotCached_NextCallSucceeds()
    {
        var handler = FakeHttpHandler.Sequence(
            (HttpStatusCode.InternalServerError, "{}"),
            (HttpStatusCode.OK, "{\"data\":{\"1\":{\"high\":10,\"low\":5}}}"));
        var service = CreateServiceWithHandler(handler);

        await Assert.ThrowsAsync<PriceFeedUnavailableException>(() => service.GetPricesAsync([1]));
        var prices = await service.GetPricesAsync([1]);

        Assert.Equal(10L, prices[1]);
        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public async Task SuccessfulFetch_IsCachedPerInstance()
    {
        var handler = new FakeHttpHandler("{\"data\":{\"1\":{\"high\":10,\"low\":5}}}");
        var service = CreateServiceWithHandler(handler);

        await service.GetPricesAsync([1]);
        await service.GetPriceAsync(1);

        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task CallerCancellation_PropagatesOperationCanceled()
    {
        var service = CreateServiceWithHandler(new FakeHttpHandler("{\"data\":{}}"));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetPricesAsync([1], cts.Token));
    }
}
