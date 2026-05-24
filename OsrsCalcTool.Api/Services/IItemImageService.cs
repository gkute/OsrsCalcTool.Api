namespace OsrsCalcTool.Api.Services;

public interface IItemImageService
{
    string? GetImageUri(int itemId);
    Task PreloadAsync(IEnumerable<int> itemIds, CancellationToken ct = default);
    Task<string?> GetOrFetchImageUriAsync(int itemId, CancellationToken ct = default);
}
