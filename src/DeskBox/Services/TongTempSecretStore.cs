using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeskBox.Platform;

namespace DeskBox.Services;

public sealed record TongTempCredentialsSnapshot(
    string ServerBaseUrl,
    string ApiKey,
    int RefreshIntervalSeconds)
{
    public bool HasServerUrl => !string.IsNullOrWhiteSpace(ServerBaseUrl);
    public bool HasApiKey => !string.IsNullOrWhiteSpace(ApiKey);
    public bool IsConfigured => HasServerUrl && HasApiKey;
}

internal sealed class TongTempSecretFilePayload
{
    public int Version { get; set; } = 1;
    public string EncryptedServerUrl { get; set; } = string.Empty;
    public string EncryptedApiKey { get; set; } = string.Empty;
    public int RefreshIntervalSeconds { get; set; } = TongTempSecretStore.DefaultRefreshIntervalSeconds;
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(TongTempSecretFilePayload))]
internal sealed partial class TongTempSecretStoreJsonContext : JsonSerializerContext;

/// <summary>
/// Per-Windows-user DPAPI (<c>CryptProtectData</c>) private vault for TONG-TEMP
/// stored in <c>%LOCALAPPDATA%\DeskBox\data\tong-temp-secrets.json</c>.
/// Both the private server URL and <c>X-Temp-Key</c> are encrypted at rest and
/// kept completely out of <c>settings.json</c>, backups, and diagnostics bundles.
/// </summary>
public sealed class TongTempSecretStore
{
    public const int DefaultRefreshIntervalSeconds = 30;
    public const int MinRefreshIntervalSeconds = 10;
    public const int MaxRefreshIntervalSeconds = 300;

    private static readonly Lazy<TongTempSecretStore> SharedInstance =
        new(() => new TongTempSecretStore());

    private readonly object _sync = new();
    private readonly string _filePath;
    private TongTempCredentialsSnapshot? _cached;

    public event Action? ConfigurationChanged;

    public TongTempSecretStore(string? rootDataDirectory = null)
    {
        string baseDir = string.IsNullOrWhiteSpace(rootDataDirectory)
            ? DeskBoxDataPathService.Current.DataDirectory
            : rootDataDirectory;
        Directory.CreateDirectory(baseDir);
        _filePath = Path.Combine(baseDir, "tong-temp-secrets.json");
    }

    public static TongTempSecretStore Shared => SharedInstance.Value;

    public string FilePath => _filePath;

    public TongTempCredentialsSnapshot GetSnapshot()
    {
        lock (_sync)
        {
            if (_cached is not null)
            {
                return _cached;
            }

            _cached = LoadNoLock();
            return _cached;
        }
    }

    public bool TrySave(
        string? serverUrl,
        string? apiKey,
        int refreshIntervalSeconds,
        out string? validationError)
    {
        validationError = null;
        string normalizedUrl = NormalizeBaseUrl(serverUrl);
        if (!string.IsNullOrWhiteSpace(serverUrl) && string.IsNullOrEmpty(normalizedUrl))
        {
            validationError = "Invalid server URL. Use an http:// or https:// address.";
            return false;
        }

        string trimmedKey = (apiKey ?? string.Empty).Trim();
        int clampedInterval = ClampRefreshInterval(refreshIntervalSeconds);

        string encryptedUrl = string.IsNullOrEmpty(normalizedUrl)
            ? string.Empty
            : DpapiSecretProtector.ProtectUtf8ToBase64(normalizedUrl);
        string encryptedKey = string.IsNullOrEmpty(trimmedKey)
            ? string.Empty
            : DpapiSecretProtector.ProtectUtf8ToBase64(trimmedKey);

        var payload = new TongTempSecretFilePayload
        {
            Version = 1,
            EncryptedServerUrl = encryptedUrl,
            EncryptedApiKey = encryptedKey,
            RefreshIntervalSeconds = clampedInterval
        };

        lock (_sync)
        {
            WritePayloadNoLock(payload);
            _cached = new TongTempCredentialsSnapshot(normalizedUrl, trimmedKey, clampedInterval);
        }

        ConfigurationChanged?.Invoke();
        return true;
    }

    public void Clear()
    {
        lock (_sync)
        {
            try
            {
                if (File.Exists(_filePath))
                {
                    File.Delete(_filePath);
                }
            }
            catch
            {
                // Best-effort cleanup.
            }

            _cached = new TongTempCredentialsSnapshot(
                string.Empty,
                string.Empty,
                DefaultRefreshIntervalSeconds);
        }

        ConfigurationChanged?.Invoke();
    }

    public static int ClampRefreshInterval(int seconds)
    {
        if (seconds <= 0)
        {
            return DefaultRefreshIntervalSeconds;
        }

        return Math.Clamp(seconds, MinRefreshIntervalSeconds, MaxRefreshIntervalSeconds);
    }

    public static string NormalizeBaseUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return string.Empty;
        }

        string trimmed = rawUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri))
        {
            return string.Empty;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        if (string.IsNullOrWhiteSpace(uri.Host))
        {
            return string.Empty;
        }

        string cleaned = trimmed.TrimEnd('/');
        const string deskSuffix = "/api/temp/desk";
        if (cleaned.EndsWith(deskSuffix, StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[..^deskSuffix.Length].TrimEnd('/');
        }

        return cleaned;
    }

    private TongTempCredentialsSnapshot LoadNoLock()
    {
        if (!File.Exists(_filePath))
        {
            return new TongTempCredentialsSnapshot(
                string.Empty,
                string.Empty,
                DefaultRefreshIntervalSeconds);
        }

        try
        {
            string json = File.ReadAllText(_filePath, Encoding.UTF8);
            var payload = JsonSerializer.Deserialize(
                json,
                TongTempSecretStoreJsonContext.Default.TongTempSecretFilePayload);
            if (payload is null)
            {
                return new TongTempCredentialsSnapshot(
                    string.Empty,
                    string.Empty,
                    DefaultRefreshIntervalSeconds);
            }

            string url = DpapiSecretProtector.UnprotectBase64ToUtf8(payload.EncryptedServerUrl);
            string key = DpapiSecretProtector.UnprotectBase64ToUtf8(payload.EncryptedApiKey);
            return new TongTempCredentialsSnapshot(
                NormalizeBaseUrl(url),
                key.Trim(),
                ClampRefreshInterval(payload.RefreshIntervalSeconds));
        }
        catch
        {
            return new TongTempCredentialsSnapshot(
                string.Empty,
                string.Empty,
                DefaultRefreshIntervalSeconds);
        }
    }

    private void WritePayloadNoLock(TongTempSecretFilePayload payload)
    {
        string? dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string json = JsonSerializer.Serialize(
            payload,
            TongTempSecretStoreJsonContext.Default.TongTempSecretFilePayload);
        string tempPath = _filePath + ".tmp";
        File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tempPath, _filePath, overwrite: true);
    }
}
