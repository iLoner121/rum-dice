using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using RumDice.Core;
using RumDice.Core.Startup;
using RumDice.Framework;
using Xunit;

namespace RumDice.Tests;

public sealed class DynamicModuleTests {
    [Priority(5)]
    [ChatScope(ChatScope.Group)]
    public abstract class PluginBase {
        public List<string> Calls { get; } = [];

        [KeyWordMatch("plugin")]
        [EventListener(EventType.MessageReceived)]
        public string? Zulu(Post post) {
            Calls.Add("Zulu");
            return null;
        }

        [KeyWordMatch("plug")]
        [KeyWordMatch("plugin")]
        [EventListener(EventType.MessageReceived)]
        public void Alpha(Post post) => Calls.Add("Alpha");

        [Inline("plugin:")]
        public string Expand(string input) => input;

        [Schedule("18:30:15")]
        public void Tick(CancellationToken token) => Calls.Add("Token");

        [Schedule("18:30:15")]
        public void Tick() => Calls.Add("Tick");
    }

    public abstract class StaticPluginBase {
        [ExactMatch("static")]
        public static void Invalid() { }
    }

    [Fact]
    public void ScannerCollectsStaticDeclarationsAndHostRejectsThemBeforeStartup() {
        var assembly = BuildPlugin(typeof(StaticPluginBase));
        var bundle = ModuleScanner.Scan("static-plugin", [assembly]).Bundle;
        Assert.True(Assert.Single(bundle.MessageRuleTable).Method.IsStatic);
        using var temp = new TemporaryDirectory();
        string config = Path.Combine(temp.Root, "AppSetting.json");
        File.WriteAllText(config, """{"ServerConfig":{"QQbot":false,"KOOKbot":false}}""");
        var launch = LaunchConfiguration.Load(config, run: false);
        var error = Assert.Throws<InvalidOperationException>(() =>
            Startup.BuildHost(launch, temp.Root, services => services.AddSingleton(bundle)));
        Assert.Contains("static-plugin / Plugin.Invalid", error.Message);
    }

    public abstract class InvalidPluginBase {
        [CommandMatch(null)]
        [CommandMatch("ok", " ")]
        [ExactMatch(null)]
        [KeyWordMatch(null)]
        public void Empty(Post post) { }

        [KeyWordMatch("bad-mode", Mode = (MatchMode)99)]
        public void UnknownMode(Post post) { }

        [ChatScope(ChatScope.Group | (ChatScope)4)]
        [ExactMatch("bad-scope")]
        public void Scope(Post post) { }

        [RegexMatch("(")]
        [RegexMatch("x", TimeoutMs = 0)]
        public void Regex(Post post) { }

        [Inline(" ")]
        public string Inner(string input) => input;

        [Schedule(0)]
        [Schedule("27:00")]
        [Schedule(1, 0)]
        public void Schedule() { }
    }

    private static Assembly BuildPlugin(Type baseType) {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("TestPlugin"), AssemblyBuilderAccess.Run);
        var module = assembly.DefineDynamicModule("Plugin");
        var marker = new CustomAttributeBuilder(typeof(RumModuleAttribute).GetConstructors().Single(),
            [ServiceLifetime.Singleton]);
        var plugin = module.DefineType("Plugin", TypeAttributes.Public, baseType);
        plugin.SetCustomAttribute(marker);
        plugin.CreateType();

        var hidden = module.DefineType("Hidden", TypeAttributes.NotPublic);
        var nested = hidden.DefineNestedType("Nested", TypeAttributes.NestedPublic, baseType);
        nested.SetCustomAttribute(marker);
        hidden.CreateType();
        nested.CreateType();
        return assembly;
    }

    [Fact]
    public async Task HostLoadsBuiltinAndDynamicModulesAndInvokesInheritedHandlersOnTheConcreteType() {
        using var temp = new TemporaryDirectory();
        string config = Path.Combine(temp.Root, "AppSetting.json");
        File.WriteAllText(config, """{"ServerConfig":{"QQbot":false,"KOOKbot":false}}""");
        var assembly = BuildPlugin(typeof(PluginBase));
        using var host = Startup.BuildHost(LaunchConfiguration.Load(config, run: false), temp.Root,
            services => services.AddRumModules([assembly], sourceId: "plugin"));
        var services = host.Services;
        var modules = services.GetRequiredService<ModuleManager>();
        Assert.Equal(["builtin", "plugin"], modules.LoadedSourceTable);
        Assert.Equal(2, services.GetServices<ScanStats>().Count());
        var plugin = services.GetServices<ModuleBundle>().Single(b => b.SourceId == "plugin");
        var type = assembly.GetType("Plugin", throwOnError: true)!;
        Assert.Equal(["Alpha", "Alpha", "Zulu"], plugin.MessageRuleTable.Select(r => r.Method.Name));
        Assert.All(plugin.MessageRuleTable, rule => {
            Assert.Equal(type, rule.DeclaringType);
            Assert.Equal(5, rule.Priority);
            Assert.Equal(ChatScope.Group, rule.Scope);
        });
        Assert.Equal(type, Assert.Single(plugin.InlineTable).DeclaringType);
        Assert.All(plugin.EventTable, rule => Assert.Equal(type, rule.DeclaringType));
        Assert.All(plugin.TimerTable, rule => Assert.Equal(type, rule.DeclaringType));

        // 模拟外部来源提交乱序规则，同一方法上的两个特性仍应保持原顺序。
        modules.Reload(plugin with {
            MessageRuleTable = plugin.MessageRuleTable.OrderByDescending(r => r.Method.Name).ToArray(),
            EventTable = plugin.EventTable.Reverse().ToArray()
        });
        var match = services.GetRequiredService<MatchCenter>();
        Assert.True(match.TryMatchMessage("牌堆", out var builtin));
        Assert.Equal("builtin", builtin.Rule.SourceId);
        Assert.True(match.TryMatchMessage("PLUGIN", out var result));
        Assert.Equal("PLUG", result.MatchedText);
        var instance = Assert.IsAssignableFrom<PluginBase>(services.GetRequiredService(type));
        var events = services.GetRequiredService<EventManager>();
        await services.GetRequiredService<MatchCenter>().HandleMessageAsync(TestMessages.Group("plugin"),
            services.GetRequiredService<ModuleExecutor>());
        await events.HandleEvent(EventType.MessageReceived, TestMessages.Group());
        Assert.Equal(["Alpha", "Alpha", "Zulu"], instance.Calls);

        var timer = Assert.IsType<RumTimer>(services.GetRequiredService<IRumTimer>());
        var now = new DateTimeOffset(2030, 10, 15, 18, 30, 15, TimeSpan.Zero);
        timer.RunDue(now);
        timer.RunDue(now);
        Assert.Equal(["Alpha", "Alpha", "Zulu", "Tick", "Token"], instance.Calls);
    }

    [Fact]
    public void InvalidDeclarationsSurviveScanAndFailDuringPreparationWithoutReplacingTheSource() {
        var bundle = ModuleScanner.Scan("bad", [BuildPlugin(typeof(InvalidPluginBase))]).Bundle;
        using var f = new RoutingFixture();
        Assert.Throws<InvalidOperationException>(() => f.Manager.Load(bundle));
        Assert.Empty(f.Manager.LoadedSourceTable);
        f.Manager.Load(f.Source("bad", f.Rule("active")));

        var empty = bundle.MessageRuleTable.Where(r => r.Method.Name == "Empty").ToArray();
        Assert.Equal(4, empty.Length);
        Assert.Equal(3, empty.Count(r => r.PatternTable.IsEmpty));
        Assert.Contains(empty, r => r.PatternTable.Contains(" "));
        foreach (var rule in empty)
            Assert.Throws<InvalidOperationException>(() => f.Manager.Reload(f.Source("bad", rule)));
        var unknown = bundle.MessageRuleTable.Single(r => r.Method.Name == "UnknownMode");
        Assert.Throws<ArgumentOutOfRangeException>(() => f.Manager.Reload(f.Source("bad", unknown)));
        var scope = bundle.MessageRuleTable.Single(r => r.Method.Name == "Scope");
        Assert.Throws<InvalidOperationException>(() => f.Manager.Reload(f.Source("bad", scope)));
        var syntax = bundle.MessageRuleTable.Single(r => r.PatternTable.Contains("("));
        Assert.Throws<RegexParseException>(() => f.Manager.Reload(f.Source("bad", syntax)));
        var timeout = bundle.MessageRuleTable.Single(r => r.TimeoutMs == 0);
        Assert.Throws<ArgumentException>(() => f.Manager.Reload(f.Source("bad", timeout)));
        Assert.Throws<ArgumentException>(() => f.Manager.Reload(f.Source("bad") with {
            InlineTable = bundle.InlineTable
        }));
        Assert.Equal(3, bundle.TimerTable.Count);
        foreach (var rule in bundle.TimerTable)
            Assert.ThrowsAny<ArgumentException>(() => f.Manager.Reload(f.Source("bad") with { TimerTable = [rule] }));

        Assert.True(f.Match.TryMatchMessage("active", out _));
        Assert.Equal(["bad"], f.Manager.LoadedSourceTable);
    }
}
