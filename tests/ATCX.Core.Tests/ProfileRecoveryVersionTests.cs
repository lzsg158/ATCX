using ATCX.Speech.Settings;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class ProfileRecoveryVersionTests : IDisposable
{
    private const int Limit = 32 * 1024;
    private readonly string root = Path.Combine(Path.GetTempPath(), "ATCX-" + Guid.NewGuid().ToString("N"));
    private string Primary => Path.Combine(root, "Profiles", "settings-1.json");
    private string Backup => Primary + ".bak";

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    private async Task<UserProfileStore> WithBackup()
    {
        var store = new UserProfileStore(root);
        var empty = await store.LoadAsync(1);
        var saved = await store.SaveAsync(empty, empty.Profile with { RetrySeconds = 15 });
        await store.SaveAsync(saved, saved.Profile with { RetrySeconds = 30 });
        Assert.True(File.Exists(Backup));
        return store;
    }

    [Theory]
    [InlineData("depth-first", ProfileSource.Unsupported)]
    [InlineData("version-first", ProfileSource.Unsupported)]
    [InlineData("conflicting-versions", ProfileSource.Unsupported)]
    [InlineData("wide-version", ProfileSource.Unsupported)]
    [InlineData("bom-version", ProfileSource.Unsupported)]
    [InlineData("oversize", ProfileSource.Damaged)]
    public async Task OlderBackupCannotDowngradeAnUnknownPrimary(string scenario, ProfileSource expected)
    {
        var store = await WithBackup();
        var backup = await File.ReadAllBytesAsync(Backup);
        var future = scenario switch
        {
            "depth-first" => """{"Extra":[[[[[[[1]]]]]]],"Version":2}""",
            "version-first" => """{"Version":2,"Extra":[[[[[[[1]]]]]]]}""",
            "conflicting-versions" => """{"Version":2,"Version":1}""",
            "wide-version" => """{"Version":4294967296}""",
            "bom-version" => "\uFEFF" + """{"Version":2}""",
            _ => new string(' ', Limit) + """{"Version":2}"""
        };
        await File.WriteAllTextAsync(Primary, future);
        var read = await store.LoadAsync(1);
        Assert.Equal(expected, read.Source);
        Assert.False(read.CanSave);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(read, read.Profile));
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(future), await File.ReadAllBytesAsync(Primary));
        Assert.Equal(backup, await File.ReadAllBytesAsync(Backup));
    }

    [Fact]
    public async Task PendingEmptyFileRecoveryCannotOverwriteOversizedReplacement()
    {
        var store = await WithBackup();
        await File.WriteAllBytesAsync(Primary, []);
        var recovery = await store.LoadAsync(1);
        Assert.Equal(ProfileSource.Backup, recovery.Source);
        Assert.Equal(15, recovery.Profile.RetrySeconds);
        var backup = await File.ReadAllBytesAsync(Backup);
        var replacement = new string(' ', Limit + 1);
        await File.WriteAllTextAsync(Primary, replacement);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(recovery, recovery.Profile));
        Assert.Equal(replacement, await File.ReadAllTextAsync(Primary));
        Assert.Equal(backup, await File.ReadAllBytesAsync(Backup));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OversizedFallbackIsNotAMissingProfile(bool backup)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Primary)!);
        var path = backup ? Backup : Path.Combine(root, "voices.json");
        var contents = new string(' ', Limit + 1);
        await File.WriteAllTextAsync(path, contents);
        var store = new UserProfileStore(root);
        var read = await store.LoadAsync(1);
        Assert.Equal(ProfileSource.Damaged, read.Source);
        Assert.False(read.CanSave);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(read, read.Profile));
        Assert.False(File.Exists(Primary));
        Assert.Equal(contents, await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task SizeLimitIsInclusiveAndAnOrdinaryBrokenV1RemainsRecoverable()
    {
        var store = await WithBackup();
        var primary = await File.ReadAllTextAsync(Primary);
        await File.WriteAllTextAsync(Primary, primary.PadRight(Limit));
        Assert.Equal(Limit, new FileInfo(Primary).Length);
        Assert.Equal(ProfileSource.Saved, (await store.LoadAsync(1)).Source);
        await File.WriteAllTextAsync(Primary, """{"Version":1,"Seats":[""");
        var recovery = await store.LoadAsync(1);
        Assert.Equal(ProfileSource.Backup, recovery.Source);
        await store.SaveAsync(recovery, recovery.Profile);
        Assert.Equal(15, (await store.LoadAsync(1)).Profile.RetrySeconds);
        Assert.Equal(await File.ReadAllBytesAsync(Backup), await File.ReadAllBytesAsync(Primary));
    }
}
