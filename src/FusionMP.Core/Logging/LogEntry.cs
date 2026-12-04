using System;

namespace FusionMP.Core.Logging
{
    public readonly record struct LogEntry(
        DateTime LocalTime, double HostTimeMs, long Frame, uint HostTick,
        LogCat Cat, LogLevel Level, string Message, string? DataJson);
}
