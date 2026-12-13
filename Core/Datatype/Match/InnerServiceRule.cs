using System.Reflection;
using RumDice.Framework;

namespace RumDice.Core;

public sealed record InnerServiceRule(
    string Prefix,
    string SourceId,
    Type DeclaringType,
    MethodInfo Method,
    IModuleActivator Activator);
