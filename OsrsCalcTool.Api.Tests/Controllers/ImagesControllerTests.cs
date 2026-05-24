using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using OsrsCalcTool.Api.Controllers;
using OsrsCalcTool.Api.Services;
using Xunit;

namespace OsrsCalcTool.Api.Tests.Controllers;

public class ImagesControllerTests
{
    private readonly Mock<IItemImageService> _itemImages = new();
    private readonly Mock<ISkillIconService> _skillIcons = new();
    private readonly ImagesController _controller;

    public ImagesControllerTests()
    {
        _controller = new ImagesController(_itemImages.Object, _skillIcons.Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };
    }

    [Fact]
    public async Task GetItemImagesBatch_EmptyIds_ReturnsEmptyDictionary()
    {
        var result = await _controller.GetItemImagesBatch("", CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var dict = Assert.IsType<Dictionary<string, string?>>(ok.Value);
        Assert.Empty(dict);
    }

    [Fact]
    public async Task GetItemImagesBatch_ValidIds_CallsPreloadAndReturnsUris()
    {
        _itemImages.Setup(s => s.PreloadAsync(It.IsAny<IEnumerable<int>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _itemImages.Setup(s => s.GetImageUri(1)).Returns("data:image/gif;base64,abc");
        _itemImages.Setup(s => s.GetImageUri(2)).Returns("data:image/gif;base64,def");

        var result = await _controller.GetItemImagesBatch("1,2", CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var dict = Assert.IsType<Dictionary<string, string?>>(ok.Value);
        Assert.Equal("data:image/gif;base64,abc", dict["1"]);
        Assert.Equal("data:image/gif;base64,def", dict["2"]);
    }

    [Fact]
    public async Task GetItemImagesBatch_IgnoresNonIntegerSegments()
    {
        _itemImages.Setup(s => s.PreloadAsync(It.IsAny<IEnumerable<int>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _itemImages.Setup(s => s.GetImageUri(1)).Returns("data:image/gif;base64,abc");

        var result = await _controller.GetItemImagesBatch("1,abc,", CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var dict = Assert.IsType<Dictionary<string, string?>>(ok.Value);
        Assert.Single(dict);
        Assert.True(dict.ContainsKey("1"));
    }

    [Fact]
    public async Task GetItemImagesBatch_DeduplicatesIds()
    {
        var captured = new List<int>();
        _itemImages
            .Setup(s => s.PreloadAsync(It.IsAny<IEnumerable<int>>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<int>, CancellationToken>((ids, _) => captured.AddRange(ids))
            .Returns(Task.CompletedTask);
        _itemImages.Setup(s => s.GetImageUri(It.IsAny<int>())).Returns((string?)null);

        await _controller.GetItemImagesBatch("5,5,5", CancellationToken.None);

        Assert.Equal([5], captured);
    }

    [Fact]
    public async Task GetItemImagesBatch_SetsCacheControlHeader()
    {
        _itemImages.Setup(s => s.PreloadAsync(It.IsAny<IEnumerable<int>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _itemImages.Setup(s => s.GetImageUri(1)).Returns("data:image/gif;base64,abc");

        await _controller.GetItemImagesBatch("1", CancellationToken.None);

        Assert.Equal(
            "public, max-age=31536000, immutable",
            _controller.HttpContext.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task GetSkillIcon_NotFound_Returns404()
    {
        _skillIcons.Setup(s => s.GetOrFetchIconUriAsync("Unknown", It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        var result = await _controller.GetSkillIcon("Unknown", CancellationToken.None);

        Assert.IsType<NotFoundObjectResult>(result);
    }

    [Fact]
    public async Task GetSkillIcon_Found_ReturnsDataUri()
    {
        _skillIcons.Setup(s => s.GetOrFetchIconUriAsync("Attack", It.IsAny<CancellationToken>()))
            .ReturnsAsync("data:image/png;base64,xyz");

        var result = await _controller.GetSkillIcon("Attack", CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.NotNull(ok.Value);
    }
}
