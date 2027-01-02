using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using SensorMonitor.Persistence;

namespace SensorMonitor.Web.Auth;

public sealed class JwtTokenService
{
    public const string SchemeName = "ForgeGuardJwt";
    private readonly byte[] _secretBytes;
    private readonly TimeSpan _lifetime = TimeSpan.FromHours(8);

    public JwtTokenService(string? secret = null)
    {
        string raw = secret
            ?? Environment.GetEnvironmentVariable("JWT_SECRET")
            ?? "forgeguard-local-dev-jwt-secret-key-2026-minimum-32-bytes";
        _secretBytes = Encoding.UTF8.GetBytes(raw);
    }

    public string IssueToken(AppUserRecord user)
    {
        ArgumentNullException.ThrowIfNull(user);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long exp = DateTimeOffset.UtcNow.Add(_lifetime).ToUnixTimeSeconds();

        string header = Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(new { alg = "HS256", typ = "JWT" }));
        string payload = Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(new
        {
            sub = user.UserId.ToString(),
            email = user.Username,
            name = user.DisplayName,
            role = user.Role,
            iat = now,
            exp
        }));

        string signingInput = $"{header}.{payload}";
        string sig = Base64UrlEncode(Sign(signingInput));
        return $"{signingInput}.{sig}";
    }

    public ClaimsPrincipal? ValidateToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
            return null;

        string[] parts = token.Split('.');
        if (parts.Length != 3)
            return null;

        string signingInput = $"{parts[0]}.{parts[1]}";
        byte[] expectedSig = Sign(signingInput);
        byte[] actualSig;
        try
        {
            actualSig = Base64UrlDecode(parts[2]);
        }
        catch (FormatException)
        {
            return null;
        }

        if (actualSig.Length != expectedSig.Length ||
            !CryptographicOperations.FixedTimeEquals(expectedSig, actualSig))
        {
            return null;
        }

        try
        {
            byte[] payloadBytes = Base64UrlDecode(parts[1]);
            using var doc = JsonDocument.Parse(payloadBytes);
            var root = doc.RootElement;

            if (!root.TryGetProperty("exp", out var expEl) || expEl.GetInt64() < DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                return null;

            string sub = root.GetProperty("sub").GetString() ?? "";
            string email = root.GetProperty("email").GetString() ?? "";
            string name = root.GetProperty("name").GetString() ?? "";
            string role = root.GetProperty("role").GetString() ?? "";

            var claims = new[]
            {
                new Claim(ClaimTypes.NameIdentifier, sub),
                new Claim(ClaimTypes.Email, email),
                new Claim(ClaimTypes.Name, name),
                new Claim(ClaimTypes.Role, role),
            };
            var identity = new ClaimsIdentity(claims, SchemeName);
            return new ClaimsPrincipal(identity);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private byte[] Sign(string input)
    {
        using var hmac = new HMACSHA256(_secretBytes);
        return hmac.ComputeHash(Encoding.UTF8.GetBytes(input));
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Base64UrlDecode(string input)
    {
        string padded = input.Replace('-', '+').Replace('_', '/');
        int mod = padded.Length % 4;
        if (mod == 2) padded += "==";
        else if (mod == 3) padded += "=";
        return Convert.FromBase64String(padded);
    }
}

public sealed class BearerJwtAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    private readonly JwtTokenService _tokens;

    public BearerJwtAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        JwtTokenService tokens)
        : base(options, logger, encoder)
    {
        _tokens = tokens;
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? token = null;

        string? authHeader = Request.Headers.Authorization;
        if (!string.IsNullOrWhiteSpace(authHeader) &&
            authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            token = authHeader["Bearer ".Length..].Trim();
        }
        else if (Request.Path.StartsWithSegments("/hubs", StringComparison.OrdinalIgnoreCase) &&
                 Request.Query.TryGetValue("access_token", out var accessToken))
        {
            token = accessToken.ToString().Trim();
        }

        if (string.IsNullOrWhiteSpace(token))
            return Task.FromResult(AuthenticateResult.NoResult());

        var principal = _tokens.ValidateToken(token);
        if (principal is null)
            return Task.FromResult(AuthenticateResult.Fail("Invalid or expired token."));

        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
    }
}
