using Microsoft.AspNetCore.Mvc;
using OsrsCalcTool.Api.Services;

namespace OsrsCalcTool.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class PricesController(OsrsGrandExchangeService geService) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<Dictionary<int, long>>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> GetAllPrices(CancellationToken cancellationToken)
    {
        try
        {
            var prices = await geService.GetAllPricesAsync(cancellationToken);
            return Ok(prices);
        }
        catch (PriceFeedUnavailableException)
        {
            return FeedUnavailable();
        }
    }

    [HttpGet("{itemId:int}")]
    [ProducesResponseType<long>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> GetPrice(int itemId, CancellationToken cancellationToken)
    {
        try
        {
            var price = await geService.GetPriceAsync(itemId, cancellationToken);
            if (price is null)
                return NotFound($"Price not found for item {itemId}.");
            return Ok(price);
        }
        catch (PriceFeedUnavailableException)
        {
            return FeedUnavailable();
        }
    }

    [HttpPost("batch")]
    [ProducesResponseType<Dictionary<int, long>>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> GetPricesBatch([FromBody] int[] itemIds, CancellationToken cancellationToken)
    {
        try
        {
            var prices = await geService.GetPricesAsync(itemIds, cancellationToken);
            return Ok(prices);
        }
        catch (PriceFeedUnavailableException)
        {
            return FeedUnavailable();
        }
    }

    private ObjectResult FeedUnavailable() =>
        StatusCode(StatusCodes.Status502BadGateway, "Grand Exchange price feed is currently unavailable.");
}
