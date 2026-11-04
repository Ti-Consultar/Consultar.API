using System.Net;
using System.Text.Json;

namespace _2___Application._1_Services.Integrations.Vp6;

public sealed class Vp6Transport(IHttpClientFactory factory)
{
    internal const string ClientName = "VP6";

    internal async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            using var client = factory.CreateClient(ClientName);
            // Buffer under HttpClient.Timeout, including response body reads.
            return await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new Vp6Exception(Vp6Error.Timeout); }
        catch (HttpRequestException ex)
        {
            // Preserve only the framework's safe category, never the exception text or inner exception.
            throw new Vp6Exception(Vp6Error.Unavailable, transportError: ex.HttpRequestError);
        }
    }

    internal static void EnsureSuccess(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        throw new Vp6Exception(response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => Vp6Error.Authentication,
            HttpStatusCode.Forbidden => Vp6Error.Authorization,
            HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout => Vp6Error.Timeout,
            HttpStatusCode.TooManyRequests => Vp6Error.Unavailable,
            >= HttpStatusCode.InternalServerError => Vp6Error.Unavailable,
            >= HttpStatusCode.MultipleChoices and < HttpStatusCode.BadRequest => Vp6Error.InvalidResponse,
            _ => Vp6Error.RequestRejected
        }, response.StatusCode);
    }

    internal static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return await JsonSerializer.DeserializeAsync<T>(stream, Vp6Json.Options, cancellationToken)
                ?? throw new Vp6Exception(Vp6Error.InvalidResponse);
        }
        catch (JsonException) { throw new Vp6Exception(Vp6Error.InvalidResponse); }
    }
}
