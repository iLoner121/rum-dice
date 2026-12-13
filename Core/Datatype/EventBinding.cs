using System.Reflection;
using RumDice.Framework;

namespace RumDice.Core;

public sealed record EventBinding(
    AllType EventType,
    string SourceId,
    Type DeclaringType,
    MethodInfo Method,
    IModuleActivator Activator);
