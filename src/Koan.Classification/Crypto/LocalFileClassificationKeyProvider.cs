using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Koan.Classification.Crypto;

/// <summary>
/// The local-first key floor: keys persist in a file under the application's own <c>.koan</c> directory, so
/// classified data written today is still readable after a restart.
///
/// <para>This exists because the alternative is worse. An in-memory key regenerates every process, which turns
/// the ordinary development loop — run, stop, run again — into permanent loss of everything written before the
/// restart. A capability that corrupts its own data on restart is not a usable default.</para>
///
/// <para>Local custody is not production custody. The key sits beside the data it protects, is never rotated on
/// a schedule, and inherits only the filesystem's protection. Koan says so loudly at startup and refuses it in
/// Production unless the application explicitly opts in; a real deployment supplies its own
/// <see cref="IClassificationKeyProvider"/> over whatever key service it already trusts.</para>
/// </summary>
public sealed class LocalFileClassificationKeyProvider : IClassificationKeyProvider, IDisposable
{
    /// <summary>Default keyring location, relative to the process working directory.</summary>
    public const string DefaultRelativePath = ".koan/keys/classification.json";

    private readonly string _path;
    private readonly object _gate = new();
    private readonly Dictionary<string, byte[]> _byKeyId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _activeByScope = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _keyScopes = new(StringComparer.Ordinal);
    private bool _loaded;
    private int _disposed;

    public LocalFileClassificationKeyProvider() : this(DefaultRelativePath) { }

    public LocalFileClassificationKeyProvider(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
    }

    /// <summary>Absolute keyring path, so startup reporting can name the custody rather than imply it.</summary>
    public string KeyringPath => _path;

    public ClassificationDataKey GetActiveKey(string scope)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);

        lock (_gate)
        {
            Load();
            if (_activeByScope.TryGetValue(scope, out var keyId) && _byKeyId.TryGetValue(keyId, out var existing))
                return new ClassificationDataKey(keyId, existing);

            var material = RandomNumberGenerator.GetBytes(AesGcmFieldCipher.KeySize);
            var created = Guid.NewGuid().ToString("N");
            _byKeyId[created] = material;
            _activeByScope[scope] = created;
            _keyScopes[created] = scope;
            Save();
            return new ClassificationDataKey(created, material);
        }
    }

    public ClassificationDataKey GetForDecrypt(string keyId, string scope)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);

        lock (_gate)
        {
            Load();
            // Every key ever issued is retained, bound to its owning scope. Both an unknown key id and a key
            // owned by a different scope fail closed with the same exception (no cross-tenant key oracle).
            if (_keyScopes.TryGetValue(keyId, out var ownerScope)
                && string.Equals(ownerScope, scope, StringComparison.Ordinal)
                && _byKeyId.TryGetValue(keyId, out var material))
                return new ClassificationDataKey(keyId, material);
        }

        throw new ClassificationKeyUnavailableException(keyId);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        lock (_gate)
        {
            foreach (var material in _byKeyId.Values) CryptographicOperations.ZeroMemory(material);
            _byKeyId.Clear();
            _activeByScope.Clear();
            _keyScopes.Clear();
        }
    }

    private void Load()
    {
        if (_loaded) return;
        if (!File.Exists(_path))
        {
            _loaded = true;
            return;
        }

        // A failed load stays failed: _loaded flips only after the whole file is accepted, so a retry reads the
        // same file and fails the same way instead of minting a key and overwriting the keyring.
        try
        {
            LoadFile();
            _loaded = true;
        }
        catch
        {
            foreach (var material in _byKeyId.Values) CryptographicOperations.ZeroMemory(material);
            _byKeyId.Clear();
            _activeByScope.Clear();
            _keyScopes.Clear();
            throw;
        }
    }

    private void LoadFile()
    {
        Keyring? keyring;
        try
        {
            keyring = JsonSerializer.Deserialize(File.ReadAllText(_path), KeyringContext.Default.Keyring);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            throw Unreadable(ex);
        }

        // A literal `null` document parses to nothing; treating it as empty would re-key over an existing file.
        if (keyring is null) throw Unreadable(null);

        foreach (var (keyId, encoded) in keyring.Keys ?? new Dictionary<string, string>())
        {
            byte[] material;
            try
            {
                material = Convert.FromBase64String(encoded);
            }
            catch (FormatException ex)
            {
                throw Unreadable(ex);
            }

            if (material.Length != AesGcmFieldCipher.KeySize)
                throw new InvalidOperationException(
                    $"Keyring entry '{keyId}' in '{_path}' is {material.Length} bytes; AES-256 requires {AesGcmFieldCipher.KeySize}. " +
                    "Restore the keyring from backup, or delete the file deliberately to re-key " +
                    "(deleting it discards custody of everything already encrypted under those keys).");
            _byKeyId[keyId] = material;
        }

        foreach (var (scope, keyId) in keyring.Active ?? new Dictionary<string, string>())
            _activeByScope[scope] = keyId;

        if (keyring.KeyScopes is not null)
        {
            foreach (var (keyId, scope) in keyring.KeyScopes)
                _keyScopes[keyId] = scope;
        }
        else
        {
            foreach (var (scope, keyId) in _activeByScope)
                _keyScopes[keyId] = scope;
        }
    }

    private InvalidOperationException Unreadable(Exception? inner) => new(
        $"Koan Classification could not read its keyring at '{_path}'. Restore the file from backup, or delete it " +
        "deliberately to re-key (deleting it discards custody of everything already encrypted under those keys).", inner);

    private void Save()
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var keyring = new Keyring
        {
            Keys = _byKeyId.ToDictionary(static pair => pair.Key, static pair => Convert.ToBase64String(pair.Value), StringComparer.Ordinal),
            Active = new Dictionary<string, string>(_activeByScope, StringComparer.Ordinal),
            KeyScopes = new Dictionary<string, string>(_keyScopes, StringComparer.Ordinal)
        };

        // Write through a temporary file so an interrupted write cannot truncate custody of live data.
        // Its own name each time: two hosts over one keyring never collide on the temporary file, and the owner-only
        // create mode always applies to a fresh file. NTFS inherits the directory ACL, and setting a Unix mode throws there.
        var temporary = $"{_path}.{Guid.NewGuid():N}.tmp";
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var stream = new FileStream(temporary, options))
        using (var writer = new StreamWriter(stream))
        {
            writer.Write(JsonSerializer.Serialize(keyring, KeyringContext.Default.Keyring));
        }

        File.Move(temporary, _path, overwrite: true);
    }

}

/// <summary>On-disk shape of the local keyring. Key material is base64; nothing else is stored.</summary>
internal sealed class Keyring
{
    [JsonPropertyName("keys")] public Dictionary<string, string>? Keys { get; set; }
    [JsonPropertyName("active")] public Dictionary<string, string>? Active { get; set; }
    [JsonPropertyName("keyScopes")] public Dictionary<string, string>? KeyScopes { get; set; }
}

// Top-level by necessity: the JSON source generator cannot emit a context nested in another type.
[JsonSerializable(typeof(Keyring))]
[JsonSourceGenerationOptions(WriteIndented = true)]
internal sealed partial class KeyringContext : JsonSerializerContext;
