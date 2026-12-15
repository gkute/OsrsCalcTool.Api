namespace OsrsCalcTool.Api.Services;

public sealed class PriceFeedUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
