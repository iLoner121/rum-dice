namespace RumDice.Core;

public sealed record SpiBinding(
    Type ContractType,
    Type ImplementationType);
