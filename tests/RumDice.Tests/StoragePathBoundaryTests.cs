using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using RumDice.Core.Startup;
using RumDice.Framework;
using Xunit;

namespace RumDice.Tests;

public sealed class StoragePathBoundaryTests
{
    [DataFileType("BoundaryDoc")]
    public sealed class BoundaryDoc
    {
        public string Value { get; set; } = "";
    }

    private static (DataCenter Data, ConcurrentQueue<string> Logs) CreateDataCenter(string instanceRoot, string repositoryRoot = "File")
    {
        var logs = new ConcurrentQueue<string>();
        var logger = InterfaceStub.Create<IRumLogger>((method, args) =>
        {
            if (args is not null)
                logs.Enqueue($"{method.Name}: {string.Join(" | ", args.Select(a => a?.ToString() ?? ""))}");
            return null;
        });

        var data = new DataCenter(logger);
        var settings = new AppSetting();
        settings.FileConfig.RepositoryRoot = repositoryRoot;
        data.Initialize(settings, instanceRoot);
        return (data, logs);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("../escape.json")]
    [InlineData("a/../b.json")]
    [InlineData("a/./b.json")]
    [InlineData("/etc/passwd")]
    [InlineData("/Deck/AllDeck.json")]
    [InlineData("//server/share/a.json")]
    [InlineData("\\File")]
    [InlineData("\\Deck\\AllDeck.json")]
    [InlineData("Deck\\AllDeck.json")]
    [InlineData("Deck/Sub\\a.json")]
    [InlineData("\\\\server\\share\\a.json")]
    [InlineData("C:/a.json")]
    [InlineData("C:a.json")]
    [InlineData("a.json:ads")]
    [InlineData("Deck//AllDeck.json")]
    [InlineData("Deck/")]
    [InlineData("bad\0name.json")]
    [InlineData("line\nbreak.json")]
    [InlineData("line\rbreak.json")]
    [InlineData("tab\tname.json")]
    [InlineData("bad<name>.json")]
    [InlineData("bad\"quote.json")]
    [InlineData("bad|pipe.json")]
    [InlineData("bad?q.json")]
    [InlineData("bad*star.json")]
    [InlineData("trailing-space ")]
    [InlineData("trailing-dot.")]
    [InlineData("dir./file.json")]
    [InlineData("dir /file.json")]
    [InlineData("CON")]
    [InlineData("con.json")]
    [InlineData("PRN.json")]
    [InlineData("AUX.txt.json")]
    [InlineData("NUL")]
    [InlineData("nul.json")]
    [InlineData("COM1.json")]
    [InlineData("com9")]
    [InlineData("LPT1.json")]
    [InlineData("lpt9.backup.json")]
    [InlineData("Deck/CON.json")]
    [InlineData("CON/file.json")]
    public void InvalidRelativeFilePathsAreRejectedConsistently(string badPath)
    {
        using var temp = new TemporaryDirectory();
        using var statics = new StaticScope();
        statics.Capture<DataCenter>();

        Directory.CreateDirectory(Path.Combine(temp.Root, "File"));
        var (data, _) = CreateDataCenter(temp.Root);

        Assert.False(StoragePathGuard.TryNormalizeRelativeFilePath(badPath, out _, out _));
        Assert.False(data.TryReadFile<BoundaryDoc>(badPath, out _));
        Assert.False(data.TryCreateFile(badPath, new BoundaryDoc { Value = "x" }, out var status));
        Assert.Equal(CreateFileStatus.InvalidPath, status);
    }

    [Theory]
    [InlineData("Deck/AllDeck.json", "Deck/AllDeck.json")]
    [InlineData("Deck/AllDeck", "Deck/AllDeck.json")]
    [InlineData("Character/德洛莉丝.json", "Character/德洛莉丝.json")]
    [InlineData("Character/故障机器人", "Character/故障机器人.json")]
    [InlineData("console.json", "console.json")]
    [InlineData("nullable", "nullable.json")]
    [InlineData(".hidden.json", ".hidden.json")]
    [InlineData("a/b/c.JSON", "a/b/c.JSON")]
    public void ValidRelativeFilePathsNormalizeDeterministically(string input, string expected)
    {
        Assert.True(StoragePathGuard.TryNormalizeRelativeFilePath(input, out _, out string normalized));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\\File")]
    [InlineData("/tmp/data")]
    [InlineData("../outside")]
    [InlineData("File/..")]
    [InlineData("C:/data")]
    [InlineData("File/")]
    [InlineData("File//Sub")]
    [InlineData("CON")]
    [InlineData("File/NUL")]
    [InlineData("File\nBad")]
    public void DataCenterInitializeRejectsInvalidOrExternalRepositoryRoot(string badRepoRoot)
    {
        using var temp = new TemporaryDirectory();
        using var statics = new StaticScope();
        statics.Capture<DataCenter>();

        var logger = InterfaceStub.Create<IRumLogger>((_, _) => null);
        var data = new DataCenter(logger);
        var settings = new AppSetting();
        settings.FileConfig.RepositoryRoot = badRepoRoot;

        Assert.Throws<ArgumentException>(() => data.Initialize(settings, temp.Root));
    }

    [Fact]
    public async Task ScanAllSkipsDirectoryAndFileSymlinksWithoutLoadingOutsideJsonOrLeakingTargets()
    {
        using var temp = new TemporaryDirectory();
        using var statics = new StaticScope();
        statics.Capture<DataCenter>();

        string instance = Directory.CreateDirectory(Path.Combine(temp.Root, "instance")).FullName;
        string repo = Directory.CreateDirectory(Path.Combine(instance, "File")).FullName;
        string outside = Directory.CreateDirectory(Path.Combine(temp.Root, "outside-secret-zone")).FullName;

        string validFile = Path.Combine(repo, "valid.json");
        string outsideFile = Path.Combine(outside, "secret.json");
        File.WriteAllText(validFile, """{"fileType":"BoundaryDoc","Value":"safe"}""", new UTF8Encoding(false));
        File.WriteAllText(outsideFile, """{"fileType":"BoundaryDoc","Value":"TOP-SECRET-VALUE"}""", new UTF8Encoding(false));
        byte[] outsideBytes = File.ReadAllBytes(outsideFile);

        string linkedDir = Path.Combine(repo, "linked-dir");
        bool dirLinkCreated = TryCreateDirectoryLink(linkedDir, outside);
        Assert.True(dirLinkCreated, "Expected OS directory symlink or Windows Junction support.");

        string linkedFile = Path.Combine(repo, "linked-file.json");
        bool fileLinkCreated = TryCreateFileSymlink(linkedFile, outsideFile);

        string danglingFile = Path.Combine(repo, "dangling.json");
        bool danglingCreated = TryCreateFileSymlink(danglingFile, Path.Combine(outside, "nonexistent.json"));

        string circularDir = Path.Combine(repo, "loop");
        bool circularCreated = TryCreateDirectoryLink(circularDir, repo);

        var (data, logs) = CreateDataCenter(instance);
        await data.ScanAll();

        Assert.Equal(["valid.json"], data.GetFilePaths());
        Assert.Empty(data.GetFileIssues());
        Assert.Equal("safe", data.ReadFile<BoundaryDoc>("valid.json")!.Value);
        Assert.False(data.TryReadFile<BoundaryDoc>("linked-dir/secret.json", out _));
        if (fileLinkCreated)
            Assert.False(data.TryReadFile<BoundaryDoc>("linked-file.json", out _));
        if (danglingCreated)
            Assert.False(data.TryReadFile<BoundaryDoc>("dangling.json", out _));
        if (circularCreated)
            Assert.False(data.TryReadFile<BoundaryDoc>("loop/valid.json", out _));

        // Logs must record sanitized relative skip notices without exposing external target path.
        Assert.Contains(logs, l => l.Contains("linked-dir"));
        Assert.DoesNotContain(logs, l => l.Contains("outside-secret-zone", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(outsideBytes, File.ReadAllBytes(outsideFile));
    }

    [Fact]
    public void TryCreateFileRejectsSymlinkParentAndDanglingSymlinkWithoutModifyingOutsideFilesOrLeakingExistence()
    {
        using var temp = new TemporaryDirectory();
        using var statics = new StaticScope();
        statics.Capture<DataCenter>();

        string instance = Directory.CreateDirectory(Path.Combine(temp.Root, "instance")).FullName;
        string repo = Directory.CreateDirectory(Path.Combine(instance, "File")).FullName;
        string outside = Directory.CreateDirectory(Path.Combine(temp.Root, "outside-write-target")).FullName;

        string outsideExisting = Path.Combine(outside, "existing.json");
        File.WriteAllText(outsideExisting, """{"fileType":"BoundaryDoc","Value":"untouched"}""", new UTF8Encoding(false));
        byte[] originalOutsideBytes = File.ReadAllBytes(outsideExisting);

        string linkedDir = Path.Combine(repo, "escape");
        Assert.True(TryCreateDirectoryLink(linkedDir, outside), "Expected OS directory symlink or Windows Junction support.");

        string danglingFile = Path.Combine(repo, "dangling.json");
        bool danglingCreated = TryCreateFileSymlink(danglingFile, Path.Combine(outside, "created-via-dangling.json"));

        string linkedExistingFile = Path.Combine(repo, "link-existing.json");
        bool existingLinkCreated = TryCreateFileSymlink(linkedExistingFile, outsideExisting);

        var (data, logs) = CreateDataCenter(instance);

        // Must return InvalidPath (NOT AlreadyExists) even when target file exists outside.
        Assert.False(data.TryCreateFile("escape/existing.json", new BoundaryDoc { Value = "pwn" }, out var s1));
        Assert.Equal(CreateFileStatus.InvalidPath, s1);

        Assert.False(data.TryCreateFile("escape/new.json", new BoundaryDoc { Value = "pwn" }, out var s2));
        Assert.Equal(CreateFileStatus.InvalidPath, s2);

        Assert.False(data.TryCreateFile("escape/sub/deep.json", new BoundaryDoc { Value = "pwn" }, out var s3));
        Assert.Equal(CreateFileStatus.InvalidPath, s3);

        if (danglingCreated)
        {
            Assert.False(data.TryCreateFile("dangling.json", new BoundaryDoc { Value = "pwn" }, out var s4));
            Assert.Equal(CreateFileStatus.InvalidPath, s4);
            Assert.False(File.Exists(Path.Combine(outside, "created-via-dangling.json")));
        }

        if (existingLinkCreated)
        {
            Assert.False(data.TryCreateFile("link-existing.json", new BoundaryDoc { Value = "pwn" }, out var s5));
            Assert.Equal(CreateFileStatus.InvalidPath, s5);
        }

        Assert.Equal(originalOutsideBytes, File.ReadAllBytes(outsideExisting));
        Assert.False(File.Exists(Path.Combine(outside, "new.json")));
        Assert.False(Directory.Exists(Path.Combine(outside, "sub")));
        Assert.Empty(Directory.GetFiles(outside, "*.tmp", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(repo, "*.tmp", SearchOption.AllDirectories));
        Assert.DoesNotContain(logs, l => l.Contains("outside-write-target", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task SymlinkedRepositoryRootAndLogDirectoryAreRejectedAcrossStartupDataCenterAndLogger()
    {
        using var temp = new TemporaryDirectory();
        using var statics = new StaticScope();
        statics.Capture<DataCenter>();
        statics.Capture<RumLogger>();

        string instance = Directory.CreateDirectory(Path.Combine(temp.Root, "instance")).FullName;
        string outsideData = Directory.CreateDirectory(Path.Combine(temp.Root, "outside-data")).FullName;
        string outsideLog = Directory.CreateDirectory(Path.Combine(temp.Root, "outside-log")).FullName;
        File.WriteAllText(Path.Combine(outsideData, "secret.json"), """{"fileType":"BoundaryDoc","Value":"secret"}""");

        string configPath = Path.Combine(instance, "AppSetting.json");
        File.WriteAllText(configPath, """{"ServerConfig":{"QQbot":false,"KOOKbot":false}}""");

        // 1. Symlinked FileConfig.RepositoryRoot (<instance>/File -> outsideData).
        string repoLink = Path.Combine(instance, "File");
        Assert.True(TryCreateDirectoryLink(repoLink, outsideData));

        var exRepo = Assert.Throws<InvalidDataException>(() => LaunchConfiguration.Load(configPath, run: false));
        Assert.Contains("FileConfig.RepositoryRoot", exRepo.Message);
        Assert.DoesNotContain("outside-data", exRepo.Message, StringComparison.OrdinalIgnoreCase);

        var loggerStub = InterfaceStub.Create<IRumLogger>((_, _) => null);
        Assert.Throws<ArgumentException>(() => new DataCenter(loggerStub).Initialize(new AppSetting(), instance));

        Directory.Delete(repoLink);

        // 2. Symlinked fixed Log directory (<instance>/Log -> outsideLog).
        string logLink = Path.Combine(instance, "Log");
        Assert.True(TryCreateDirectoryLink(logLink, outsideLog));

        var exLog = Assert.Throws<InvalidDataException>(() => LaunchConfiguration.Load(configPath, run: false));
        Assert.Contains("Log directory", exLog.Message);
        Assert.DoesNotContain("outside-log", exLog.Message, StringComparison.OrdinalIgnoreCase);

        var rumLogger = new RumLogger();
        rumLogger.Initialize(new AppSetting(), instance);
        rumLogger.Info("BoundaryTest", "must-not-write-outside");
        Assert.Empty(Directory.GetFiles(outsideLog));

        Directory.Delete(logLink);

        // 3. Runtime swap after DataCenter.Initialize: swapping <instance>/File to a symlink blocks ScanAll & TryCreateFile.
        var (data, logs) = CreateDataCenter(instance);
        Assert.True(TryCreateDirectoryLink(repoLink, outsideData));
        await data.ScanAll();
        Assert.Empty(data.GetFilePaths());
        Assert.False(data.TryCreateFile("new.json", new BoundaryDoc { Value = "x" }, out var status));
        Assert.Equal(CreateFileStatus.InvalidPath, status);
        Assert.False(File.Exists(Path.Combine(outsideData, "new.json")));
        Assert.DoesNotContain(logs, l => l.Contains("outside-data", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void RejectedInputSanitizesControlCharactersInLogs()
    {
        using var temp = new TemporaryDirectory();
        using var statics = new StaticScope();
        statics.Capture<DataCenter>();

        Directory.CreateDirectory(Path.Combine(temp.Root, "File"));
        var (data, logs) = CreateDataCenter(temp.Root);

        string malicious = "evil\r\nFAKE-LOG-LINE\t\0.json";
        Assert.False(data.TryReadFile<BoundaryDoc>(malicious, out _));
        Assert.False(data.TryCreateFile(malicious, new BoundaryDoc { Value = "x" }, out var status));
        Assert.Equal(CreateFileStatus.InvalidPath, status);

        Assert.NotEmpty(logs);
        Assert.All(logs, line =>
        {
            Assert.DoesNotContain('\r', line);
            Assert.DoesNotContain('\n', line);
            Assert.DoesNotContain('\0', line);
        });
        Assert.Contains(logs, line => line.Contains(@"\r\nFAKE-LOG-LINE\t\u0000.json"));
    }

    [Fact]
    public void ShippedAppSettingJsonPassesLaunchConfigurationValidation()
    {
        string? dir = AppContext.BaseDirectory;
        string? appSettingPath = null;
        while (dir is not null)
        {
            string candidate = Path.Combine(dir, "AppSetting.json");
            string csproj = Path.Combine(dir, "RumDice.csproj");
            if (File.Exists(candidate) && File.Exists(csproj))
            {
                appSettingPath = candidate;
                break;
            }
            dir = Path.GetDirectoryName(dir);
        }

        Assert.NotNull(appSettingPath);
        var loaded = LaunchConfiguration.Load(appSettingPath!, run: false);
        Assert.Equal("File", loaded.Settings.FileConfig.RepositoryRoot);
        Assert.Equal("System/Text/ReturnWordTable.json", loaded.Settings.FileConfig.ReturnWordTable);
        Assert.Equal("System/Text/ReturnWordBackup.json", loaded.Settings.FileConfig.ReturnWordBackup);
        Assert.Equal("System/Text/DefaultRes.json", loaded.Settings.FileConfig.DefaultRes);
    }

    private static bool TryCreateDirectoryLink(string linkPath, string targetPath)
    {
        try
        {
            Directory.CreateSymbolicLink(linkPath, targetPath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!OperatingSystem.IsWindows())
                return false;
        }

        // On Windows without symlink privileges, fall back to a real NTFS Directory Junction (no admin required).
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{linkPath}\" \"{targetPath}\"",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        });
        process?.WaitForExit();
        return process?.ExitCode == 0 && Directory.Exists(linkPath);
    }

    private static bool TryCreateFileSymlink(string linkPath, string targetPath)
    {
        try
        {
            File.CreateSymbolicLink(linkPath, targetPath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
