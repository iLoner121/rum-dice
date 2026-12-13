using Microsoft.Extensions.DependencyInjection;
using RumDice.Core;
using RumDice.Framework;
using Xunit;

namespace RumDice.Tests {
    public sealed class ModuleScannerTests {
        public interface IExtension;
        public interface ISingleContract;

        [RumModule]
        public sealed class SingleModule : ISingleContract {
            [RegexMatch("^pattern$")]
            [KeyWordMatch("one", "two", Mode = MatchMode.ContainsAll)]
            public void Command(Post _) { }
        }

        public sealed class PlainExtension : IExtension;

        [RumModule]
        public abstract class AbstractModule {
            [ExactMatch("inherited")]
            public void Ignore(Post _) { }
        }

        public sealed class UnmarkedModule : AbstractModule;

        [RumModule]
        public sealed class GenericModule<T>;

        [RumModule]
        private sealed class HiddenModule;

        [RumModule]
        public sealed class MissingDependency(ISingleContract dependency) {
            public ISingleContract Dependency { get; } = dependency;
        }

        [RumModule]
        public sealed class BrokenModule {
            public BrokenModule() => throw new InvalidOperationException("Construction failed");
        }

        [Fact]
        public void OnePassDiscoversPublicConcreteModulesAndOptionalSpiWithIndependentBindings() {
            var assembly = typeof(ModuleScannerTests).Assembly;
            var services = new ServiceCollection();
            services.AddTransient<IExtension, PlainExtension>();
            services.AddRumModules([assembly, assembly], [typeof(IExtension), typeof(IExtension), typeof(ISingleContract)]);
            using var provider = services.BuildServiceProvider();
            var stats = provider.GetRequiredService<ScanStats>();
            var bundle = provider.GetRequiredService<ModuleBundle>();
            Assert.Equal(1, stats.AssemblyCount);
            Assert.Equal(4, stats.SpiCount);
            Assert.Equal(2, stats.InnerServiceCount);
            Assert.Equal(3, stats.EventListenerCount);
            Assert.Equal(2, stats.ScheduleCount);
            Assert.Equal(bundle.MessageRuleTable.Count, stats.MessageRuleCount);
            Assert.Equal(2, bundle.MessageRuleTable.Count(r => r.DeclaringType == typeof(SingleModule)));
            var regex = Assert.Single(bundle.MessageRuleTable, r => r.Type == MessageMatchType.Regex);
            Assert.Equal(200, regex.TimeoutMs);
            Assert.Equal(3, regex.Priority);
            Assert.Equal(ChatScope.Both, regex.Scope);
            Assert.Equal<string>(["one", "two"], Assert.Single(bundle.MessageRuleTable,
                r => r.Type == MessageMatchType.ContainsAll).PatternTable);
            Assert.All(bundle.MessageRuleTable, r => Assert.Equal("builtin", r.SourceId));
            Assert.DoesNotContain(bundle.MessageRuleTable, r => r.Method.Name == "Ignore");
            Assert.Null(provider.GetService<AbstractModule>());
            Assert.Null(provider.GetService<HiddenModule>());
            Assert.Null(provider.GetService<UnmarkedModule>());
            Assert.Null(provider.GetService<GenericModule<int>>());
            Assert.IsType<SingleModule>(provider.GetRequiredService<MissingDependency>().Dependency);
            var resolved = provider.GetServices<IExtension>().ToArray();
            Assert.Same(resolved.OfType<First.SameName>().Single(),
                provider.GetServices<IExtension>().OfType<First.SameName>().Single());
            var extensions = resolved.Select(e => e.GetType()).ToList();
            Assert.Equal(3, extensions.Count);
            Assert.Contains(typeof(PlainExtension), extensions);
            Assert.Contains(typeof(First.SameName), extensions);
            Assert.Contains(typeof(Second.SameName), extensions);
            Assert.NotNull(provider.GetRequiredService<First.SameName>());
            Assert.NotNull(provider.GetRequiredService<Second.SameName>());
            Assert.Throws<ArgumentException>(() => ModuleScanner.Scan("bad", [assembly], [typeof(string)]));
        }

        [Fact]
        public void CommandAliasesShareOnePrefixedAndOneBareRule() {
            using var f = new RoutingFixture();
            var aliases = f.Bundle.MessageRuleTable.Where(r => r.Method.Name == nameof(EchoModule.Roll));
            Assert.Collection(aliases,
                prefixed => {
                    Assert.False(prefixed.WholeWord);
                    Assert.Equal<string>([".r", "。r", ".roll", "。roll"], prefixed.PatternTable);
                },
                bare => {
                    Assert.True(bare.WholeWord);
                    Assert.Equal<string>(["r", "roll"], bare.PatternTable);
                });
            f.Manager.Load(f.Bundle);
            Assert.True(f.Match.TryMatchMessage("。Roll20", out var result));
            Assert.Equal("。Roll", result.MatchedText);
            Assert.Equal<string>([".r", "。r", ".roll", "。roll"], result.Rule.PatternTable);
        }

        [Fact]
        public void SpiDefaultsToSingletonAndHonorsExplicitModuleLifetime() {
            using var provider = new ServiceCollection()
                .AddRumModules([typeof(ModuleScannerTests).Assembly], [typeof(IExtension)])
                .BuildServiceProvider();
            var first = provider.GetServices<IExtension>().ToArray();
            var next = provider.GetServices<IExtension>().ToArray();
            Assert.Same(first.OfType<PlainExtension>().Single(), next.OfType<PlainExtension>().Single());
            Assert.NotSame(first.OfType<Second.SameName>().Single(), next.OfType<Second.SameName>().Single());
        }

        [Fact]
        public void MissingDependenciesAndConstructorFailuresAreReportedAtResolution() {
            using var provider = new ServiceCollection()
                .AddRumModules([typeof(ModuleScannerTests).Assembly])
                .BuildServiceProvider();
            var error = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<MissingDependency>());
            Assert.Contains(nameof(ISingleContract), error.Message);
            Assert.Equal("Construction failed",
                Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<BrokenModule>()).Message);
            Assert.NotNull(provider.GetRequiredService<SingleModule>());
        }

        [Fact]
        public async Task ConcurrentSingletonResolutionAndScopeDisposalUseNativeLifetimes() {
            var log = new CallLog();
            First.SameName.Constructions = 0;
            First.SameName singleton;
            using (var provider = new ServiceCollection()
                .AddSingleton(log)
                .AddRumModules([typeof(ModuleScannerTests).Assembly])
                .BuildServiceProvider(validateScopes: true)) {
                var resolutions = await Task.WhenAll(
                    Enumerable.Range(0, 32)
                        .Select(_ => Task.Run(provider.GetRequiredService<First.SameName>)));
                singleton = resolutions[0];
                Assert.All(resolutions, item => Assert.Same(singleton, item));
                Assert.Equal(1, First.SameName.Constructions);
                Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<EchoModule>());
                using (var scope = provider.CreateScope()) {
                    var scoped = scope.ServiceProvider.GetRequiredService<EchoModule>();
                    Assert.Same(scoped, scope.ServiceProvider.GetRequiredService<EchoModule>());
                    using (var other = provider.CreateScope()) {
                        Assert.NotSame(scoped, other.ServiceProvider.GetRequiredService<EchoModule>());
                        Assert.Same(singleton, other.ServiceProvider.GetRequiredService<First.SameName>());
                    }
                    Assert.Equal(1, log.Disposed);
                    var first = scope.ServiceProvider.GetRequiredService<Second.SameName>();
                    Assert.NotSame(first, scope.ServiceProvider.GetRequiredService<Second.SameName>());
                }
                Assert.Equal(2, log.Disposed);
                Assert.False(singleton.IsDisposed);
            }
            Assert.True(singleton.IsDisposed);
        }
    }
}

namespace RumDice.Tests.First {
    [RumModule(ServiceLifetime.Singleton)]
    public sealed class SameName : ModuleScannerTests.IExtension, IDisposable {
        internal static int Constructions;
        public bool IsDisposed { get; private set; }
        public SameName() => Interlocked.Increment(ref Constructions);
        public void Dispose() => IsDisposed = true;
    }
}

namespace RumDice.Tests.Second {
    [RumModule]
    public sealed class SameName : ModuleScannerTests.IExtension;
}
