using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeskBox.Services;

public sealed class TongTempDeskPayload
{
    [JsonPropertyName("banner")]
    public string Banner { get; set; } = string.Empty;

    [JsonPropertyName("tone")]
    public string Tone { get; set; } = "subtle";

    [JsonPropertyName("updated")]
    public string Updated { get; set; } = string.Empty;

    [JsonPropertyName("peak")]
    public string Peak { get; set; } = "--";

    [JsonPropertyName("summary")]
    public string Summary { get; set; } = string.Empty;

    [JsonPropertyName("hot")]
    public JsonElement HotRaw { get; set; }

    [JsonIgnore]
    public bool IsHot =>
        HotRaw.ValueKind == JsonValueKind.True ||
        (HotRaw.ValueKind == JsonValueKind.String &&
         string.Equals(HotRaw.GetString(), "true", StringComparison.OrdinalIgnoreCase));

    [JsonPropertyName("note")]
    public string Note { get; set; } = string.Empty;

    [JsonPropertyName("noteTone")]
    public string NoteTone { get; set; } = "secondary";

    [JsonPropertyName("acShow")]
    public JsonElement AcShowRaw { get; set; }

    [JsonIgnore]
    public bool ShowAc =>
        AcShowRaw.ValueKind == JsonValueKind.True ||
        (AcShowRaw.ValueKind == JsonValueKind.String &&
         string.Equals(AcShowRaw.GetString(), "true", StringComparison.OrdinalIgnoreCase));

    [JsonPropertyName("acName")]
    public string AcName { get; set; } = string.Empty;

    [JsonPropertyName("acState")]
    public string AcState { get; set; } = string.Empty;

    [JsonPropertyName("acStateTone")]
    public string AcStateTone { get; set; } = "muted";

    [JsonPropertyName("acLine")]
    public string AcLine { get; set; } = string.Empty;

    [JsonPropertyName("acLineTone")]
    public string AcLineTone { get; set; } = "secondary";

    [JsonPropertyName("acAutoText")]
    public string AcAutoText { get; set; } = string.Empty;

    [JsonPropertyName("acAutoDo")]
    public string AcAutoDo { get; set; } = "auto_on";

    [JsonPropertyName("rows")]
    public List<TongTempSensorRow> Rows { get; set; } = [];
}

public sealed class TongTempSensorRow
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("limit")]
    public string Limit { get; set; } = string.Empty;

    [JsonPropertyName("t")]
    public string Temperature { get; set; } = "--";

    [JsonPropertyName("tone")]
    public string Tone { get; set; } = "secondary";

    [JsonPropertyName("pct")]
    public double Percent { get; set; }

    [JsonPropertyName("bar")]
    public string BarTone { get; set; } = "accent";
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(TongTempDeskPayload))]
[JsonSerializable(typeof(TongTempSensorRow))]
[JsonSerializable(typeof(List<TongTempSensorRow>))]
internal sealed partial class TongTempApiJsonContext : JsonSerializerContext;

public enum TongTempFetchStatus
{
    Ok,
    NotConfigured,
    AuthRequired,
    Error
}

public sealed record TongTempFetchResult(
    TongTempFetchStatus Status,
    TongTempDeskPayload? Payload,
    string? ErrorMessage);

public static class TongTempClient
{
    private static readonly HttpClient SharedHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    public static Task<TongTempFetchResult> FetchDeskAsync(
        string baseUrl,
        string apiKey,
        CancellationToken cancellationToken = default)
    {
        string normalized = TongTempSecretStore.NormalizeBaseUrl(baseUrl);
        if (string.IsNullOrEmpty(normalized) || string.IsNullOrWhiteSpace(apiKey))
        {
            return Task.FromResult(new TongTempFetchResult(TongTempFetchStatus.NotConfigured, null, null));
        }

        string url = $"{normalized}/api/temp/desk";
        return SendAsync(HttpMethod.Get, url, apiKey.Trim(), cancellationToken);
    }

    public static Task<TongTempFetchResult> SendAcCommandAsync(
        string baseUrl,
        string apiKey,
        string action,
        CancellationToken cancellationToken = default)
    {
        string normalized = TongTempSecretStore.NormalizeBaseUrl(baseUrl);
        if (string.IsNullOrEmpty(normalized) || string.IsNullOrWhiteSpace(apiKey))
        {
            return Task.FromResult(new TongTempFetchResult(TongTempFetchStatus.NotConfigured, null, null));
        }

        string safeAction = Uri.EscapeDataString((action ?? string.Empty).Trim());
        string url = $"{normalized}/api/temp/desk/ac?do={safeAction}";
        return SendAsync(HttpMethod.Post, url, apiKey.Trim(), cancellationToken);
    }

    private static async Task<TongTempFetchResult> SendAsync(
        HttpMethod method,
        string url,
        string apiKey,
        CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(method, url);
            request.Headers.TryAddWithoutValidation("X-Temp-Key", apiKey);
            request.Headers.TryAddWithoutValidation("Accept", "application/json");

            using HttpResponseMessage response = await SharedHttpClient
                .SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken)
                .ConfigureAwait(false);

            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return new TongTempFetchResult(
                    TongTempFetchStatus.AuthRequired,
                    null,
                    $"HTTP {(int)response.StatusCode}");
            }

            if (!response.IsSuccessStatusCode)
            {
                return new TongTempFetchResult(
                    TongTempFetchStatus.Error,
                    null,
                    $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
            }

            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            TongTempDeskPayload? payload = JsonSerializer.Deserialize(
                body,
                TongTempApiJsonContext.Default.TongTempDeskPayload);
            if (payload is null)
            {
                return new TongTempFetchResult(
                    TongTempFetchStatus.Error,
                    null,
                    "Empty JSON response");
            }

            return new TongTempFetchResult(TongTempFetchStatus.Ok, payload, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new TongTempFetchResult(TongTempFetchStatus.Error, null, ex.Message);
        }
    }
}
