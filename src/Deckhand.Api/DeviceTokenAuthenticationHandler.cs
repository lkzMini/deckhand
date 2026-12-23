using System.Security.Claims;
using System.Text.Encodings.Web;
using Deckhand.Core.Devices;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Deckhand.Api;

/// <summary>
/// Authenticates requests carrying "Authorization: Bearer &lt;device token&gt;".
/// </summary>
public sealed class DeviceTokenAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string SchemeName = "DeviceToken";
    private const string BearerPrefix = "Bearer ";

    private readonly DeviceStore _devices;

    public DeviceTokenAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        DeviceStore devices)
        : base(options, logger, encoder)
    {
        _devices = devices;
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("Authorization", out var headerValues))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var header = headerValues.ToString();
        if (!header.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(AuthenticateResult.Fail("Missing bearer token."));
        }

        var token = header[BearerPrefix.Length..].Trim();
        if (token.Length == 0 || token.Any(char.IsWhiteSpace))
        {
            return Task.FromResult(AuthenticateResult.Fail("Malformed bearer token."));
        }

        var device = _devices.Authenticate(token);
        if (device is null)
        {
            return Task.FromResult(AuthenticateResult.Fail("Invalid bearer token."));
        }

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, device.Id),
            new Claim(ClaimTypes.Name, device.Name),
        };
        var identity = new ClaimsIdentity(claims, Scheme.Name);
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Bearer";
        await Response.WriteAsJsonAsync(
            new ErrorResponse("unauthorized", "A valid device token is required."),
            Context.RequestAborted);
    }
}
