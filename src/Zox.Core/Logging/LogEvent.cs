namespace Zox.Core.Logging;

public enum LogLevel
{
    Debug = 0,
    Info = 1,
    Ok = 2,
    Warn = 3,
    Error = 4,
}

/// <summary>A single log line, produced on any thread.</summary>
public readonly record struct LogEvent(
    DateTimeOffset Timestamp,
    LogLevel Level,
    string Message);
