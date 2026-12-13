using System.Collections.Immutable;
using System.Reflection;
using RumDice.Framework;

namespace RumDice.Core;

public sealed record MessageRule(
    string SourceId,
    Type DeclaringType,
    MethodInfo Method,
    IModuleActivator Activator,
    int Priority,
    ChatScope Scope,
    MessageMatchType Type,
    ImmutableArray<string> PatternTable,
    bool CaseSensitive = false,
    bool WholeWord = false,
    int TimeoutMs = 200);
