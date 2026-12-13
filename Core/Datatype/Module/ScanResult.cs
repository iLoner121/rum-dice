namespace RumDice.Core;

public sealed record ScanResult(
    ModuleBundle Bundle,
    IReadOnlyList<ServiceBinding> ServiceTable,
    IReadOnlyList<SpiBinding> SpiTable,
    ScanStats Stats);
