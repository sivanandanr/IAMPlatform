using System.Text;
using Microsoft.Extensions.Configuration;

namespace IAM.BuildingBlocks.Security.SecretDelivery;

/// <summary>
/// Reads a host's secret files (DL-124): one file per secret in one directory, mounted read-only by the platform (compose or Kubernetes
/// secrets, or a vault agent that writes files). Every file is checked before any is used: only secret names (<see cref="SecretNames"/>),
/// at most <see cref="MaxFiles"/> files of 1 to <see cref="MaxFileBytes"/> bytes, UTF-8 text with no control characters other than one
/// trailing line break. Anything else stops the host, naming the file but never its content. Read once at startup: rotating a secret
/// means changing the file and restarting the host.
/// <list type="bullet">
/// <item>DL-124(k): a file may be a link only to a file inside the same directory (Kubernetes writes each secret as a link into its
/// <c>..data</c> folder); a link out of the directory, or one that leads nowhere, stops the host.</item>
/// <item>Each file is read through one open handle, never more than <see cref="MaxFileBytes"/> + 1 bytes, so its size can't change
/// between the check and the read.</item>
/// <item>The directory must be local: a network path stops the host. On Linux and macOS a file that its group or others can write stops it too.</item>
/// <item>Subfolders and names starting with <c>.</c> are platform bookkeeping and are skipped.</item>
/// </list>
/// </summary>
public sealed class SecretFiles : IConfigurationSource
{
    /// <summary>The most files a secret directory may hold.</summary>
    public const int MaxFiles = 100;

    /// <summary>The largest secret file, in bytes.</summary>
    public const int MaxFileBytes = 8 * 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly IReadOnlyDictionary<string, string> _values;

    private SecretFiles(IReadOnlyDictionary<string, string> values) => _values = values;

    /// <summary>The settings read, by name (never logged).</summary>
    public IReadOnlyCollection<string> Keys => [.. _values.Keys];

    /// <summary>Reads and checks every file in <paramref name="directory"/>; subfolders and names starting with <c>.</c> are skipped.</summary>
    public static SecretFiles Read(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        // Checked first: on Linux a Windows share path (\\server\share) isn't absolute, but it is a network path either way.
        if (IsNetworkPath(directory))
        {
            throw new InvalidOperationException($"{SecretSettings.DirectoryKey} must be a local directory, never a network share.");
        }

        if (!Path.IsPathFullyQualified(directory))
        {
            throw new InvalidOperationException($"{SecretSettings.DirectoryKey} must be an absolute path.");
        }

        if (!Directory.Exists(directory))
        {
            throw new InvalidOperationException($"{SecretSettings.DirectoryKey} names a directory that does not exist.");
        }

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var files = new DirectoryInfo(root).EnumerateFiles().Where(f => !f.Name.StartsWith('.')).ToList();
        if (files.Count > MaxFiles)
        {
            throw new InvalidOperationException($"The secret directory holds more than {MaxFiles} files.");
        }

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var name = Safe(file.Name);
            var key = SecretNames.KeyForFile(file.Name)
                ?? throw new InvalidOperationException($"The secret file '{name}' is not a known secret; only secret files belong in the secret directory.");
            var path = InsideOrThrow(root, file, name);
            RefuseWritableByOthers(path, name);

            string text;
            try
            {
                text = StrictUtf8.GetString(ReadBounded(path, name));
            }
            catch (DecoderFallbackException)
            {
                throw new InvalidOperationException($"The secret file '{name}' is not UTF-8 text.");
            }

            var value = text.EndsWith("\r\n", StringComparison.Ordinal) ? text[..^2] : text.EndsWith('\n') ? text[..^1] : text;
            if (value.Length == 0 || value.Any(char.IsControl))
            {
                throw new InvalidOperationException($"The secret file '{name}' must hold one line of text with no control characters.");
            }

            if (!values.TryAdd(key, value))
            {
                throw new InvalidOperationException($"The secret '{name}' is given twice (file names differ only in case).");
            }
        }

        return new SecretFiles(values);
    }

    public IConfigurationProvider Build(IConfigurationBuilder builder) => new Provider(_values);

    private static bool IsNetworkPath(string directory) =>
        directory.StartsWith(@"\\", StringComparison.Ordinal) || directory.StartsWith("//", StringComparison.Ordinal);

    // A link is followed only to a file inside the secret directory (Kubernetes: name -> ..data/name). What is read is what was checked.
    private static string InsideOrThrow(string root, FileInfo file, string name)
    {
        if (file.LinkTarget is null)
        {
            return file.FullName;
        }

        FileSystemInfo? target;
        try
        {
            target = file.ResolveLinkTarget(returnFinalTarget: true);
        }
        catch (IOException)
        {
            target = null;
        }

        if (target is not FileInfo { Exists: true })
        {
            throw new InvalidOperationException($"The secret file '{name}' is a link that leads to no file.");
        }

        var full = Path.GetFullPath(target.FullName);
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, PathComparison))
        {
            throw new InvalidOperationException($"The secret file '{name}' is a link out of the secret directory; only links inside it are followed.");
        }

        return full;
    }

    private static void RefuseWritableByOthers(string path, string name)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var mode = File.GetUnixFileMode(path);
        if ((mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0)
        {
            throw new InvalidOperationException($"The secret file '{name}' can be written by its group or by others; mount secrets read-only (for example mode 0400).");
        }
    }

    private static byte[] ReadBounded(string path, string name)
    {
        var buffer = new byte[MaxFileBytes + 1];
        var total = 0;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.SequentialScan))
        {
            int read;
            while (total < buffer.Length && (read = stream.Read(buffer, total, buffer.Length - total)) > 0)
            {
                total += read;
            }
        }

        if (total is < 1 or > MaxFileBytes)
        {
            throw new InvalidOperationException($"The secret file '{name}' must hold 1 to {MaxFileBytes} bytes.");
        }

        return buffer[..total];
    }

    // A file name is not secret, but it is outside data: keep it short and printable in a message.
    private static string Safe(string name) => new([.. name.Take(80).Select(c => char.IsControl(c) ? '?' : c)]);

    /// <summary>Holds the secret files' values; its type is how <see cref="SecretSourceGuard"/> knows a value came from them.</summary>
    internal sealed class Provider(IReadOnlyDictionary<string, string> values) : ConfigurationProvider
    {
        public override void Load() => Data = values.ToDictionary(v => v.Key, v => (string?)v.Value, StringComparer.OrdinalIgnoreCase);
    }
}
