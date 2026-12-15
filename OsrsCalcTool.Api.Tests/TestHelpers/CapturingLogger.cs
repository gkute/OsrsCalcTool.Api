using Microsoft.Extensions.Logging;

namespace OsrsCalcTool.Api.Tests.TestHelpers;

public sealed record CapturedLog(
    LogLevel Level,
    string Message,
    Exception? Exception,
    IReadOnlyDictionary<string, object?> State);

/// <summary>Minimal ILogger that records every entry, including structured state values.</summary>
public sealed class CapturingLogger<T> : ILogger<T>
{
    private readonly List<CapturedLog> _entries = [];

    public IReadOnlyList<CapturedLog> Entries => _entries;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        var values = new Dictionary<string, object?>();
        if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
        {
            foreach (var pair in pairs)
                values[pair.Key] = pair.Value;
        }
        _entries.Add(new CapturedLog(logLevel, formatter(state, exception), exception, values));
    }
}
