using System.Data.Common;

namespace IAM.TestSupport;

/// <summary>
/// A throwaway secret directory for a test host (DL-124): tests hand secrets to hosts the way a deployment does, as one file per secret,
/// so the hosts run their real secret path (and their source check) outside Development. Deleted on dispose.
/// </summary>
internal sealed class TestSecretFiles : IDisposable
{
    public TestSecretFiles()
    {
        Directory = Path.Combine(Path.GetTempPath(), "iam-test-secrets-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(Directory);
    }

    /// <summary>The absolute path to set as <c>Secrets:Directory</c>.</summary>
    public string Directory { get; }

    /// <summary>Writes <paramref name="value"/> as the secret <paramref name="key"/> (for example <c>Oidc:ClientSecret</c>).</summary>
    public TestSecretFiles Add(string key, string value)
    {
        File.WriteAllText(Path.Combine(Directory, key.Replace(":", "__", StringComparison.Ordinal)), value);
        return this;
    }

    /// <summary>Moves the password of <paramref name="connectionString"/> into <c>DatabasePasswords:&lt;schema&gt;</c>; returns the rest.</summary>
    public string Connection(string schema, string connectionString)
    {
        var builder = new DbConnectionStringBuilder { ConnectionString = connectionString };
        foreach (var keyword in new[] { "password", "pwd", "psw" })
        {
            if (builder.TryGetValue(keyword, out var password) && password is string text && text.Length > 0)
            {
                Add($"DatabasePasswords:{schema}", text);
                builder.Remove(keyword);
            }
        }

        return builder.ConnectionString;
    }

    public void Dispose()
    {
        try
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: a temp folder left behind holds only test values.
        }
    }
}
