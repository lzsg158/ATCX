using ATCX.Core.Domain;
using ATCX.Speech;
using ATCX.Speech.Doubao;
using ATCX.Speech.Settings;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class UserProfileStoreTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ATCX-" + Guid.NewGuid().ToString("N"));
    private UserProfileStore Store => new(root);
    private string PathFor(int slot = 1) => Path.Combine(root, "Profiles", $"settings-{slot}.json");

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    [Fact]
    public async Task ProfilesRemainIndependentAndDoNotInventVoices()
    {
        var first = await Store.LoadAsync(1);
        Assert.Equal(ProfileSource.New, first.Source);
        Assert.Empty(first.Profile.Seats);
        Assert.False(Directory.Exists(root));
        var voices = Enum.GetValues<ControllerPosition>().Select(s => new ControllerSeatVoiceSelection(s,
            s == ControllerPosition.Tower ? "tower-zh" : null, "en_" + s)).ToArray();
        await Store.SaveAsync(first, first.Profile with
        {
            PreviewLanguage = SpeechLanguage.InternationalEnglish, PreviewSpeed = 1.4, RetrySeconds = 30, Seats = voices
        });
        var second = await Store.LoadAsync(2);
        Assert.Equal(ProfileSource.New, second.Source);
        Assert.Equal(5, second.Profile.RetrySeconds);
        await Store.SaveAsync(second, second.Profile);
        voices[0] = new(ControllerPosition.Tower, "not-saved", null);
        var current = await Store.LoadAsync(1);
        Assert.Equal(ProfileSource.Saved, current.Source);
        Assert.Equal(6, current.Profile.Seats.Length);
        Assert.Equal(1.4, current.Profile.PreviewSpeed);
        Assert.Equal(30, current.Profile.RetrySeconds);
        Assert.Equal(SpeechLanguage.InternationalEnglish, current.Profile.PreviewLanguage);
        Assert.Equal("tower-zh", current.Profile.Seats.Single(s => s.Position == ControllerPosition.Tower).ChineseVoiceId);
        Assert.Null(current.Profile.Seats.Single(s => s.Position == ControllerPosition.Ground).ChineseVoiceId);
        Assert.Empty((await Store.LoadAsync(2)).Profile.Seats);
    }

    [Fact]
    public async Task ExistingControllerVoiceStoreConfigIsReadOnlyUntilExplicitSave()
    {
        var path = Path.Combine(root, "voices.json");
        var voices = new ControllerVoiceAssignments();
        voices.SetSelection(new(ControllerPosition.Ground, "ground-zh", null));
        await ControllerVoiceStore.SaveAsync(path, voices);
        var before = await File.ReadAllBytesAsync(path);
        var imported = await Store.LoadAsync(1);
        Assert.Equal(ProfileSource.Legacy, imported.Source);
        Assert.False(File.Exists(PathFor()));
        Assert.Equal("ground-zh", Assert.Single(imported.Profile.Seats).ChineseVoiceId);
        Assert.Empty((await Store.LoadAsync(3)).Profile.Seats);
        await Store.SaveAsync(imported, imported.Profile);
        Assert.Equal(before, await File.ReadAllBytesAsync(path));
        Assert.Equal(ProfileSource.Saved, (await Store.LoadAsync(1)).Source);
    }

    [Theory]
    [InlineData("oversized")]
    [InlineData("unknownField")]
    [InlineData("duplicateProperty")]
    [InlineData("wrongSlot")]
    [InlineData("numericSeat")]
    [InlineData("missingSeat")]
    [InlineData("malformed")]
    [InlineData("future")]
    public async Task RejectsDamagedOrUnsupportedProfilesWithoutOverwriting(string fault)
    {
        var first = await Store.LoadAsync(1);
        await Store.SaveAsync(first, first.Profile with
        {
            Seats = [new(ControllerPosition.Tower, "en", null)]
        });
        var valid = await File.ReadAllTextAsync(PathFor());
        string damaged = fault switch
        {
            "oversized" => new string(' ', 32769),
            "unknownField" => valid.Replace("\"Slot\": 1", "\"Slot\": 1, \"ApiKey\": \"forbidden\""),
            "duplicateProperty" => valid.Replace("\"Slot\": 1", "\"Slot\": 1, \"Slot\": 1"),
            "wrongSlot" => valid.Replace("\"Slot\": 1", "\"Slot\": 2"),
            "numericSeat" => valid.Replace("\"Tower\"", "\"2\""),
            "missingSeat" => valid.Replace("\"Position\": \"Tower\",", ""),
            "future" => valid.Replace("\"Version\": 1", "\"Version\": 2"),
            _ => "{"
        };
        await File.WriteAllTextAsync(PathFor(), damaged);
        var rejected = await Store.LoadAsync(1);
        Assert.Equal(fault == "future" ? ProfileSource.Unsupported : ProfileSource.Damaged, rejected.Source);
        Assert.False(rejected.CanSave);
        Assert.Empty(rejected.Profile.Seats);
        await Assert.ThrowsAsync<InvalidDataException>(() => Store.SaveAsync(rejected, rejected.Profile));
        Assert.Equal(damaged, await File.ReadAllTextAsync(PathFor()));
    }

    [Fact]
    public async Task ValidBackupIsRetainedAfterRecoveryAndNeverDowngradesFutureVersion()
    {
        var original = await Store.LoadAsync(1);
        var v1 = await Store.SaveAsync(original, original.Profile with { RetrySeconds = 10 });
        var v2 = await Store.SaveAsync(v1, original.Profile with { RetrySeconds = 20 });
        await Store.SaveAsync(v2, original.Profile with { RetrySeconds = 30 });
        var backup = await File.ReadAllBytesAsync(PathFor() + ".bak");
        await File.WriteAllTextAsync(PathFor(), """{"Version":3}""");
        Assert.Equal(ProfileSource.Unsupported, (await Store.LoadAsync(1)).Source);
        await File.WriteAllTextAsync(PathFor(), "bad");
        var restored = await Store.LoadAsync(1);
        Assert.Equal(ProfileSource.Backup, restored.Source);
        Assert.Equal(20, restored.Profile.RetrySeconds);
        Assert.Equal("bad", await File.ReadAllTextAsync(PathFor()));
        await Store.SaveAsync(restored, restored.Profile);
        Assert.Equal(backup, await File.ReadAllBytesAsync(PathFor() + ".bak"));
        Assert.Equal(ProfileSource.Saved, (await Store.LoadAsync(1)).Source);
        File.Delete(PathFor());
        Assert.Equal(ProfileSource.Backup, (await Store.LoadAsync(1)).Source);
    }

    [Theory]
    [InlineData("slot")]
    [InlineData("version")]
    [InlineData("duplicate")]
    [InlineData("seat")]
    [InlineData("secret")]
    [InlineData("infinite")]
    [InlineData("language")]
    [InlineData("range")]
    [InlineData("overflow")]
    [InlineData("retry")]
    public async Task InvalidWriteLeavesPreviousSelectionIntact(string input)
    {
        var initial = await Store.LoadAsync(1);
        var saved = await Store.SaveAsync(initial, initial.Profile);
        var previous = await File.ReadAllTextAsync(PathFor());
        var p = saved.Profile;
        UserProfile bad = input switch
        {
            "slot" => p with { Slot = 3 },
            "version" => p with { Version = 4 },
            "duplicate" => p with { Seats = [new(ControllerPosition.Tower, "a", null), new(ControllerPosition.Tower, "b", null)] },
            "seat" => p with { Seats = [new((ControllerPosition)555, "en", null)] },
            "secret" => p with { Seats = [new(ControllerPosition.Ground, "sk-not-a-voice", null)] },
            "infinite" => p with { PreviewSpeed = double.NaN },
            "language" => p with { PreviewLanguage = (SpeechLanguage)88 },
            "range" => p with { PreviewSpeed = 2.1 },
            "overflow" => p with { Seats = [new(ControllerPosition.Ground, null, new string('a', 129))] },
            _ => p with { RetrySeconds = 4 }
        };
        var fault = await Assert.ThrowsAsync<InvalidDataException>(() => Store.SaveAsync(saved, bad));
        Assert.DoesNotContain("sk-not-a-voice", fault.Message);
        Assert.Equal(previous, await File.ReadAllTextAsync(PathFor()));
        Assert.False(File.Exists(PathFor() + ".bak"));
    }

    [Fact]
    public async Task StaleOrCancelledWriteCannotOverrideNewSettings()
    {
        var old = await Store.LoadAsync(1);
        var updated = await Store.SaveAsync(old, old.Profile with { RetrySeconds = 44 });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Store.SaveAsync(old, old.Profile));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Store.SaveAsync(updated, old.Profile, new CancellationToken(true)));
        Assert.Equal(44, (await Store.LoadAsync(1)).Profile.RetrySeconds);
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(PathFor())!, "*.tmp"));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(4)]
    public async Task SlotCannotSelectAnArbitraryFile(int slot) =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Store.LoadAsync(slot));
}
