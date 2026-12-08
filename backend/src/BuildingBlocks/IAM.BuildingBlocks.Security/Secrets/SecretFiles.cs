using System.Text;
using Microsoft.Extensions.Configuration;

namespace IAM.BuildingBlocks.Security.Secrets;

/// <summary>
/// Reads a host's secret files (DL-124): one file per secret in one directory, mounted read-only by the platform (compose or Kubernetes
/// secrets, or a vault agent that writes files). Every file is checked before any is used: only secret names (<see cref="SecretNames"/>),
/// at most <see cref="MaxFiles"/> files of 1 to <see cref="MaxFileBytes"/> bytes, UTF-8 text with no control characters other than one
/// trailing line break. Anything else stops the host, naming the file but never its content. Read once at startup: rotating a secret
/// means changing the file and restarting the host.
/// </summary>
public sealed class SecretFiles : IConfigurationSource
{
    /// <summary>The most files a secret directory may hold.</summary>
    public const int MaxFiles = 100;

    /// <summary>The largest secret file, in bytes.</summary>
    public const int MaxFileBytes = 8 * 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly IReadOnlyDictionary<string, string> _values;

    private SecretFiles(IReadOnlyDictionary<string, string> values) => _values = values;

    /// <summary>The settings read, by name (never logged).</summary>
    public IReadOnlyCollection<string> Keys => [.. _values.Keys];

    /// <summary>Reads and checks every file in <paramref name="directory"/>; names starting with <c>.</c> (platform bookkeeping) are skipped.</summary>
    public static SecretFiles Read(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!Path.IsPathFullyQualified(directory))
        {
            throw new InvalidOperationException($"{SecretSettings.DirectoryKey} must be an absolute path.");
        }

        if (!Directory.Exists(directory))
        {
            throw new InvalidOperationException($"{SecretSettings.DirectoryKey} names a directory that does not exist.");
        }

        var files = new DirectoryInfo(directory).EnumerateFiles().Where(f => !f.Name.StartsWith('.')).ToList();
        if (files.Count > MaxFiles)
        {
            throw new InvalidOperationException($"The secret directory holds more than {MaxFiles} files.");
        }

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var key = SecretNames.KeyForFile(file.Name)
                ?? throw new InvalidOperationException($"The secret file '{Safe(file.Name)}' is not a known secret; only secret files belong in the secret directory.");
            if (file.Length is < 1 or > MaxFileBytes)
            {
                throw new InvalidOperationException($"The secret file '{file.Name}' must hold 1 to {MaxFileBytes} bytes.");
            }

            string text;
            try
            {
                text = StrictUtf8.GetString(File.ReadAllBytes(file.FullName));
            }
            catch (DecoderFallbackException)
            {
                throw new InvalidOperationException($"The secret file '{file.Name}' is not UTF-8 text.");
            }

            var value = text.EndsWith("\r\n", StringComparison.Ordinal) ? text[..^2] : text.EndsWith('\n') ? text[..^1] : text;
            if (value.Length == 0 || value.Any(char.IsControl))
            {
                throw new InvalidOperationException($"The secret file '{file.Name}' must hold one line of text with no control characters.");
            }

            if (!values.TryAdd(key, value))
            {
                throw new InvalidOperationException($"The secret '{file.Name}' is given twice (file names differ only in case).");
            }
        }

        return new SecretFiles(values);
    }

    public IConfigurationProvider Build(IConfigurationBuilder builder) => new Provider(_values);

    // A file name is not secret, but it is outside data: keep it short and printable in a message.
    private static string Safe(string name) => new([.. name.Take(80).Select(c => char.IsControl(c) ? '?' : c)]);

    /// <summary>Holds the secret files' values; its type is how <see cref="SecretSourceGuard"/> knows a value came from them.</summary>
    internal sealed class Provider(IReadOnlyDictionary<string, string> values) : ConfigurationProvider
    {
        public override void Load() => Data = values.ToDictionary(v => v.Key, v => (string?)v.Value, StringComparer.OrdinalIgnoreCase);
    }
}
