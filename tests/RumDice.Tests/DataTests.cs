using System.Collections.Concurrent;
using System.Text;
using Newtonsoft.Json.Linq;
using RumDice.Core;
using RumDice.Framework;
using RumDice.Module;
using Xunit;

namespace RumDice.Tests;

public sealed class DataTests {
    [DataFileType("Document")]
    public sealed class Document {
        public string Text { get; set; } = "";
        public List<string> Items { get; set; } = new();
    }

    [DataFileType("custom.alias")]
    public sealed class AliasedDocument {
        public string Label { get; set; } = "";
    }

    public sealed class PlainConfig {
        public int Count { get; set; }
    }

    private static (DataCenter Data, ConcurrentQueue<string> Logs) Create(string root) {
        var logs = new ConcurrentQueue<string>();
        var logger = InterfaceStub.Create<IRumLogger>((method, args) => {
            if (args is not null)
                logs.Enqueue($"{method.Name}: {string.Join(" | ", args.Select(a => a?.ToString() ?? ""))}");
            return null;
        });
        var data = new DataCenter(logger);
        string fullRoot = Path.GetFullPath(root);
        string instanceRoot = Path.GetDirectoryName(fullRoot)!;
        string repoName = Path.GetFileName(fullRoot);
        var settings = new AppSetting();
        settings.FileConfig.RepositoryRoot = repoName;
        data.Initialize(settings, instanceRoot);
        return (data, logs);
    }

    [Fact]
    public async Task ScanAndReadValidJsonPreservesSourceBytesAndHandlesUtf8Bom() {
        using var temp = new TemporaryDirectory();
        using var statics = new StaticScope();
        statics.Capture<DataCenter>();

        string root = Path.Combine(temp.Root, "repository");
        string deckDir = Directory.CreateDirectory(Path.Combine(root, "Deck")).FullName;
        string charDir = Directory.CreateDirectory(Path.Combine(root, "Character")).FullName;

        string bomFile = Path.Combine(deckDir, "AllDeck.json");
        string noBomFile = Path.Combine(charDir, "bot.json");
        string plainFile = Path.Combine(deckDir, "plain.json");

        File.WriteAllText(bomFile,
            """{"fileType":"Deck","readType":3,"remark":"牌堆","table":{"main":["a","b"]}}""",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        File.WriteAllText(noBomFile,
            """{"fileType":"Character","name":"故障机器人","table":{"draw":"抽牌"}}""",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.WriteAllText(plainFile,
            """{"custom":["x","y"]}""",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        byte[] bomBytes = File.ReadAllBytes(bomFile);
        byte[] noBomBytes = File.ReadAllBytes(noBomFile);
        byte[] plainBytes = File.ReadAllBytes(plainFile);

        var (data, _) = Create(root);
        await data.ScanAll();

        Assert.Empty(data.GetFileIssues());
        Assert.Equal(["Character/bot.json", "Deck/AllDeck.json", "Deck/plain.json"], data.GetFilePaths());

        var deck = Assert.IsType<Deck>(data.ReadFile<Deck>("Deck/AllDeck.json"));
        Assert.Equal(["a", "b"], deck.table["main"]);
        Assert.False(data.TryReadFile<Deck>("\\Deck\\AllDeck.json", out _));
        Assert.True(data.TryReadFile<Deck>("Deck/AllDeck", out var normalizedDeck));
        Assert.Equal("牌堆", normalizedDeck!.remark);

        var character = Assert.IsType<Character>(data.ReadFile<Character>("Character/bot.json"));
        Assert.Equal("故障机器人", character.name);
        Assert.Null(character.remark);

        var plain = Assert.IsType<Dictionary<string, List<string>>>(data.ReadFile<Dictionary<string, List<string>>>("Deck/plain.json"));
        Assert.Equal(["x", "y"], plain["custom"]);

        var decksByType = data.ReadFilesByType<Deck>();
        Assert.Single(decksByType);
        Assert.Equal(["a", "b"], decksByType[0].table["main"]);
        var charsByType = data.ReadFilesByType<Character>();
        Assert.Single(charsByType);
        Assert.Equal("故障机器人", charsByType[0].name);

        // Mixed directory cleanly separates declared Deck from unwrapped dictionary.
        var plainDecks = data.ReadFilesInDirectory<Dictionary<string, List<string>>>("Deck");
        Assert.Single(plainDecks);
        Assert.Equal(["x", "y"], plainDecks[0]["custom"]);

        Assert.Equal(bomBytes, File.ReadAllBytes(bomFile));
        Assert.Equal(noBomBytes, File.ReadAllBytes(noBomFile));
        Assert.Equal(plainBytes, File.ReadAllBytes(plainFile));
    }

    [Fact]
    public async Task CorruptTruncatedNonObjectAndInvalidMetadataProduceLocatableIssuesWithoutBlockingValidFiles() {
        using var temp = new TemporaryDirectory();
        using var statics = new StaticScope();
        statics.Capture<DataCenter>();

        string root = Directory.CreateDirectory(Path.Combine(temp.Root, "repository")).FullName;
        var files = new Dictionary<string, string> {
            ["valid.json"] = """{"fileType":"Document","Text":"ok"}""",
            ["empty.json"] = "",
            ["truncated.json"] = """{"Text":"cut""",
            ["array.json"] = "[1, 2, 3]",
            ["scalar.json"] = "\"just-a-string\"",
            ["duplicate.json"] = """{"Text":"a","Text":"b"}""",
            ["bad-meta.json"] = """{"fileType":123,"Text":"x"}""",
            ["trailing.json"] = """{"Text":"ok"} trailing"""
        };

        var originalBytes = new Dictionary<string, byte[]>();
        foreach (var (name, content) in files) {
            string full = Path.Combine(root, name);
            File.WriteAllText(full, content, new UTF8Encoding(false));
            originalBytes[name] = File.ReadAllBytes(full);
        }

        var (data, logs) = Create(root);
        await data.ScanAll();

        Assert.True(data.TryReadFile<Document>("valid.json", out var valid));
        Assert.Equal("ok", valid!.Text);

        var issues = data.GetFileIssues();
        Assert.Equal(7, issues.Count);
        var issueByPath = issues.ToDictionary(i => i.RelativePath, StringComparer.Ordinal);

        Assert.Equal(DataFileIssueKind.InvalidJson, issueByPath["empty.json"].Kind);
        Assert.Equal(DataFileIssueKind.InvalidJson, issueByPath["truncated.json"].Kind);
        Assert.Contains("truncated.json", issueByPath["truncated.json"].FullPath);
        Assert.Equal(DataFileIssueKind.InvalidRootType, issueByPath["array.json"].Kind);
        Assert.Equal(DataFileIssueKind.InvalidRootType, issueByPath["scalar.json"].Kind);
        Assert.Equal(DataFileIssueKind.InvalidJson, issueByPath["duplicate.json"].Kind);
        Assert.Equal(DataFileIssueKind.InvalidMetadata, issueByPath["bad-meta.json"].Kind);
        Assert.Equal(DataFileIssueKind.InvalidJson, issueByPath["trailing.json"].Kind);

        Assert.False(data.TryReadFile<Document>("truncated.json", out var brokenRead));
        Assert.Null(brokenRead);
        Assert.False(data.TryReadFile<Document>("missing.json", out var missingRead));
        Assert.Null(missingRead);
        Assert.False(issueByPath.ContainsKey("missing.json"));
        Assert.Contains(logs, l => l.Contains("truncated.json") && l.Contains(nameof(DataFileIssueKind.InvalidJson)));

        foreach (var (name, bytes) in originalBytes)
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(root, name)));
    }

    [Fact]
    public async Task TypeMismatchAndDeserializationFailureReturnFalseWithLocatableLogs() {
        using var temp = new TemporaryDirectory();
        using var statics = new StaticScope();
        statics.Capture<DataCenter>();

        string root = Directory.CreateDirectory(Path.Combine(temp.Root, "repository")).FullName;
        File.WriteAllText(Path.Combine(root, "typed.json"),
            """{"fileType":"Deck","table":{"a":["1"]}}""");
        File.WriteAllText(Path.Combine(root, "wrong-shape.json"),
            """{"Count":"not-an-integer"}""");
        File.WriteAllText(Path.Combine(root, "untagged.json"),
            """{"Text":"plain"}""");
        File.WriteAllText(Path.Combine(root, "aliased.json"),
            """{"fileType":"custom.alias","Label":"v1"}""");

        var (data, logs) = Create(root);
        await data.ScanAll();

        // Declared vs different declared -> TypeMismatch.
        Assert.False(data.TryReadFile<ReturnWordTable>("typed.json", out var wrongType));
        Assert.Null(wrongType);
        Assert.Contains(logs, l => l.Contains(nameof(DataFileIssueKind.TypeMismatch)) && l.Contains("typed.json"));

        // Declared on disk vs unannotated target -> TypeMismatch.
        Assert.False(data.TryReadFile<PlainConfig>("typed.json", out _));

        // Untagged on disk vs declared target -> TypeMismatch.
        Assert.False(data.TryReadFile<Document>("untagged.json", out _));

        // Unannotated target cannot use ReadFilesByType.
        Assert.Empty(data.ReadFilesByType<PlainConfig>());

        // Custom alias decouples on-disk fileType from C# class name.
        var aliased = data.ReadFilesByType<AliasedDocument>();
        Assert.Single(aliased);
        Assert.Equal("v1", aliased[0].Label);

        // Untagged on disk vs unannotated target with incompatible field -> DeserializationFailed.
        Assert.False(data.TryReadFile<PlainConfig>("wrong-shape.json", out var wrongShape));
        Assert.Null(wrongShape);
        Assert.Contains(logs, l => l.Contains(nameof(DataFileIssueKind.DeserializationFailed)) && l.Contains("wrong-shape.json"));
    }

    [Fact]
    public async Task ReadUsesStartupSnapshotIgnoresReadTypeAndAppliesExternalChangesOnlyAfterRestart() {
        using var temp = new TemporaryDirectory();
        using var statics = new StaticScope();
        statics.Capture<DataCenter>();

        string root = Directory.CreateDirectory(Path.Combine(temp.Root, "repository")).FullName;
        string mode1 = Path.Combine(root, "mode1.json");
        string mode2 = Path.Combine(root, "mode2.json");
        string mode3 = Path.Combine(root, "mode3.json");
        string modeUnknown = Path.Combine(root, "mode99.json");
        string modeOmitted = Path.Combine(root, "omitted.json");

        File.WriteAllText(mode1, """{"fileType":"Document","readType":1,"Text":"v1-mode1"}""");
        File.WriteAllText(mode2, """{"fileType":"Document","readType":2,"Text":"v1-mode2"}""");
        File.WriteAllText(mode3, """{"fileType":"Document","readType":3,"Text":"v1-mode3"}""");
        File.WriteAllText(modeUnknown, """{"fileType":"Document","readType":99,"Text":"v1-mode99"}""");
        File.WriteAllText(modeOmitted, """{"fileType":"Document","Text":"v1-omitted"}""");

        var (data, _) = Create(root);
        await data.ScanAll();

        // Exceed legacy readType=2 eviction threshold (10).
        for (int i = 0; i < 15; i++)
            Assert.Equal("v1-mode2", data.ReadFile<Document>("mode2.json")!.Text);

        Assert.Equal("v1-mode99", data.ReadFile<Document>("mode99.json")!.Text);
        Assert.Equal("v1-omitted", data.ReadFile<Document>("omitted.json")!.Text);

        // External disk mutations must not affect running snapshot.
        File.WriteAllText(mode1, """{"fileType":"Document","readType":1,"Text":"v2-edited"}""");
        File.Delete(mode3);
        File.WriteAllText(Path.Combine(root, "external.json"), """{"fileType":"Document","Text":"external-new"}""");

        Assert.Equal("v1-mode1", data.ReadFile<Document>("mode1.json")!.Text);
        Assert.Equal("v1-mode3", data.ReadFile<Document>("mode3.json")!.Text);
        Assert.False(data.TryReadFile<Document>("external.json", out _));

        // Simulated restart picks up latest disk contents.
        var (restarted, _) = Create(root);
        await restarted.ScanAll();

        Assert.Equal("v2-edited", restarted.ReadFile<Document>("mode1.json")!.Text);
        Assert.False(restarted.TryReadFile<Document>("mode3.json", out _));
        Assert.Equal("external-new", restarted.ReadFile<Document>("external.json")!.Text);
    }

    [Fact]
    public async Task ScanAllOnMissingRootDirectorySucceedsWithoutCreatingDirectory() {
        using var temp = new TemporaryDirectory();
        using var statics = new StaticScope();
        statics.Capture<DataCenter>();

        string root = Path.Combine(temp.Root, "missing-repo");
        var (data, _) = Create(root);
        await data.ScanAll();

        Assert.False(Directory.Exists(root));
        Assert.Empty(data.GetFilePaths());
        Assert.Empty(data.GetFileIssues());
    }

    [Fact]
    public void TryCreateFileWritesJsonWithoutReadTypeAndMakesEntryImmediatelyReadable() {
        using var temp = new TemporaryDirectory();
        using var statics = new StaticScope();
        statics.Capture<DataCenter>();

        string root = Path.Combine(temp.Root, "repository");
        var (data, _) = Create(root);

        var source = new Document { Text = "朗姆骰 Unicode", Items = ["a", "b"] };
        Assert.True(data.TryCreateFile("nested/sample", source, out var status));
        Assert.Equal(CreateFileStatus.Created, status);

        // Mutating the caller object after creation must not affect snapshot.
        source.Text = "mutated-after-create";
        source.Items.Add("c");

        Assert.True(data.TryReadFile<Document>("nested/sample.json", out var loaded));
        Assert.False(data.TryReadFile<Document>("\\nested\\sample.json", out _));
        Assert.Equal("朗姆骰 Unicode", loaded!.Text);
        Assert.Equal(["a", "b"], loaded.Items);

        string diskPath = Path.Combine(root, "nested", "sample.json");
        byte[] raw = File.ReadAllBytes(diskPath);
        Assert.False(raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF);
        string json = Encoding.UTF8.GetString(raw);
        Assert.Contains("\"fileType\": \"Document\"", json);
        Assert.DoesNotContain("readType", json);

        // Create unwrapped dictionary: unannotated T omits fileType automatically.
        var plain = new Dictionary<string, List<string>> { ["d1"] = ["card1"] };
        Assert.True(data.TryCreateFile("Deck/plain-new.json", plain, out var plainStatus));
        Assert.Equal(CreateFileStatus.Created, plainStatus);
        Assert.DoesNotContain("fileType", File.ReadAllText(Path.Combine(root, "Deck", "plain-new.json")));
        Assert.Equal(["card1"], data.ReadFile<Dictionary<string, List<string>>>("Deck/plain-new.json")!["d1"]);

        // Create explicitly aliased type: writes declared alias rather than C# class name.
        Assert.True(data.TryCreateFile("alias-new.json", new AliasedDocument { Label = "ok" }, out var aliasStatus));
        Assert.Equal(CreateFileStatus.Created, aliasStatus);
        Assert.Contains("\"fileType\": \"custom.alias\"", File.ReadAllText(Path.Combine(root, "alias-new.json")));
        Assert.Equal("ok", data.ReadFile<AliasedDocument>("alias-new.json")!.Label);
    }

    [Fact]
    public async Task TryCreateFileReturnsAlreadyExistsAndPreservesOriginalBytesAndSnapshot() {
        using var temp = new TemporaryDirectory();
        using var statics = new StaticScope();
        statics.Capture<DataCenter>();

        string root = Directory.CreateDirectory(Path.Combine(temp.Root, "repository")).FullName;
        string scannedPath = Path.Combine(root, "existing.json");
        File.WriteAllText(scannedPath, """{"fileType":"Document","Text":"from-disk"}""", new UTF8Encoding(false));
        byte[] scannedBytes = File.ReadAllBytes(scannedPath);

        var (data, _) = Create(root);
        await data.ScanAll();

        // 1. Conflict against scanned file.
        Assert.False(data.TryCreateFile("existing.json", new Document { Text = "overwrite" }, out var s1));
        Assert.Equal(CreateFileStatus.AlreadyExists, s1);
        Assert.Equal(scannedBytes, File.ReadAllBytes(scannedPath));
        Assert.Equal("from-disk", data.ReadFile<Document>("existing.json")!.Text);

        // 2. Conflict against file created earlier in same session.
        Assert.True(data.TryCreateFile("created.json", new Document { Text = "first" }, out var s2));
        Assert.Equal(CreateFileStatus.Created, s2);
        byte[] createdBytes = File.ReadAllBytes(Path.Combine(root, "created.json"));

        Assert.False(data.TryCreateFile("created.json", new Document { Text = "second" }, out var s3));
        Assert.Equal(CreateFileStatus.AlreadyExists, s3);
        Assert.Equal(createdBytes, File.ReadAllBytes(Path.Combine(root, "created.json")));
        Assert.Equal("first", data.ReadFile<Document>("created.json")!.Text);

        // 3. Conflict against file added externally on disk after ScanAll.
        string externalPath = Path.Combine(root, "external.json");
        File.WriteAllText(externalPath, """{"fileType":"Document","Text":"external"}""", new UTF8Encoding(false));
        byte[] externalBytes = File.ReadAllBytes(externalPath);

        Assert.False(data.TryCreateFile("external.json", new Document { Text = "clash" }, out var s4));
        Assert.Equal(CreateFileStatus.AlreadyExists, s4);
        Assert.Equal(externalBytes, File.ReadAllBytes(externalPath));
        Assert.False(data.TryReadFile<Document>("external.json", out _));
    }

    [Fact]
    public void TryCreateFileFailuresLeaveNoPartialTargetOrTempFileAndDoNotPolluteSnapshot() {
        using var temp = new TemporaryDirectory();
        using var statics = new StaticScope();
        statics.Capture<DataCenter>();

        string root = Directory.CreateDirectory(Path.Combine(temp.Root, "repository")).FullName;
        var (data, _) = Create(root);

        // Directory at target path.
        string dirConflict = Directory.CreateDirectory(Path.Combine(root, "blocked.json")).FullName;
        Assert.False(data.TryCreateFile("blocked.json", new Document { Text = "x" }, out var dirStatus));
        Assert.Equal(CreateFileStatus.AlreadyExists, dirStatus);
        Assert.True(Directory.Exists(dirConflict));
        Assert.False(data.TryReadFile<Document>("blocked.json", out _));

        // Regular file blocking parent directory creation.
        File.WriteAllText(Path.Combine(root, "file-parent"), "not-a-directory");
        Assert.False(data.TryCreateFile("file-parent/child.json", new Document { Text = "x" }, out var ioStatus));
        Assert.Equal(CreateFileStatus.IoError, ioStatus);
        Assert.False(data.TryReadFile<Document>("file-parent/child.json", out _));

        // Invalid paths.
        foreach (string badPath in new[] { "", "   ", "../escape.json", "a/../b.json", "/etc/passwd", @"\\server\share\a.json", @"C:\a.json" }) {
            Assert.False(data.TryCreateFile(badPath, new Document { Text = "x" }, out var badPathStatus));
            Assert.Equal(CreateFileStatus.InvalidPath, badPathStatus);
        }

        // Invalid contents (null, non-object root, JObject).
        Assert.False(data.TryCreateFile<Document?>("null.json", null, out var nullStatus));
        Assert.Equal(CreateFileStatus.InvalidContent, nullStatus);
        Assert.False(data.TryCreateFile("array-root.json", new List<int> { 1, 2, 3 }, out var arrayStatus));
        Assert.Equal(CreateFileStatus.InvalidContent, arrayStatus);
        Assert.False(data.TryCreateFile("jobj.json", new JObject { ["a"] = 1 }, out var jobjStatus));
        Assert.Equal(CreateFileStatus.InvalidContent, jobjStatus);

        Assert.Empty(Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories));
        Assert.Empty(data.GetFilePaths());
    }

    [Fact]
    [Trait("Category", "Concurrency")]
    public async Task ConcurrentTryCreateFileToSeparateAndSamePathsPreservesConsistency() {
        using var temp = new TemporaryDirectory();
        using var statics = new StaticScope();
        statics.Capture<DataCenter>();

        string root = Directory.CreateDirectory(Path.Combine(temp.Root, "repository")).FullName;
        var (data, _) = Create(root);

        // 16 distinct files created concurrently.
        var startSeparate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var separateTasks = Enumerable.Range(0, 16).Select(async i => {
            await startSeparate.Task;
            bool ok = data.TryCreateFile($"parallel-{i}.json", new Document { Text = $"payload-{i}" }, out var status);
            return (ok, status);
        }).ToArray();

        startSeparate.SetResult();
        var separateResults = await Task.WhenAll(separateTasks).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.All(separateResults, r => {
            Assert.True(r.ok);
            Assert.Equal(CreateFileStatus.Created, r.status);
        });
        for (int i = 0; i < separateTasks.Length; i++)
            Assert.Equal($"payload-{i}", data.ReadFile<Document>($"parallel-{i}.json")!.Text);

        // 16 threads racing to create the same file path.
        var startRace = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var raceTasks = Enumerable.Range(0, 16).Select(async i => {
            await startRace.Task;
            bool ok = data.TryCreateFile("race.json", new Document { Text = $"winner-{i}" }, out var status);
            return (Index: i, Ok: ok, Status: status);
        }).ToArray();

        startRace.SetResult();
        var raceResults = await Task.WhenAll(raceTasks).WaitAsync(TimeSpan.FromSeconds(10));
        var winner = Assert.Single(raceResults, r => r.Ok);
        Assert.Equal(CreateFileStatus.Created, winner.Status);
        Assert.All(raceResults.Where(r => !r.Ok), r => Assert.Equal(CreateFileStatus.AlreadyExists, r.Status));

        Assert.Equal($"winner-{winner.Index}", data.ReadFile<Document>("race.json")!.Text);
        Assert.Contains($"winner-{winner.Index}", File.ReadAllText(Path.Combine(root, "race.json")));
        Assert.Empty(Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    [Trait("Category", "Concurrency")]
    public async Task RepeatedAndConcurrentReadsReturnIndependentInstancesAndHideInternalNodeTree() {
        using var temp = new TemporaryDirectory();
        using var statics = new StaticScope();
        statics.Capture<DataCenter>();

        string root = Directory.CreateDirectory(Path.Combine(temp.Root, "repository")).FullName;
        File.WriteAllText(Path.Combine(root, "deck.json"),
            """{"fileType":"Deck","remark":"origin","table":{"main":["card-a","card-b"]}}""");

        var (data, _) = Create(root);
        await data.ScanAll();

        var first = Assert.IsType<Deck>(data.ReadFile<Deck>("deck.json"));
        var second = Assert.IsType<Deck>(data.ReadFile<Deck>("deck.json"));
        Assert.NotSame(first, second);
        Assert.NotSame(first.table, second.table);
        Assert.NotSame(first.table["main"], second.table["main"]);

        // Mutate top-level property, dictionary, and nested list.
        first.remark = "tampered";
        first.table["main"].Add("injected");
        first.table["extra"] = ["z"];

        var third = Assert.IsType<Deck>(data.ReadFile<Deck>("deck.json"));
        Assert.Equal("origin", third.remark);
        Assert.Equal(["card-a", "card-b"], third.table["main"]);
        Assert.False(third.table.ContainsKey("extra"));

        // Internal node tree must remain hidden.
        Assert.Null(data.ReadFile<JObject>("deck.json"));
        Assert.False(data.TryReadFile<JToken>("deck.json", out _));
        Assert.Empty(data.ReadFilesInDirectory<JObject>(""));

        // Concurrent reads return independent valid copies.
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = Enumerable.Range(0, 16).Select(async i => {
            await start.Task;
            var d = data.ReadFile<Deck>("deck.json")!;
            d.table["main"].Add($"thread-{i}");
            return d;
        }).ToArray();

        start.SetResult();
        var results = await Task.WhenAll(reads).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(16, results.Distinct(ReferenceEqualityComparer.Instance).Count());
        Assert.Equal(["card-a", "card-b"], data.ReadFile<Deck>("deck.json")!.table["main"]);
    }

    [Fact]
    public async Task ReadFilesInDirectoryMatchesSegmentBoundaryAndRejectsBackslashOrLeadingSlashPaths() {
        using var temp = new TemporaryDirectory();
        using var statics = new StaticScope();
        statics.Capture<DataCenter>();

        string root = Path.Combine(temp.Root, "repository");
        Directory.CreateDirectory(Path.Combine(root, "Deck"));
        Directory.CreateDirectory(Path.Combine(root, "DeckBackup"));

        File.WriteAllText(Path.Combine(root, "Deck", "a.json"), """{"fileType":"Document","Text":"in-deck"}""");
        File.WriteAllText(Path.Combine(root, "DeckBackup", "b.json"), """{"fileType":"Document","Text":"in-backup"}""");

        var (data, _) = Create(root);
        await data.ScanAll();

        var fromBare = data.ReadFilesInDirectory<Document>("Deck");
        var fromSlash = data.ReadFilesInDirectory<Document>("Deck/");
        Assert.Single(fromBare);
        Assert.Single(fromSlash);
        Assert.Equal("in-deck", fromBare[0].Text);
        Assert.Equal("in-deck", fromSlash[0].Text);
        Assert.Equal(["Deck/a.json"], data.GetFilePaths("Deck"));
        Assert.Equal(["Deck/a.json"], data.GetFilePaths("Deck/"));
        Assert.Equal(["Deck/a.json", "DeckBackup/b.json"], data.GetFilePaths(""));
        Assert.Equal(["Deck/a.json", "DeckBackup/b.json"], data.GetFilePaths(null));

        Assert.Empty(data.ReadFilesInDirectory<Document>("\\Deck"));
        Assert.Empty(data.ReadFilesInDirectory<Document>("/Deck"));
        Assert.Empty(data.GetFilePaths("\\Deck"));
        Assert.Empty(data.GetFilePaths("/Deck"));
    }

    [Fact]
    public async Task CoreDataLoadsAndReloadsReturnWordsInMemoryWithoutModifyingDiskFiles() {
        using var temp = new TemporaryDirectory();
        using var statics = new StaticScope();
        statics.Capture<CoreData>();
        statics.Capture<DataCenter>();

        string textDir = Directory.CreateDirectory(Path.Combine(temp.Root, "File", "System", "Text")).FullName;
        string primaryPath = Path.Combine(textDir, "ReturnWordTable.json");
        string backupPath = Path.Combine(textDir, "ReturnWordBackup.json");
        string defaultPath = Path.Combine(textDir, "DefaultRes.json");

        File.WriteAllText(primaryPath,
            """{"fileType":"ReturnWordTable","readType":3,"table":{"cmd.a":{"default":"primary-a"}}}""",
            new UTF8Encoding(false));
        File.WriteAllText(backupPath,
            """{"fileType":"ReturnWordTable","readType":1,"table":{"cmd.a":{"default":"backup-a"}}}""",
            new UTF8Encoding(false));
        File.WriteAllText(defaultPath,
            """{"fileType":"ReturnWordTable","table":{"cmd.b":{"default":"default-b"}}}""",
            new UTF8Encoding(false));

        byte[] primaryBytes = File.ReadAllBytes(primaryPath);
        byte[] backupBytes = File.ReadAllBytes(backupPath);
        byte[] defaultBytes = File.ReadAllBytes(defaultPath);

        var settings = new AppSetting();
        var logger = InterfaceStub.Create<IRumLogger>((_, _) => null);
        var dataCenter = new DataCenter(logger);
        dataCenter.Initialize(settings, temp.Root);
        await dataCenter.ScanAll();

        var coreData = new CoreData(dataCenter, logger, settings, temp.Root);
        coreData.FuncTable["cmd.a"] = new MyMethodInfo(typeof(DataTests).GetMethod(nameof(Create), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!);
        coreData.FuncTable["cmd.b"] = new MyMethodInfo(typeof(DataTests).GetMethod(nameof(Create), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!);

        await coreData.LoadReturnWord();
        Assert.NotNull(coreData.ActiveReturnWordTable);
        Assert.Equal("primary-a", coreData.ActiveReturnWordTable!.table["cmd.a"]["default"]);
        Assert.Equal("{0}", coreData.ActiveReturnWordTable.table["cmd.b"]["default"]);

        var customRes = new ReturnWordTable();
        customRes.table["cmd.a"] = new Dictionary<string, string> { ["default"] = "persona-a" };
        await coreData.ReLoadRes(customRes, "Test");
        Assert.Equal("persona-a", coreData.ActiveReturnWordTable!.table["cmd.a"]["default"]);
        Assert.Equal("default-b", coreData.ActiveReturnWordTable.table["cmd.b"]["default"]);

        Assert.Equal(primaryBytes, File.ReadAllBytes(primaryPath));
        Assert.Equal(backupBytes, File.ReadAllBytes(backupPath));
        Assert.Equal(defaultBytes, File.ReadAllBytes(defaultPath));
    }
}
