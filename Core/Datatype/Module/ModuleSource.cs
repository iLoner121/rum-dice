using RumDice.Framework;

namespace RumDice.Core;

internal sealed record ModuleSource(
    string SourceId,
    ModuleBundle Bundle,
    IModuleActivator Activator);
