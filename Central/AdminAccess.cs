using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Fleet;

// Only reach the configured Cloudflare team. No discovery URL from the incoming JWT.
sealed class AdminAccess
{
    readonly string issuer, audience;
    readonly HashSet<string> emails;
    readonly HttpClient http;
    readonly SemaphoreSlim gate = new(1);
    SecurityKey[] keys = [];
    long refreshAt, retryAt, expiresAt;

    public string Host { get; }
    public static AdminAccess? Configure(string? publicHost)
    {
        string Read(string name) => Environment.GetEnvironmentVariable("ORBIT_" + name)?.Trim() ?? "";
        var host = Read("ADMIN_HOST");
        if (host.Length == 0 || publicHost == null) return null;
        var access = new AdminAccess(host, Read("ACCESS_TEAM"), Read("ACCESS_AUD"), Read("ADMIN_EMAILS"),
            new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(5), MaxResponseContentBufferSize = 128 * 1024 });
        if (access.Host == publicHost) throw new ArgumentException("Admin and room host must differ");
        return access;
    }

    internal AdminAccess(string host, string team, string aud, string allowed, HttpClient client)
    {
        Host = Endpoints.Public(host).Host;
        team = Endpoints.Public(team).Host;
        emails = allowed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!team.EndsWith(".cloudflareaccess.com", StringComparison.Ordinal) || team.Split('.').Length != 3 ||
            aud.Length != 64 || !aud.All(char.IsAsciiHexDigit) || emails.Count == 0 ||
            emails.Any(x => !x.Contains('@') || x.Contains('*') || x.Any(char.IsWhiteSpace)))
            throw new ArgumentException("Invalid Access team, application audience or administrator emails");
        issuer = "https://" + team;
        audience = aud;
        http = client;
    }

    async Task<SecurityKey[]> Keys(string kid, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            long now = Environment.TickCount64;
            if (now >= retryAt && (now >= refreshAt || !keys.Any(k => k.KeyId == kid)))
            {
                retryAt = now + 30000;
                try
                {
                    var json = await http.GetStringAsync(issuer + "/cdn-cgi/access/certs", ct);
                    var fresh = new JsonWebKeySet(json).GetSigningKeys().Where(k => k.KeyId != null).ToArray();
                    if (fresh.Length != 0)
                    {
                        keys = fresh;
                        refreshAt = now + 300000;
                        expiresAt = now + 900000;
                    }
                }
                catch (Exception e) when (e is HttpRequestException or OperationCanceledException or ArgumentException or System.Text.Json.JsonException)
                { Console.Error.WriteLine("Access public key refresh failed"); }
            }
            return now < expiresAt ? keys.Where(k => k.KeyId == kid).ToArray() : [];
        }
        finally { gate.Release(); }
    }

    public async Task<string?> Validate(string token, CancellationToken ct)
    {
        if (token.Length is 0 or > 16384) return null;
        try
        {
            var handler = new JsonWebTokenHandler { MapInboundClaims = false };
            if (!handler.CanReadToken(token)) return null;
            var jwt = handler.ReadJsonWebToken(token);
            if (jwt.Alg != SecurityAlgorithms.RsaSha256 || string.IsNullOrEmpty(jwt.Kid) || jwt.Issuer != issuer) return null;
            var signingKeys = await Keys(jwt.Kid, ct);
            if (signingKeys.Length == 0) return null;
            var result = await handler.ValidateTokenAsync(token, new TokenValidationParameters {
                RequireSignedTokens = true, ValidateIssuerSigningKey = true, IssuerSigningKeys = signingKeys,
                ValidAlgorithms = [SecurityAlgorithms.RsaSha256], ValidateIssuer = true, ValidIssuer = issuer,
                ValidateAudience = true, ValidAudience = audience, IgnoreTrailingSlashWhenValidatingAudience = false,
                ValidateLifetime = true, RequireExpirationTime = true, ClockSkew = TimeSpan.FromSeconds(30)
            });
            if (!result.IsValid) return null;
            var identity = result.ClaimsIdentity;
            var email = identity.FindFirst("email")?.Value;
            return identity.FindFirst("type")?.Value == "app" && email != null && emails.Contains(email) ? email : null;
        }
        catch (Exception e) when (e is ArgumentException or SecurityTokenException or FormatException or System.Text.Json.JsonException or InvalidOperationException or OperationCanceledException)
        { return null; }
    }
}
