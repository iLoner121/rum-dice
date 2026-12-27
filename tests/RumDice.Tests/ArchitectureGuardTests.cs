using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RumDice.Core;
using RumDice.Core.Startup;
using RumDice.Framework;
using RumDice.Module;
using Xunit;
using Platform = RumDice.Framework.Platform;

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

    private static IEnumerable<(string Path, string Source)> ProjectSources() {
        string root = FindCodeRoot();
        var files = new[] { "Framework", "Core", "Module", "Test", "tests/RumDice.Tests" }
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(root, folder), "*.cs", SearchOption.AllDirectories))
            .Concat(Directory.EnumerateFiles(root, "*.cs"));
        foreach (string file in files) {
            string path = Path.GetRelativePath(root, file);
            if (path.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
                continue;

            yield return (path, File.ReadAllText(file));
        }
    }

    [Fact]
    public void TopLevelTypesUseSeparateMatchingFiles() {
        var violations = new List<string>();
        foreach (var (path, source) in ProjectSources()) {
            if (!MatchesTypeFile(Path.GetFileNameWithoutExtension(path), source))
                violations.Add($"{path} → {string.Join(", ", TopLevelNames(source))}");
        }
        if (violations.Count > 0)
            Assert.Fail(string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void PositionalRecordsKeepInstanceDataInTheParameterList() {
        var violations = new List<string>();
        foreach (var (path, source) in ProjectSources()) {
            foreach (string name in ComplexPositionalRecords(source))
                violations.Add($"{path} → {name} 应显式声明构造函数和属性");
        }
        if (violations.Count > 0)
            Assert.Fail(string.Join(Environment.NewLine, violations));
    }

    private static IEnumerable<string> ComplexPositionalRecords(string source) {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        foreach (var recordType in root.DescendantNodes().OfType<RecordDeclarationSyntax>()) {
            if (recordType.ParameterList is null)
                continue;
            foreach (var member in recordType.Members) {
                if (member.Modifiers.Any(SyntaxKind.StaticKeyword) || member.Modifiers.Any(SyntaxKind.ConstKeyword))
                    continue;
                if (member is BaseFieldDeclarationSyntax or BasePropertyDeclarationSyntax or ConstructorDeclarationSyntax) {
                    yield return recordType.Identifier.ValueText;
                    break;
                }
            }
        }
    }

    [Theory]
    [InlineData("record Data(int Id); record struct Key(int Value);", "")]
    [InlineData("record Entry(int Id) { public static Entry Default => new(0); }", "")]
    [InlineData("record Entry { public int Id { get; init; } }", "")]
    [InlineData("record Entry(int Id) { public int Id { get; init; } = Math.Abs(Id); }", "Entry")]
    [InlineData("record Entry(int Id) { public Entry() : this(0) { } }", "Entry")]
    [InlineData("class Outer { record struct Item(int Id) { private int count; } }", "Item")]
    [InlineData("record Rule(string Id) { public string Name => Id; }", "Rule")]
    public void RecordGuardDistinguishesDataFromCustomInitialization(string source, string expected) =>
        Assert.Equal(expected, string.Join(",", ComplexPositionalRecords(source)));

    private static bool MatchesTypeFile(string name, string source) {
        var declarations = TopLevelNames(source).ToArray();
        if (declarations.Length == 0)
            return true;
        if (declarations[0] != name)
            return false;
        if (declarations.Length == 1)
            return true;
        if (declarations.Length != 2 || declarations[1] != name + "Extensions")
            return false;

        // 同文件的第二个声明必须是专属静态扩展类。兼容 this 参数和 C# 14 扩展块。
        var tokens = SyntaxFactory.ParseTokens(source).ToArray();
        int index = Enumerable.Range(2, tokens.Length - 2)
            .FirstOrDefault(i => tokens[i].ValueText == declarations[1]
                && tokens[i - 1].IsKind(SyntaxKind.ClassKeyword)
                && tokens[i - 2].IsKind(SyntaxKind.StaticKeyword));
        if (index == 0)
            return false;

        bool foundReceiver = false;
        for (int i = index + 1; i < tokens.Length - 1; i++) {
            if (tokens[i].Text == "extension" && tokens[i + 1].Kind() is SyntaxKind.OpenParenToken or SyntaxKind.LessThanToken) {
                // extension<T>(Container<T> value) 也要检查实际接收类型。
                i = Array.FindIndex(tokens, i + 1, t => t.IsKind(SyntaxKind.OpenParenToken));
                if (i < 0)
                    return false;
            } else if (!tokens[i].IsKind(SyntaxKind.OpenParenToken) || !tokens[i + 1].IsKind(SyntaxKind.ThisKeyword)) {
                continue;
            }

            var parameters = SyntaxFactory.ParseParameterList(source, tokens[i].SpanStart, consumeFullText: false);
            var receiver = parameters.Parameters.FirstOrDefault()?.Type;
            var receiverName = receiver switch {
                SimpleNameSyntax simple => simple.Identifier.ValueText,
                QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
                _ => null
            };
            if (receiverName != name)
                return false;
            foundReceiver = true;
        }
        return foundReceiver;
    }

    [Theory]
    [InlineData("enum A { One } static class AExtensions { extension(A a) { public int Value => (int)a; } }", true)]
    [InlineData("class A { } static class AExtensions { static void Run(this A a) { } }", true)]
    [InlineData("class A<T> { } static class AExtensions { extension<T>(A<T> a) { } }", true)]
    [InlineData("class A { } static class AExtensions { extension(List<A> list) { } }", false)]
    [InlineData("class A { } class B { }", false)]
    [InlineData("class A { } static class AExtensions { }", false)]
    [InlineData("class A { } static class AExtensions { extension(B b) { } }", false)]
    [InlineData("class A { } static class AExtensions { static void Run(this A a) { } static void Run(this B b) { } }", false)]
    [InlineData("static class AExtensions { } class A { }", false)]
    [InlineData("class A { } static class AExtensions { } class B { }", false)]
    [InlineData("class a { }", false)]
    public void FileGuardAllowsOnlyMatchingCompanionExtensions(string source, bool expected) {
        Assert.Equal(expected, MatchesTypeFile("A", source));
    }

    // 项目锁定的 Roslyn 4.1 无法完整解析主构造函数。按词法跳过类型体，
    // 保留块级和文件级命名空间中的声明，注释与字符串不参与括号计数。
    private static IEnumerable<string> TopLevelNames(string source) {
        int depth = 0;
        bool inNamespaceHeader = false;
        var tokens = SyntaxFactory.ParseTokens(source).ToArray();
        for (int i = 0; i < tokens.Length - 1; i++) {
            var token = tokens[i];
            switch (token.Kind()) {
                case SyntaxKind.NamespaceKeyword:
                    inNamespaceHeader = true;
                    break;
                case SyntaxKind.SemicolonToken:
                    inNamespaceHeader = false;
                    break;
                case SyntaxKind.OpenBraceToken:
                    if (!inNamespaceHeader)
                        depth++;
                    inNamespaceHeader = false;
                    break;
                case SyntaxKind.CloseBraceToken:
                    if (depth > 0)
                        depth--;
                    break;
                case SyntaxKind.DelegateKeyword when depth == 0:
                    if (SyntaxFactory.ParseMemberDeclaration(source, token.SpanStart, consumeFullText: false)
                        is DelegateDeclarationSyntax declaration)
                        yield return declaration.Identifier.ValueText;
                    break;
                case SyntaxKind.ClassKeyword:
                case SyntaxKind.StructKeyword:
                case SyntaxKind.InterfaceKeyword:
                case SyntaxKind.EnumKeyword:
                case SyntaxKind.IdentifierToken when token.Text == "record":
                    if (depth == 0 && tokens[i + 1].IsKind(SyntaxKind.IdentifierToken))
                        yield return tokens[i + 1].ValueText;
                    break;
            }
        }
    }

    [Theory]
    [InlineData("namespace A; class Outer(int x) { private class Nested; }", "Outer")]
    [InlineData("namespace A { class First { } } namespace B { enum Second { } }", "First,Second")]
    [InlineData("record struct Id(int Value); internal record Entry; // class Comment", "Id,Entry")]
    [InlineData("delegate Task<int> Work(); interface IWorker<T> where T : class { }", "Work,IWorker")]
    public void FileGuardRecognizesTopLevelDeclarations(string source, string expected) {
        Assert.Equal(expected, string.Join(",", TopLevelNames(source)));
    }

    [Fact]
    public void PlatformDependenciesStayInTheirOwnConnectors() {
        // 通用层由 CheckPlatformIsolation 独立编译，另查组合根和两个连接器之间的引用。
        var root = FindCodeRoot();
        var sdk = new Regex(@"\b(EleCho|Kook|QQBot)\s*\.|using\s+(Kook|QQBot)\s*;");
        var files = new[] { "Core", "Framework", "Module", "Test" }
            .SelectMany(layer => EnumerateProductionSourceFiles(root, layer))
            .Append((RelativePath: "Program.cs", Content: File.ReadAllText(Path.Combine(root, "Program.cs"))));
        foreach (var file in files) {
            foreach (Match reference in sdk.Matches(file.Content)) {
                var name = reference.Groups[1].Success ? reference.Groups[1].Value : reference.Groups[2].Value;
                Assert.True((file.RelativePath, name) is ("Core/Service/QQClientConnector.cs", "QQBot")
                    or ("Core/Service/KookClientConnector.cs", "Kook"), $"{file.RelativePath} → {name}");
            }
        }

        foreach (string path in new[] { "packages.lock.json", "packages.publish.lock.json", "tests/RumDice.Tests/packages.lock.json" }) {
            string contents = File.ReadAllText(Path.Combine(root, path));
            Assert.DoesNotContain("EleCho.GoCqHttpSdk", contents);
            Assert.DoesNotContain("\"Kook.Net\"", contents);
            Assert.Contains("Kook.Net.WebSocket", contents);
            Assert.Contains("QQBot.Net.WebSocket", contents);
        }
    }

    [Fact]
    public void ProductionDoesNotUseLegacyTimeConversion() {
        string root = FindCodeRoot();
        var production = new[] { "Core", "Framework", "Module", "Test" }
            .SelectMany(layer => EnumerateProductionSourceFiles(root, layer))
            .Append((RelativePath: "Program.cs", Content: File.ReadAllText(Path.Combine(root, "Program.cs"))));
        var obsolete = new Regex(@"\bTimeZone\s*\.\s*CurrentTimeZone\b");
        Assert.Empty(production
            .Where(file => obsolete.IsMatch(file.Content))
            .Select(file => file.RelativePath));
    }

    [Fact]
    public void ClassificationNamesUseTypeSuffix() {
        // 只检查项目自己的声明，保留 DateTime.Kind 等外部 API。
        const BindingFlags flags = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static |
            BindingFlags.Public | BindingFlags.NonPublic;
        var violations = new List<string>();
        foreach (var type in typeof(Post).Assembly.GetTypes()) {
            if (type.Namespace?.StartsWith("RumDice.", StringComparison.Ordinal) != true)
                continue;
            void Check(string? name) {
                if (name?.EndsWith("Kind", StringComparison.OrdinalIgnoreCase) == true)
                    violations.Add($"{type.FullName} / {name}");
            }
            Check(type.Name.Split('`')[0]);
            foreach (var member in type.GetMembers(flags)) {
                if (member is PropertyInfo or FieldInfo)
                    Check(member.Name);
                if (member is MethodBase method) {
                    foreach (var parameter in method.GetParameters())
                        Check(parameter.Name);
                }
            }
        }
        Assert.Empty(violations);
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
        var routing = new Regex(@"\b(ChatScope|EventType)\b");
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
    public void ProductionAssemblyHasNoStaticSingletonInstancePropertiesOrFields() {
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

        Assert.DoesNotContain(assembly.GetTypes(), t =>
            t.Name is "ReturnWordStore" or "ReturnWordTable" or "MsgTool" or "IMsgTool" or "MessageProcessor"
                or "CharacterManager" or "CharacterReplyProvider" or "CharacterList" or "CharacterReplies" or "Character");
        Assert.DoesNotContain(typeof(FileConfig).GetProperties(), p =>
            p.Name is "ReturnWordTable" or "ReturnWordBackup" or "DefaultRes");
    }

    [Fact]
    public async Task HostDiContainerResolvesRuntimeEnvCoreServicesAndBuiltInModulesViaConstructorInjection() {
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
        Assert.NotNull(host.Services.GetRequiredService<ReplyTextStore>());
        var renderer = host.Services.GetRequiredService<ReplyRenderer>();
        Assert.NotNull(host.Services.GetRequiredService<MatchCenter>());
        Assert.NotNull(host.Services.GetRequiredService<PostReceiver>());
        var sender = host.Services.GetRequiredService<MessageSender>();
        Assert.Same(sender, host.Services.GetRequiredService<IMessageSender>());
        var platforms = host.Services.GetServices<IPlatformClient>().ToArray();
        Assert.IsType<QQClientConnector>(Assert.Single(platforms, client => client.Platform == Platform.QQ));
        Assert.IsType<KookClientConnector>(Assert.Single(platforms, client => client.Platform == Platform.Kook));
        Assert.All(platforms, client => Assert.False(client.IsEnabled));
        Assert.Contains(host.Services.GetServices<IHostedService>(), service => service is Initializer);
        Assert.NotNull(host.Services.GetRequiredService<IRumTimer>());

        var eventManager = Assert.Single(host.Services.GetServices<EventManager>());
        using var scope = host.Services.CreateScope();
        Assert.Same(eventManager, scope.ServiceProvider.GetRequiredService<EventManager>());

        var manager = host.Services.GetRequiredService<ModuleManager>();
        Assert.Equal(["builtin"], manager.LoadedSourceTable);
        Assert.Equal(4, host.Services.GetRequiredService<ScanStats>().ModuleCount);
        Assert.NotNull(host.Services.GetRequiredService<DiceCommands>());
        Assert.NotNull(host.Services.GetRequiredService<BotCommands>());
        Assert.NotNull(host.Services.GetRequiredService<DeckManager>());
        Assert.Empty(host.Services.GetServices<IReplyOverrideProvider>());
        Assert.NotNull(host.Services.GetRequiredService<Example>());
        Assert.True(host.Services.GetRequiredService<MatchCenter>().TryMatchMessage("。Echo hi", out var result));
        Assert.Equal(nameof(Example.TestEcho), result.Rule.Method.Name);
        Assert.Equal("很高兴程序运行一切正常", Assert.Single(await renderer.ExpandAsync("{ECHOTEST}", default)));
    }

    [Fact]
    public void FrameworkMessagesAndActionsDoNotExposeSdkTypes() {
        Assert.DoesNotContain(typeof(Post).Assembly.GetTypes(), type =>
            type.Name is "KookSend" or "AcceptGroupSend" or "IMsgTool");
        foreach (var type in new[] { typeof(Message), typeof(BotAction), typeof(Reply), typeof(Target), typeof(Connection), typeof(ReplyData), typeof(IReplyOverrideProvider) }) {
            var exposed = type.GetMethods()
                .SelectMany(method => method.GetParameters()
                    .Select(p => p.ParameterType)
                    .Append(method.ReturnType));
            Assert.DoesNotContain(exposed, t => t.Namespace?.StartsWith("Kook") == true ||
                t.Namespace?.StartsWith("QQBot") == true || t.Namespace?.StartsWith("EleCho") == true);
        }
    }
}
