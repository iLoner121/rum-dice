using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RumDice.Core;
using RumDice.Core.Startup;
using RumDice.Framework;
using RumDice.Module;
using Xunit;

namespace RumDice.Tests;

public sealed class ArchitectureGuardTests {
    private static string FindCodeRoot() {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null) {
            if (File.Exists(Path.Combine(dir, "RumDice.csproj")))
                return dir;
            dir = Path.GetDirectoryName(dir);
        }

        throw new InvalidOperationException("Unable to locate code/ root containing RumDice.csproj.");
    }

    private static IEnumerable<(string RelativePath, string Content)> EnumerateProductionSourceFiles(string codeRoot, string layerFolder) {
        string layerRoot = Path.Combine(codeRoot, layerFolder);
        foreach (string file in Directory.GetFiles(layerRoot, "*.cs", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal)) {
            string relative = Path.GetRelativePath(codeRoot, file).Replace('\\', '/');
            yield return (relative, File.ReadAllText(file));
        }
    }

    [Fact]
    public void FourLayerNamespaceDependenciesObeyStrictUnidirectionalBoundary() {
        string codeRoot = FindCodeRoot();
        var usingCore = new Regex(@"\bRumDice\.Core\b");
        var usingModule = new Regex(@"\bRumDice\.Module\b|\bIExample\b");

        var frameworkUsingCore = EnumerateProductionSourceFiles(codeRoot, "Framework")
            .Where(f => usingCore.IsMatch(f.Content))
            .Select(f => f.RelativePath)
            .ToList();
        Assert.Empty(frameworkUsingCore);

        // Framework 和 Core 均不允许反向依赖业务模块。
        var frameworkUsingModule = EnumerateProductionSourceFiles(codeRoot, "Framework")
            .Where(f => usingModule.IsMatch(f.Content))
            .Select(f => f.RelativePath)
            .ToList();
        Assert.Empty(frameworkUsingModule);

        var coreUsingModule = EnumerateProductionSourceFiles(codeRoot, "Core")
            .Where(f => !f.RelativePath.StartsWith("Core/Startup/", StringComparison.Ordinal))
            .Where(f => usingModule.IsMatch(f.Content))
            .Select(f => f.RelativePath)
            .ToList();
        Assert.Empty(coreUsingModule);

        // Module -> Core: ZERO allowed.
        var moduleUsingCore = EnumerateProductionSourceFiles(codeRoot, "Module")
            .Where(f => usingCore.IsMatch(f.Content))
            .Select(f => f.RelativePath)
            .ToList();
        Assert.Empty(moduleUsingCore);
    }

    [Fact]
    public void InvocationLayerDoesNotInterpretRoutingEnums() {
        var routing = new Regex(@"\b(ChatScope|AllType)\b");
        var violations = EnumerateProductionSourceFiles(FindCodeRoot(), "Framework/Invocation")
            .Where(file => routing.IsMatch(file.Content))
            .Select(file => file.RelativePath);
        Assert.Empty(violations);
    }

    [Fact]
    public void ProductionAssemblyDoesNotCallReflectionInvoke() {
        // 检查编译产物的成员引用，避免漏掉别名或误判委托的 Invoke。
        using var stream = File.OpenRead(typeof(RuntimeEnv).Assembly.Location);
        using var assembly = new PEReader(stream);
        var metadata = assembly.GetMetadataReader();
        foreach (var handle in metadata.MemberReferences) {
            var member = metadata.GetMemberReference(handle);
            if (member.Parent.Kind != HandleKind.TypeReference || metadata.GetString(member.Name) != "Invoke")
                continue;
            var type = metadata.GetTypeReference((TypeReferenceHandle)member.Parent);
            if (metadata.GetString(type.Namespace) == "System.Reflection")
                Assert.DoesNotContain(metadata.GetString(type.Name), new[] { "MethodBase", "MethodInfo" });
        }
    }

    [Fact]
    public void OnlyCompositionRootAndModuleActivatorMayResolveServicesDirectly() {
        var root = FindCodeRoot();
        var lookup = new Regex(@"\b(IServiceProvider|GetRequiredService|GetService|GetServices)\b");
        var violations = new[] { "Framework", "Core", "Module" }
            .SelectMany(layer => EnumerateProductionSourceFiles(root, layer))
            .Where(file => !file.RelativePath.StartsWith("Core/Startup/", StringComparison.Ordinal))
            .Where(file => file.RelativePath is not ("Framework/Interface/IModuleActivator.cs"
                or "Framework/Service/DIModuleActivator.cs"))
            .Where(file => lookup.IsMatch(file.Content))
            .Select(file => file.RelativePath);
        Assert.Empty(violations);
    }

    [Fact]
    public void ProductionAssemblyHasNoStaticSingletonInstancePropertiesOrFieldsAndNoDirectNewMsgTool() {
        var assembly = typeof(RuntimeEnv).Assembly;
        var staticInstances = new List<string>();
        foreach (var type in assembly.GetTypes()) {
            if (type.Namespace is null || !type.Namespace.StartsWith("RumDice.", StringComparison.Ordinal))
                continue;

            var prop = type.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (prop is not null)
                staticInstances.Add($"{type.FullName}.{prop.Name} (property)");

            var field = type.GetField("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (field is not null)
                staticInstances.Add($"{type.FullName}.{field.Name} (field)");
        }
        Assert.Empty(staticInstances);

        string codeRoot = FindCodeRoot();
        var directNewMsgTool = new[] { "Framework", "Core", "Module" }
            .SelectMany(layer => EnumerateProductionSourceFiles(codeRoot, layer))
            .Where(f => Regex.IsMatch(f.Content, @"\bnew\s+MsgTool\s*\("))
            .Select(f => f.RelativePath)
            .ToList();
        Assert.Empty(directNewMsgTool);

        // MsgTool must not be tagged with [RumModule] as a user business module.
        Assert.Null(typeof(MsgTool).GetCustomAttribute<RumModuleAttribute>());
    }

    [Fact]
    public void HostDiContainerResolvesRuntimeEnvCoreServicesAndBuiltInModulesViaConstructorInjection() {
        using var temp = new TemporaryDirectory();
        string configPath = Path.Combine(temp.Root, "AppSetting.json");
        File.WriteAllText(configPath, """{"ServerConfig":{"QQbot":false,"KOOKbot":false}}""");

        var launchConfig = LaunchConfiguration.Load(configPath, run: false);
        using var host = Startup.BuildHost(launchConfig, temp.Root);

        var env = host.Services.GetRequiredService<RuntimeEnv>();
        Assert.Same(launchConfig.Env, env);
        Assert.Null(host.Services.GetService<AppSetting>());
        Assert.Equal(Path.GetFullPath(temp.Root), env.RootDir);
        Assert.Equal(Path.Combine(env.RootDir, "File"), env.DataDir);
        Assert.Equal(Path.Combine(env.RootDir, "Log"), env.LogDir);
        Assert.Equal(configPath, env.ConfigPath);

        Assert.NotNull(host.Services.GetRequiredService<IRumLogger>());
        Assert.NotNull(host.Services.GetRequiredService<DataCenter>());
        Assert.NotNull(host.Services.GetRequiredService<ReturnWordStore>());
        Assert.NotNull(host.Services.GetRequiredService<IMsgTool>());
        Assert.NotNull(host.Services.GetRequiredService<MatchCenter>());
        Assert.NotNull(host.Services.GetRequiredService<MessageReceiver>());
        var sender = host.Services.GetRequiredService<MessageSender>();
        Assert.Same(sender, host.Services.GetRequiredService<IMessageSender>());
        var platforms = host.Services.GetServices<IPlatformClient>().ToArray();
        Assert.IsType<QQClientConnector>(Assert.Single(platforms, client => client.Platform == BotType.QQbot));
        Assert.IsType<KookClientConnector>(Assert.Single(platforms, client => client.Platform == BotType.KOOKbot));
        Assert.All(platforms, client => Assert.False(client.IsEnabled));
        Assert.Contains(host.Services.GetServices<IHostedService>(), service => service is Initializer);
        Assert.NotNull(host.Services.GetRequiredService<IRumTimer>());

        var eventManager = Assert.Single(host.Services.GetServices<EventManager>());
        using var scope = host.Services.CreateScope();
        Assert.Same(eventManager, scope.ServiceProvider.GetRequiredService<EventManager>());

        var manager = host.Services.GetRequiredService<ModuleManager>();
        Assert.Equal(["builtin"], manager.LoadedSourceTable);
        Assert.Equal(3, host.Services.GetRequiredService<ScanStats>().ModuleCount);
        Assert.NotNull(host.Services.GetRequiredService<DeckManager>());
        Assert.NotNull(host.Services.GetRequiredService<CharacterManager>());
        Assert.NotNull(host.Services.GetRequiredService<Example>());
        Assert.True(host.Services.GetRequiredService<MatchCenter>().TryMatchMessage("。Echo hi", out var result));
        Assert.Equal(nameof(Example.TestEcho), result.Rule.Method.Name);
        Assert.Equal("很高兴程序运行一切正常", host.Services.GetRequiredService<MessageProcessor>().Expand("{ECHOTEST}"));
    }

    [Fact]
    public void MsgHelperHandlesStatelessPrefixStrippingAndPacketCreation() {
        var groupPost = new GroupMsg { MsgType = MsgType.Group, BotType = BotType.KOOKbot, GroupID = 1001, Msg = ".draw  牌堆A" };
        Assert.Equal(MsgType.Group, MsgHelper.GetMsgType(groupPost));
        Assert.Equal(".draw  牌堆A", MsgHelper.GetTextMsg(groupPost));
        Assert.Equal("牌堆A", MsgHelper.GetMsgWithoutPrefix(groupPost, "draw"));

        var send = MsgHelper.MakeSend("hello", groupPost, KookMsgType.Text);
        var kookSend = Assert.IsType<KookSend>(send);
        Assert.Equal(KookMsgType.Text, kookSend.KookMsgType);
        Assert.Equal("hello", kookSend.Msg);
        Assert.Equal(1001L, kookSend.GroupID);
        Assert.Equal(BotType.KOOKbot, kookSend.BotType);

        var split = MsgHelper.MakeSend(["p1", "p2"], send);
        Assert.Equal(2, split.Count);
        Assert.Equal("p1", split[0].Msg);
        Assert.Equal("p2", split[1].Msg);
        Assert.All(split, item => Assert.Equal(BotType.KOOKbot, item.BotType));
    }
}
