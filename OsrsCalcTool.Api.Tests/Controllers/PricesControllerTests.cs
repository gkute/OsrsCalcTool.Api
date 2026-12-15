using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using OsrsCalcTool.Api.Controllers;
using OsrsCalcTool.Api.Services;
using OsrsCalcTool.Api.Tests.TestHelpers;
using Xunit;

namespace OsrsCalcTool.Api.Tests.Controllers;

public class PricesControllerTests
{
    private const string ValidFeed =
        """{"data":{"20014":{"high":8497999996,"highTime":1797303927,"low":8500000000,"lowTime":1797194165},"2":{"high":200,"low":190}}}""";

    private static PricesController CreateController(FakeHttpHandler handler)
    {
        var service = new OsrsGrandExchangeService(new HttpClient(handler), NullLogger<OsrsGrandExchangeService>.Instance);
        return new PricesController(service)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
    }

    private static FakeHttpHandler FailingHandler() => new("boom", HttpStatusCode.InternalServerError);

    private static void AssertBadGateway(IActionResult result)
    {
        var objectResult = Assert.IsAssignableFrom<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status502BadGateway, objectResult.StatusCode);
    }

    [Fact]
    public async Task GetPricesBatch_PriceAboveInt32Max_ReturnsOkWithExactValue()
    {
        var controller = CreateController(new FakeHttpHandler(ValidFeed));

        var result = await controller.GetPricesBatch([20014, 2], CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var dict = Assert.IsType<Dictionary<int, long>>(ok.Value);
        Assert.Equal(8497999996L, dict[20014]);
        Assert.Equal(200L, dict[2]);
        // Web defaults match the serializer options ASP.NET Core MVC uses for responses.
        var json = JsonSerializer.Serialize(ok.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Contains("\"20014\":8497999996", json);
    }

    [Fact]
    public async Task GetPrice_UnknownItem_Returns404()
    {
        var controller = CreateController(new FakeHttpHandler(ValidFeed));

        var result = await controller.GetPrice(9999, CancellationToken.None);

        Assert.IsType<NotFoundObjectResult>(result);
    }

    [Fact]
    public async Task GetPrice_PriceAboveInt32Max_ReturnsOkWithExactValue()
    {
        var controller = CreateController(new FakeHttpHandler(ValidFeed));

        var result = await controller.GetPrice(20014, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(8497999996L, Assert.IsType<long>(ok.Value));
    }

    [Fact]
    public async Task GetAllPrices_UpstreamFailure_Returns502()
    {
        var controller = CreateController(FailingHandler());

        AssertBadGateway(await controller.GetAllPrices(CancellationToken.None));
    }

    [Fact]
    public async Task GetPrice_UpstreamFailure_Returns502()
    {
        var controller = CreateController(FailingHandler());

        AssertBadGateway(await controller.GetPrice(1, CancellationToken.None));
    }

    [Fact]
    public async Task GetPricesBatch_UpstreamFailure_Returns502()
    {
        var controller = CreateController(FailingHandler());

        AssertBadGateway(await controller.GetPricesBatch([1], CancellationToken.None));
    }
}
