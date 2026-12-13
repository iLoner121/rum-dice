namespace RumDice.Core;

public sealed record ScanStats(
    int AssemblyCount,
    int ModuleCount,
    int MessageRuleCount,
    int InnerServiceCount,
    int EventListenerCount,
    int ScheduleCount,
    int SpiCount);
