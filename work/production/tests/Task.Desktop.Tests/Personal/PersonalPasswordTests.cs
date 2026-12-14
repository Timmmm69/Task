using System.IO;
using System.Text.Json;
using Task.Desktop.Personal;

namespace Task.Desktop.Tests.Personal;

public sealed class PersonalPasswordTests : IDisposable
{
    private readonly PersonalDataPaths _paths = new(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
    private readonly Clock _clock = new();
    private PersonalPassword Start() => new(_paths, _clock);

    [Fact]
    public void PasswordIsOptionalAndChangingOrRemovingRequiresTheCurrentPassword()
    {
        var password = Start();
        Assert.False(password.Enabled);
        Assert.NotNull(password.Change(null, "short", "short"));
        Assert.NotNull(password.Change(null, "123", "123"));
        Assert.NotNull(password.Change(null, "12a4", "12a4"));
        Assert.NotNull(password.Change(null, "first password", "other"));
        Assert.False(password.Enabled);
        Assert.Null(password.Change(null, "first password", "first password"));
        Assert.True(Start().Enabled);
        Assert.DoesNotContain("first password", File.ReadAllText(Path.Combine(_paths.DirectoryPath, "password.json")));
        Assert.NotNull(Start().Change(null, "replacement", "replacement"));
        Assert.NotNull(Start().Change("wrong", null, null));
        Assert.NotNull(Start().Change("wrong", "replacement", "replacement"));
        Assert.Null(Start().Change("first password", "replacement", "replacement"));
        Assert.NotNull(Start().Verify("first password"));
        Assert.Null(Start().Verify("replacement"));
        Assert.Null(Start().Change("replacement", null, null));
        Assert.False(Start().Enabled);
    }

    [Fact]
    public void AttemptsAreSharedAcrossRestartUnlockAndSettings()
    {
        Assert.Null(Start().Change(null, "0123", "0123"));
        for (var i = 0; i < 4; ++i) Assert.NotNull(Start().Verify("wrong"));
        Assert.NotNull(Start().Change("wrong", null, null));
        Assert.NotNull(Start().Verify("0123"));
        Assert.NotNull(Start().Change("0123", null, null));
        _clock.Now += TimeSpan.FromSeconds(30);
        Assert.Null(Start().Verify("0123"));
    }

    [Fact]
    public void CorruptCredentialsAreNotTreatedAsDisabled()
    {
        Directory.CreateDirectory(_paths.DirectoryPath);
        var path = Path.Combine(_paths.DirectoryPath, "password.json");
        File.WriteAllText(path, "{");
        Assert.Throws<JsonException>(() => Start().Enabled);
        File.WriteAllText(path, "{}");
        Assert.Throws<InvalidDataException>(() => Start().Enabled);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public void Dispose()
    {
        var root = Directory.GetParent(_paths.DirectoryPath)!.FullName;
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}
