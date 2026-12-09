using System.Text.Json;
using System.Text.Json.Nodes;

namespace IAM.Tools.LocalSeed;

/// <summary>
/// A host's user secrets file (<c>secrets.json</c>), read and written the way <c>dotnet user-secrets set</c> does: flat keys such as
/// <c>ConnectionStrings:identity</c>. Setting a key keeps every other key. Values are never printed (DL-127).
/// </summary>
internal sealed class UserSecretsFile
{
    private readonly string _path;
    private readonly JsonObject _values;

    private UserSecretsFile(string path, JsonObject values)
    {
        _path = path;
        _values = values;
    }

    public static UserSecretsFile Open(string path)
    {
        if (!File.Exists(path))
        {
            return new UserSecretsFile(path, []);
        }

        JsonNode? node;
        try
        {
            node = JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException)
        {
            // Never echo the file: it holds secrets.
            throw new InvalidOperationException($"A user secrets file isn't valid JSON ({Path.GetFileName(Path.GetDirectoryName(path))}). Fix or remove it, then run again.");
        }

        return new UserSecretsFile(path, node as JsonObject ?? throw new InvalidOperationException(
            $"A user secrets file isn't a JSON object ({Path.GetFileName(Path.GetDirectoryName(path))}). Fix or remove it, then run again."));
    }

    public string? Get(string key) => _values[key]?.GetValue<string>();

    public void Set(string key, string value) => _values[key] = value;

    /// <summary>Writes the file through a temporary file in the same folder, so a failed write never leaves half a file.</summary>
    public void Save()
    {
        var directory = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $"secrets.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, _values.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
