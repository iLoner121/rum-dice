using System.Reflection;

namespace RumDice.Framework;

public sealed record TimerRule(
    string SourceId,
    Type DeclaringType,
    MethodInfo Method,
    bool IsClock,
    long IntervalSeconds,
    string? ClockTime,
    int RepeatCount,
    IModuleActivator Activator);
