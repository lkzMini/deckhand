#requires -Version 5.1
<#
.SYNOPSIS
    Tries the Deckhand API from the PC that runs the agent.

.DESCRIPTION
    Fetches the server certificate, shows its SHA-256 fingerprint, and asks you to
    confirm it matches the fingerprint in the Deckhand tray (or pass -Fingerprint).
    Only after the fingerprint is pinned does the script send the pairing code.
    The issued device token is kept in memory and never printed.

.PARAMETER Server
    Base URL of the agent. Defaults to https://127.0.0.1:47470.

.PARAMETER Code
    One-time pairing code from the tray. Prompted for when omitted.

.PARAMETER DeviceName
    Device name stored on the PC for this script's device token.

.PARAMETER Fingerprint
    Optional expected SHA-256 fingerprint (hex, colons/spaces allowed).
    When supplied, the script checks it automatically instead of prompting.

.EXAMPLE
    pwsh .\scripts\try-api.ps1
#>
[CmdletBinding()]
param(
    [string]$Server = 'https://127.0.0.1:47470',
    [string]$Code,
    [string]$DeviceName = "Deckhand CLI ($env:COMPUTERNAME)",
    [string]$Fingerprint
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$helperSource = @'
using System;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

public sealed class DeckhandPinnedHandler : HttpClientHandler
{
    private readonly string _expectedFingerprint;

    public DeckhandPinnedHandler(string expectedFingerprint)
    {
        _expectedFingerprint = expectedFingerprint;
        UseProxy = false;
        ServerCertificateCustomValidationCallback = Validate;
    }

    private bool Validate(
        HttpRequestMessage request,
        X509Certificate2 certificate,
        X509Chain chain,
        SslPolicyErrors errors)
    {
        if (certificate == null)
        {
            return false;
        }

        using (var sha = SHA256.Create())
        {
            var actual = BitConverter.ToString(sha.ComputeHash(certificate.RawData)).Replace("-", "");
            return string.Equals(actual, _expectedFingerprint, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static string GetServerFingerprint(string host, int port)
    {
        using (var client = new TcpClient())
        {
            client.Connect(host, port);
            using (var ssl = new SslStream(client.GetStream(), false, delegate { return true; }))
            {
                ssl.AuthenticateAsClient(host);
                var certificate = ssl.RemoteCertificate;
                if (certificate == null)
                {
                    throw new InvalidOperationException("The server did not present a certificate.");
                }

                using (var sha = SHA256.Create())
                {
                    return BitConverter.ToString(sha.ComputeHash(certificate.GetRawCertData())).Replace("-", "");
                }
            }
        }
    }
}
'@

if (-not ('DeckhandPinnedHandler' -as [type]))
{
    if ($PSVersionTable.PSEdition -eq 'Desktop')
    {
        # Windows PowerShell 5.1 does not reference System.Net.Http by default.
        Add-Type -TypeDefinition $helperSource -Language CSharp -ReferencedAssemblies 'System.Net.Http'
    }
    else
    {
        Add-Type -TypeDefinition $helperSource -Language CSharp
    }
}

function Format-Fingerprint([string]$hex)
{
    $parts = for ($i = 0; $i -lt $hex.Length; $i += 2) { $hex.Substring($i, 2) }
    return ($parts -join ':')
}

function ConvertTo-NormalizedFingerprint([string]$value)
{
    return (($value -replace '[\s:\-]', '').ToUpperInvariant())
}

function Invoke-DeckhandRequest
{
    param(
        [System.Net.Http.HttpClient]$Client,
        [string]$Method,
        [string]$Path,
        [string]$JsonBody,
        [string]$Token
    )

    $request = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::new($Method), $Path)
    try
    {
        if ($JsonBody)
        {
            $request.Content = [System.Net.Http.StringContent]::new(
                $JsonBody,
                [System.Text.Encoding]::UTF8,
                'application/json')
        }

        if ($Token)
        {
            $request.Headers.Authorization =
                [System.Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $Token)
        }

        $response = $Client.SendAsync($request).GetAwaiter().GetResult()
        try
        {
            $text = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            return [pscustomobject]@{
                StatusCode = [int]$response.StatusCode
                Body       = $text
                RetryAfter = $response.Headers.RetryAfter
            }
        }
        finally
        {
            $response.Dispose()
        }
    }
    finally
    {
        $request.Dispose()
    }
}

function Stop-WithApiError($Result)
{
    $message = $Result.Body
    try
    {
        $json = $Result.Body | ConvertFrom-Json
        if ($json.message)
        {
            $message = $json.message
        }
        elseif ($json.error)
        {
            $message = $json.error
        }
    }
    catch
    {
    }

    Write-Host "Request failed with HTTP $($Result.StatusCode): $message" -ForegroundColor Red
    if ($Result.RetryAfter -and $Result.RetryAfter.Delta)
    {
        Write-Host "Retry after $([int][Math]::Ceiling($Result.RetryAfter.Delta.TotalSeconds)) second(s)." -ForegroundColor Yellow
    }
    else
    {
        try
        {
            $json = $Result.Body | ConvertFrom-Json
            if ($null -ne $json.retryAfterSeconds)
            {
                Write-Host "Retry after $($json.retryAfterSeconds) second(s)." -ForegroundColor Yellow
            }
        }
        catch
        {
        }
    }

    exit 1
}

$client = $null
try
{
    $baseUri = [Uri]$Server
    if (-not $baseUri.IsAbsoluteUri -or $baseUri.Scheme -ne 'https')
    {
        throw "The -Server value must be an absolute https:// URL, for example https://127.0.0.1:47470."
    }

    $hostName = $baseUri.DnsSafeHost
    $port = $baseUri.Port
    $baseUrl = $baseUri.GetLeftPart([UriPartial]::Authority)

    Write-Host "Connecting to $baseUrl to read the server certificate..." -ForegroundColor Cyan
    $observedHex = [DeckhandPinnedHandler]::GetServerFingerprint($hostName, $port)
    $observedNormalized = ConvertTo-NormalizedFingerprint $observedHex

    if ($Fingerprint)
    {
        $expectedNormalized = ConvertTo-NormalizedFingerprint $Fingerprint
        if ($expectedNormalized -notmatch '^[0-9A-F]{64}$')
        {
            throw "The -Fingerprint value must contain exactly 64 hex characters (colons and spaces are allowed)."
        }

        if ($expectedNormalized -ne $observedNormalized)
        {
            Write-Host "FINGERPRINT MISMATCH - nothing was sent to the server." -ForegroundColor Red
            Write-Host "  Observed: $(Format-Fingerprint $observedNormalized)"
            Write-Host "  Expected: $(Format-Fingerprint $expectedNormalized)"
            exit 1
        }

        Write-Host "Certificate fingerprint matches the supplied -Fingerprint value." -ForegroundColor Green
    }
    else
    {
        Write-Host ""
        Write-Host "Server certificate SHA-256 fingerprint:" -ForegroundColor Cyan
        Write-Host "  $(Format-Fingerprint $observedHex)"
        Write-Host ""
        $answer = Read-Host "Does this match the fingerprint shown in the Deckhand tray on this PC? [y/N]"
        if ($answer -notmatch '^(y|yes)$')
        {
            Write-Host "Aborted before sending the pairing code." -ForegroundColor Yellow
            exit 1
        }
    }

    if (-not $Code)
    {
        $Code = Read-Host "Pairing code shown in the Deckhand tray"
    }

    if ([string]::IsNullOrWhiteSpace($Code))
    {
        throw "A pairing code is required."
    }

    $handler = [DeckhandPinnedHandler]::new($observedNormalized)
    $client = [System.Net.Http.HttpClient]::new($handler)
    $client.BaseAddress = [Uri]($baseUrl + '/')
    $client.Timeout = [TimeSpan]::FromSeconds(15)

    $pairBody = [ordered]@{
        code       = $Code
        deviceName = $DeviceName
    } | ConvertTo-Json -Compress

    Write-Host "Sending pairing request..." -ForegroundColor Cyan
    $pair = Invoke-DeckhandRequest -Client $client -Method 'POST' -Path 'api/pair' -JsonBody $pairBody
    if ($pair.StatusCode -ne 200)
    {
        Stop-WithApiError $pair
    }

    $pairJson = $pair.Body | ConvertFrom-Json
    if (-not $pairJson.token)
    {
        throw "The server returned HTTP 200 but no token."
    }

    Write-Host "Paired as '$($pairJson.deviceName)' (device id $($pairJson.deviceId))." -ForegroundColor Green
    Write-Host "Token received (not displayed; kept in memory only)." -ForegroundColor DarkGray

    Write-Host "Calling protected endpoint GET /api/status..." -ForegroundColor Cyan
    $status = Invoke-DeckhandRequest -Client $client -Method 'GET' -Path 'api/status' -Token $pairJson.token
    if ($status.StatusCode -ne 200)
    {
        Stop-WithApiError $status
    }

    Write-Host "GET /api/status -> HTTP 200" -ForegroundColor Green
    Write-Host ($status.Body | ConvertFrom-Json | ConvertTo-Json -Depth 5)
}
catch
{
    Write-Host "Error: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
finally
{
    if ($null -ne $client)
    {
        $client.Dispose()
    }
}
