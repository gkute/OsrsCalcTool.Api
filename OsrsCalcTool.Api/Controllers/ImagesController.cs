using Microsoft.AspNetCore.Mvc;
using OsrsCalcTool.Api.Services;

namespace OsrsCalcTool.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class ImagesController(IItemImageService itemImageService, ISkillIconService skillIconService) : ControllerBase
{
    [HttpGet("item/{itemId:int}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetItemImage(int itemId, CancellationToken cancellationToken)
    {
        var uri = await itemImageService.GetOrFetchImageUriAsync(itemId, cancellationToken);
        if (uri is null)
            return NotFound($"Image not found for item {itemId}.");
        Response.Headers.CacheControl = "public, max-age=31536000, immutable";
        return Ok(new { dataUri = uri });
    }

    [HttpGet("skill/{skillName}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetSkillIcon(string skillName, CancellationToken cancellationToken)
    {
        var uri = await skillIconService.GetOrFetchIconUriAsync(skillName, cancellationToken);
        if (uri is null)
            return NotFound($"Icon not found for skill '{skillName}'.");
        Response.Headers.CacheControl = "public, max-age=31536000, immutable";
        return Ok(new { dataUri = uri });
    }

    // Accepts a comma-separated list of item IDs and returns all data URIs in one
    // response. Reduces N simultaneous requests from the browser to 1, preventing
    // burst traffic that triggers Cloudflare 429s for first-time visitors.
    [HttpGet("items/batch")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetItemImagesBatch([FromQuery] string ids, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ids))
        {
            Response.Headers.CacheControl = "public, max-age=31536000, immutable";
            return Ok(new Dictionary<string, string?>());
        }

        var itemIds = ids.Split(',')
            .Select(s => int.TryParse(s.Trim(), out var id) ? (int?)id : null)
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();

        await itemImageService.PreloadAsync(itemIds, cancellationToken);

        var result = itemIds.ToDictionary(
            id => id.ToString(),
            id => itemImageService.GetImageUri(id)
        );

        Response.Headers.CacheControl = "public, max-age=31536000, immutable";
        return Ok(result);
    }
}
