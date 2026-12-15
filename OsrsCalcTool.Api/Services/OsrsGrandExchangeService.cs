using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OsrsCalcTool.Api.Services;

public class OsrsGrandExchangeService
{
    private const int MaxLoggedSkippedKeys = 5;
    private const int MaxLoggedKeyLength = 32;

    private readonly HttpClient _httpClient;
    private readonly ILogger<OsrsGrandExchangeService> _logger;
    private Dictionary<int, ItemPrice>? _priceCache;
    private DateTime _lastFetch = DateTime.MinValue;
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(5);

    public OsrsGrandExchangeService(HttpClient httpClient, ILogger<OsrsGrandExchangeService> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
        _httpClient.BaseAddress = new Uri("https://prices.runescape.wiki/api/v1/osrs/");
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("OsrsCalcTool.Api/1.0 (Web API)");
    }

    public async Task<long?> GetPriceAsync(int? itemId, CancellationToken cancellationToken = default)
    {
        if (itemId is null) return null;
        var prices = await FetchPricesAsync(cancellationToken);
        return prices.TryGetValue(itemId.Value, out var price)
            ? price.High ?? price.Low
            : null;
    }

    public async Task<Dictionary<int, long>> GetAllPricesAsync(CancellationToken cancellationToken = default)
    {
        var prices = await FetchPricesAsync(cancellationToken);
        return prices
            .Select(kvp => (kvp.Key, Value: kvp.Value.High ?? kvp.Value.Low))
            .Where(x => x.Value.HasValue)
            .ToDictionary(x => x.Key, x => x.Value!.Value);
    }

    public async Task<Dictionary<int, long>> GetPricesAsync(IEnumerable<int> itemIds, CancellationToken cancellationToken = default)
    {
        var prices = await FetchPricesAsync(cancellationToken);
        var result = new Dictionary<int, long>();

        foreach (var id in itemIds)
        {
            if (prices.TryGetValue(id, out var price))
            {
                var value = price.High ?? price.Low;
                if (value.HasValue)
                    result[id] = value.Value;
            }
        }

        return result;
    }

    private async Task<Dictionary<int, ItemPrice>> FetchPricesAsync(CancellationToken cancellationToken)
    {
        if (_priceCache is not null && DateTime.UtcNow - _lastFetch < CacheDuration)
            return _priceCache;

        Dictionary<int, ItemPrice> prices;
        try
        {
            var response = await _httpClient.GetFromJsonAsync<PriceResponse>("latest", cancellationToken);
            if (response?.Data is null)
                throw new PriceFeedUnavailableException("Price feed response did not contain a data object.");

            var (parsed, skippedKeys) = ParsePrices(response.Data);

            if (skippedKeys.Count > 0)
            {
                _logger.LogWarning(
                    "Skipped {SkippedCount} of {TotalCount} malformed items in price feed. First skipped keys: {SkippedKeys}",
                    skippedKeys.Count, response.Data.Count, string.Join(", ", skippedKeys.Take(MaxLoggedSkippedKeys).Select(SanitizeKeyForLog)));
            }

            if (response.Data.Count > 0 && parsed.Count == 0)
                throw new PriceFeedUnavailableException(
                    $"Price feed contained {response.Data.Count} items but none could be parsed.");

            prices = parsed;
        }
        catch (PriceFeedUnavailableException ex)
        {
            _logger.LogError(ex, "Grand Exchange price feed is unavailable");
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Failed to fetch or parse the Grand Exchange price feed");
            throw new PriceFeedUnavailableException("Failed to fetch or parse the Grand Exchange price feed.", ex);
        }

        _priceCache = prices;
        _lastFetch = DateTime.UtcNow;
        return _priceCache;
    }

    private static (Dictionary<int, ItemPrice> Prices, List<string> SkippedKeys) ParsePrices(
        Dictionary<string, JsonElement> data)
    {
        var prices = new Dictionary<int, ItemPrice>();
        var skipped = new List<string>();

        foreach (var (key, element) in data)
        {
            if (!int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var itemId)
                || itemId <= 0
                || element.ValueKind != JsonValueKind.Object
                || !TryReadPrice(element, "high", out var high)
                || !TryReadPrice(element, "low", out var low))
            {
                skipped.Add(key);
                continue;
            }

            prices[itemId] = new ItemPrice
            {
                High = high,
                Low = low,
                HighTime = ReadLenientLong(element, "highTime"),
                LowTime = ReadLenientLong(element, "lowTime")
            };
        }

        return (prices, skipped);
    }

    // Upstream text is untrusted: bound its length and strip control characters before logging.
    private static string SanitizeKeyForLog(string key)
    {
        var truncated = key.Length > MaxLoggedKeyLength ? key[..MaxLoggedKeyLength] : key;
        return string.Create(truncated.Length, truncated, static (span, source) =>
        {
            for (var i = 0; i < span.Length; i++)
                span[i] = char.IsControl(source[i]) ? '?' : source[i];
        });
    }

    // Missing or null -> true with null. Non-negative Int64 number -> true with value. Anything else -> false (malformed).
    private static bool TryReadPrice(JsonElement item, string name, out long? value)
    {
        value = null;
        if (!item.TryGetProperty(name, out var prop) || prop.ValueKind == JsonValueKind.Null)
            return true;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out var number) && number >= 0)
        {
            value = number;
            return true;
        }
        return false;
    }

    private static long? ReadLenientLong(JsonElement item, string name) =>
        item.TryGetProperty(name, out var prop)
        && prop.ValueKind == JsonValueKind.Number
        && prop.TryGetInt64(out var number)
            ? number
            : null;

    private sealed class PriceResponse
    {
        [JsonPropertyName("data")]
        public Dictionary<string, JsonElement>? Data { get; set; }
    }
}

public class ItemPrice
{
    [JsonPropertyName("high")]
    public long? High { get; set; }

    [JsonPropertyName("highTime")]
    public long? HighTime { get; set; }

    [JsonPropertyName("low")]
    public long? Low { get; set; }

    [JsonPropertyName("lowTime")]
    public long? LowTime { get; set; }
}
