using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Task.Desktop.Personal;

// Local UI lock. Kept outside tasks.db so restoring a backup cannot change access.
internal sealed class PersonalPassword(PersonalDataPaths paths, TimeProvider clock)
{
    private sealed record Credential(byte[] Salt, byte[] Hash, int Failures = 0, DateTimeOffset? RetryAt = null);
    private readonly string _file = Path.Combine(paths.DirectoryPath, "password.json");

    internal bool Enabled => Read() is not null;

    private Credential? Read()
    {
        try
        {
            var value = JsonSerializer.Deserialize<Credential>(File.ReadAllBytes(_file));
            if (value is not { Salt.Length: 16, Hash.Length: 32, Failures: >= 0 and < 5 })
                throw new InvalidDataException();
            return value;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private void Save(Credential value)
    {
        Directory.CreateDirectory(paths.DirectoryPath);
        var temp = _file + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(value));
        File.Move(temp, _file, overwrite: true);
    }

    private static byte[] Hash(string password, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, 600_000, HashAlgorithmName.SHA256, 32);

    internal string? Verify(string password)
    {
        var value = Read() ?? throw new InvalidDataException();
        var now = clock.GetUtcNow();
        if (value.RetryAt is { } retry && retry > now)
            return $"Повторите попытку через {Math.Ceiling((retry - now).TotalSeconds)} с.";
        if (!CryptographicOperations.FixedTimeEquals(Hash(password, value.Salt), value.Hash))
        {
            var pause = value.Failures == 4;
            Save(value with { Failures = pause ? 0 : value.Failures + 1, RetryAt = pause ? now.AddSeconds(30) : null });
            return pause ? "Слишком много попыток. Повторите через 30 с." : "Неверный пароль.";
        }
        if (value.Failures != 0 || value.RetryAt != null)
            Save(value with { Failures = 0, RetryAt = null });
        return null;
    }

    internal string? Change(string? current, string? next, string? confirmation)
    {
        if (next != null)
        {
            var isPin = next.Length == 4 && next.All(char.IsAsciiDigit);
            if (!isPin && (string.IsNullOrWhiteSpace(next) || next.Length < 8))
                return "Введите 4 цифры или пароль от 8 символов.";
            if (next != confirmation) return "Пароли не совпадают.";
        }
        if (Enabled)
        {
            if (current == null) return "Введите текущий пароль.";
            if (Verify(current) is { } error) return error;
        }
        else if (current != null || next == null) throw new InvalidDataException();

        if (next == null) File.Delete(_file);
        else
        {
            var salt = RandomNumberGenerator.GetBytes(16);
            Save(new(salt, Hash(next, salt)));
        }
        return null;
    }
}
