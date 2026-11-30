using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace _2___Application._1_Services.Integrations.Vp6;

public sealed class Vp6TokenCoordinator(Vp6Transport transport, IOptions<Vp6Options> options, TimeProvider clock) : IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private Session? session;
    private DateTimeOffset retryAt;
    private Vp6Exception? lastFailure;
    private readonly Vp6Options settings = options.Value;
    // Session is immutable; all decisions and replacements occur under gate.
    private sealed record Session(string Access, string? Refresh, DateTimeOffset AccessExpires, DateTimeOffset? RefreshExpires);
    private sealed record TokenResponse(string? Access, string? Refresh, long? ExpiresIn);

    internal Task<string> GetAccessAsync(CancellationToken ct) => GetAsync(null, false, ct);
    internal Task<string> RecoverAsync(string rejectedAccess, CancellationToken ct) => GetAsync(rejectedAccess, false, ct);
    internal async Task RenewStartedSessionAsync(CancellationToken ct) => await GetAsync(null, true, ct);

    private async Task<string> GetAsync(string? rejected, bool onlyIfStarted, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (onlyIfStarted && session is null) return "";
            var now = clock.GetUtcNow();
            var current = session;
            if (rejected is not null && current?.Access == rejected)
            {
                // A rejected access cannot be used as fallback after a transient failure.
                session = current = current with { AccessExpires = now };
            }
            else if (rejected is not null && current is not null && current.AccessExpires > now)
                return current.Access;

            if (current is not null && current.AccessExpires > now.AddSeconds(settings.RenewalMarginSeconds))
                return current.Access;
            if (now < retryAt)
            {
                if (current?.AccessExpires > now) return current.Access;
                throw new Vp6Exception(lastFailure!.Error, lastFailure.StatusCode, lastFailure.TransportError);
            }

            try
            {
                settings.GetBaseUri();
                TokenResponse tokens;
                var refreshed = false;
                if (!string.IsNullOrWhiteSpace(current?.Refresh) &&
                    (current.RefreshExpires is null || current.RefreshExpires > now))
                {
                    try
                    {
                        tokens = await RequestTokensAsync("token/refresh/", current.Refresh, ct);
                        refreshed = true;
                    }
                    catch (Vp6Exception ex) when (ex.Error == Vp6Error.Authentication)
                    {
                        // Explicit rejection only; do not discard refresh on network/5xx errors.
                        session = current = current with { Refresh = null, RefreshExpires = null };
                        tokens = await RequestTokensAsync("login/", null, ct);
                    }
                }
                else tokens = await RequestTokensAsync("login/", null, ct);

                var receivedAt = clock.GetUtcNow();
                if (string.IsNullOrWhiteSpace(tokens.Access) || tokens.Access.Any(char.IsWhiteSpace) || tokens.Access.Any(char.IsControl))
                    throw new Vp6Exception(Vp6Error.InvalidResponse);
                var expires = ReadExpiration(tokens.Access);
                if (tokens.ExpiresIn is > 0)
                {
                    DateTimeOffset relative;
                    try { relative = receivedAt.AddSeconds(tokens.ExpiresIn.Value); }
                    catch (ArgumentOutOfRangeException) { throw new Vp6Exception(Vp6Error.InvalidResponse); }
                    expires = expires is null || relative < expires ? relative : expires;
                }
                if (expires is null || expires <= receivedAt) throw new Vp6Exception(Vp6Error.InvalidResponse);
                var refresh = string.IsNullOrWhiteSpace(tokens.Refresh) ? (refreshed ? current?.Refresh : null) : tokens.Refresh;
                session = new Session(tokens.Access, refresh, expires.Value, ReadExpiration(refresh));
                retryAt = default;
                lastFailure = null;
                return session.Access;
            }
            catch (Vp6Exception ex)
            {
                lastFailure = ex;
                retryAt = clock.GetUtcNow().AddSeconds(settings.FailureBackoffSeconds);
                if (current?.AccessExpires > clock.GetUtcNow()) return current.Access;
                throw;
            }
        }
        finally { gate.Release(); }
    }

    private async Task<TokenResponse> RequestTokensAsync(string path, string? refresh, CancellationToken ct)
    {
        if (refresh is null && (string.IsNullOrWhiteSpace(settings.Email) || string.IsNullOrWhiteSpace(settings.Password)))
            throw new Vp6Exception(Vp6Error.Configuration);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(settings.GetBaseUri(), path));
        var form = new MultipartFormDataContent();
        request.Content = form;
        if (refresh is not null) form.Add(new StringContent(refresh), "refresh");
        else
        {
            form.Add(new StringContent(settings.Email), "email");
            form.Add(new StringContent(settings.Password), "password");
        }
        using var response = await transport.SendAsync(request, ct);
        if (refresh is not null && response.StatusCode == HttpStatusCode.BadRequest)
        {
            // SimpleJWT-style machine codes, never arbitrary text matching or logging bodies.
            var error = await Vp6Transport.ReadAsync<JsonElement>(response, ct);
            if (error.ValueKind == JsonValueKind.Object && error.TryGetProperty("code", out var code) &&
                code.ValueKind == JsonValueKind.String && code.GetString() is "token_not_valid" or "invalid_token")
                throw new Vp6Exception(Vp6Error.Authentication, response.StatusCode);
        }
        Vp6Transport.EnsureSuccess(response);
        return await Vp6Transport.ReadAsync<TokenResponse>(response, ct);
    }

    // Scheduling hint only: this does NOT validate the JWT signature.
    private static DateTimeOffset? ReadExpiration(string? jwt)
    {
        if (string.IsNullOrWhiteSpace(jwt)) return null;
        try
        {
            var parts = jwt.Split('.');
            if (parts.Length != 3) return null;
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight((payload.Length + 3) / 4 * 4, '=');
            using var document = JsonDocument.Parse(Convert.FromBase64String(payload));
            return document.RootElement.TryGetProperty("exp", out var exp) && exp.TryGetInt64(out var seconds)
                ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or ArgumentException or InvalidOperationException)
        { return null; }
    }

    public void Dispose() => gate.Dispose();
}
