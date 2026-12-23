#requires -Version 5.1
<#
.SYNOPSIS
    Tries the Deckhand API from the PC that runs the agent.

.DESCRIPTION
    First use: fetches the server certificate, shows its SHA-256 fingerprint and
    asks you to confirm it matches the fingerprint in the Deckhand tray (or pass
    -Fingerprint). Only after the fingerprint is pinned does the script send the
    pairing code. The issued device token and pinned fingerprint are stored in
    Windows Credential Manager for the current Windows user and this server URL.
    The token is never printed.

    Later runs reuse the stored credential and verify the server still presents
    the pinned certificate before sending anything. If the fingerprint changed or
    the token is rejected with 401, the script refuses and asks you to re-pair.

.PARAMETER Action
    status (default), list, launch, close, force-close, obs, monitor, pc, updates or forget.
    obs, monitor, pc and updates only read the current state.
    launch, close and force-close take an app id as the second argument.

.PARAMETER AppId
    Allowlisted app id for launch, close or force-close (for example claude).

.PARAMETER Server
    Base URL of the agent. Defaults to https://127.0.0.1:47470.

.PARAMETER Pair
    Forces a fresh pairing flow even if a stored credential exists.

.PARAMETER Code
    One-time pairing code from the tray. Supplying it also forces a fresh pairing.

.PARAMETER DeviceName
    Device name stored on the PC for this script's device token.

.PARAMETER Fingerprint
    Optional expected SHA-256 fingerprint (hex, colons/spaces allowed) used
    during pairing instead of prompting, or to double-check a stored pin.

.EXAMPLE
    pwsh .\scripts\try-api.ps1

.EXAMPLE
    pwsh .\scripts\try-api.ps1 list

.EXAMPLE
    pwsh .\scripts\try-api.ps1 launch claude

.EXAMPLE
    pwsh .\scripts\try-api.ps1 -Pair -Code ABCD-EFGH
#>
[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [string]$Action = 'status',

    [Parameter(Position = 1)]
    [string]$AppId,

    [string]$Server = 'https://127.0.0.1:47470',
    [switch]$Pair,
    [string]$Code,
    [string]$DeviceName = "Deckhand CLI ($env:COMPUTERNAME)",
    [string]$Fingerprint
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$helperSource = @'
using System;
using System.ComponentModel;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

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

public static class DeckhandCredentialStore
{
    private const uint CredTypeGeneric = 1;
    private const uint CredPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public string Comment;
        public long LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string TargetAlias;
        public string UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, uint type, uint reservedFlag, out IntPtr credentialPtr);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, uint type, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredFree")]
    private static extern void CredFree(IntPtr buffer);

    public static void Save(string targetName, string secret)
    {
        if (string.IsNullOrEmpty(targetName))
        {
            throw new ArgumentException("A credential target name is required.", "targetName");
        }

        if (string.IsNullOrEmpty(secret))
        {
            throw new ArgumentException("Credential data is required.", "secret");
        }

        var blob = Encoding.UTF8.GetBytes(secret);
        var blobPointer = Marshal.AllocHGlobal(blob.Length);
        try
        {
            Marshal.Copy(blob, 0, blobPointer, blob.Length);
            var credential = new Credential();
            credential.Type = CredTypeGeneric;
            credential.TargetName = targetName;
            credential.Comment = "Deckhand device token and pinned certificate fingerprint";
            credential.CredentialBlobSize = (uint)blob.Length;
            credential.CredentialBlob = blobPointer;
            credential.Persist = CredPersistLocalMachine;

            if (!CredWrite(ref credential, 0))
            {
                throw new Win32Exception(
                    Marshal.GetLastWin32Error(),
                    "Windows Credential Manager could not save the Deckhand credential.");
            }
        }
        finally
        {
            Array.Clear(blob, 0, blob.Length);
            Marshal.FreeHGlobal(blobPointer);
        }
    }

    public static string Load(string targetName)
    {
        if (string.IsNullOrEmpty(targetName))
        {
            throw new ArgumentException("A credential target name is required.", "targetName");
        }

        IntPtr credentialPointer;
        if (!CredRead(targetName, CredTypeGeneric, 0, out credentialPointer))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == ErrorNotFound)
            {
                return null;
            }

            throw new Win32Exception(
                error,
                "Windows Credential Manager could not read the Deckhand credential.");
        }

        try
        {
            var credential = (Credential)Marshal.PtrToStructure(credentialPointer, typeof(Credential));
            if (credential.CredentialBlob == IntPtr.Zero || credential.CredentialBlobSize == 0)
            {
                return null;
            }

            var blob = new byte[credential.CredentialBlobSize];
            Marshal.Copy(credential.CredentialBlob, blob, 0, blob.Length);
            try
            {
                return Encoding.UTF8.GetString(blob);
            }
            finally
            {
                Array.Clear(blob, 0, blob.Length);
            }
        }
        finally
        {
            CredFree(credentialPointer);
        }
    }

    public static bool Delete(string targetName)
    {
        if (string.IsNullOrEmpty(targetName))
        {
            throw new ArgumentException("A credential target name is required.", "targetName");
        }

        if (CredDelete(targetName, CredTypeGeneric, 0))
        {
            return true;
        }

        var error = Marshal.GetLastWin32Error();
        if (error == ErrorNotFound)
        {
            return false;
        }

        throw new Win32Exception(
            error,
            "Windows Credential Manager could not delete the Deckhand credential.");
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

function Test-NormalizedFingerprint([string]$value)
{
    return ($value -match '^[0-9A-F]{64}$')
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
    $actionName = $Action.ToLowerInvariant()
    $validActions = @('status', 'list', 'launch', 'close', 'force-close', 'obs', 'monitor', 'pc', 'updates', 'forget')
    if ($validActions -notcontains $actionName)
    {
        throw "Unknown action '$Action'. Use status, list, launch, close, force-close, obs, monitor, pc, updates or forget."
    }

    $takesAppId = @('launch', 'close', 'force-close') -contains $actionName
    if ($takesAppId)
    {
        if ([string]::IsNullOrWhiteSpace($AppId))
        {
            throw "Action '$actionName' requires an app id, for example: .\scripts\try-api.ps1 $actionName claude"
        }

        if ($AppId -notmatch '^[a-z][a-z0-9-]{0,31}$')
        {
            throw "App id '$AppId' must be a lowercase slug (letters, digits, hyphens)."
        }
    }
    elseif (-not [string]::IsNullOrWhiteSpace($AppId))
    {
        throw "Action '$actionName' does not take an app id."
    }

    $baseUri = [Uri]$Server
    if (-not $baseUri.IsAbsoluteUri -or $baseUri.Scheme -ne 'https')
    {
        throw "The -Server value must be an absolute https:// URL, for example https://127.0.0.1:47470."
    }

    $hostName = $baseUri.DnsSafeHost
    $port = $baseUri.Port
    $baseUrl = $baseUri.GetLeftPart([UriPartial]::Authority)
    $credentialTarget = "Deckhand CLI|$baseUrl"

    if ($actionName -eq 'forget')
    {
        $removed = [DeckhandCredentialStore]::Delete($credentialTarget)
        if ($removed)
        {
            Write-Host "Removed stored credential for $baseUrl." -ForegroundColor Green
        }
        else
        {
            Write-Host "No stored credential for $baseUrl." -ForegroundColor Yellow
        }

        exit 0
    }

    $forcePairing = [bool]$Pair -or -not [string]::IsNullOrWhiteSpace($Code)
    $storedToken = $null
    $storedFingerprint = $null
    if (-not $forcePairing)
    {
        $storedJson = [DeckhandCredentialStore]::Load($credentialTarget)
        if ($storedJson)
        {
            try
            {
                $storedRecord = $storedJson | ConvertFrom-Json
            }
            catch
            {
                throw "The stored Deckhand credential is invalid. Run the script with -Pair to pair again."
            }

            $tokenProperty = $storedRecord.PSObject.Properties['token']
            $fingerprintProperty = $storedRecord.PSObject.Properties['fingerprint']
            if ($null -eq $tokenProperty -or $null -eq $fingerprintProperty)
            {
                throw "The stored Deckhand credential is invalid. Run the script with -Pair to pair again."
            }

            $storedTokenValue = [string]$tokenProperty.Value
            $storedFingerprintValue = [string]$fingerprintProperty.Value
            $storedFingerprintNormalized = ConvertTo-NormalizedFingerprint $storedFingerprintValue
            if ([string]::IsNullOrWhiteSpace($storedTokenValue) -or
                -not (Test-NormalizedFingerprint $storedFingerprintNormalized))
            {
                throw "The stored Deckhand credential is invalid. Run the script with -Pair to pair again."
            }

            $storedToken = $storedTokenValue
            $storedFingerprint = $storedFingerprintNormalized
        }
    }

    $needsPairing = $forcePairing -or ($null -eq $storedToken)
    $expectedFingerprintInput = $null
    if ($Fingerprint)
    {
        $expectedFingerprintInput = ConvertTo-NormalizedFingerprint $Fingerprint
        if (-not (Test-NormalizedFingerprint $expectedFingerprintInput))
        {
            throw "The -Fingerprint value must contain exactly 64 hex characters (colons and spaces are allowed)."
        }
    }

    Write-Host "Connecting to $baseUrl to read the server certificate..." -ForegroundColor Cyan
    $observedHex = [DeckhandPinnedHandler]::GetServerFingerprint($hostName, $port)
    $observedNormalized = ConvertTo-NormalizedFingerprint $observedHex

    $token = $null
    $pinnedFingerprint = $null

    if ($needsPairing)
    {
        if ($expectedFingerprintInput)
        {
            if ($expectedFingerprintInput -ne $observedNormalized)
            {
                Write-Host "FINGERPRINT MISMATCH - nothing was sent to the server." -ForegroundColor Red
                Write-Host "  Observed: $(Format-Fingerprint $observedNormalized)"
                Write-Host "  Expected: $(Format-Fingerprint $expectedFingerprintInput)"
                exit 1
            }

            Write-Host "Certificate fingerprint matches the supplied -Fingerprint value." -ForegroundColor Green
        }
        else
        {
            Write-Host ""
            Write-Host "Server certificate SHA-256 fingerprint:" -ForegroundColor Cyan
            Write-Host "  $(Format-Fingerprint $observedNormalized)"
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

        $client = [System.Net.Http.HttpClient]::new([DeckhandPinnedHandler]::new($observedNormalized))
        $client.BaseAddress = [Uri]($baseUrl + '/')
        $client.Timeout = [TimeSpan]::FromSeconds(15)

        $pairBody = [ordered]@{
            code       = $Code
            deviceName = $DeviceName
        } | ConvertTo-Json -Compress

        Write-Host "Sending pairing request..." -ForegroundColor Cyan
        $pairResult = Invoke-DeckhandRequest -Client $client -Method 'POST' -Path 'api/pair' -JsonBody $pairBody
        if ($pairResult.StatusCode -ne 200)
        {
            Stop-WithApiError $pairResult
        }

        $pairJson = $pairResult.Body | ConvertFrom-Json
        if (-not $pairJson.token)
        {
            throw "The server returned HTTP 200 but no token."
        }

        $token = [string]$pairJson.token
        $pinnedFingerprint = $observedNormalized
        $secret = [ordered]@{
            token       = $token
            fingerprint = $pinnedFingerprint
        } | ConvertTo-Json -Compress
        [DeckhandCredentialStore]::Save($credentialTarget, $secret)

        Write-Host "Paired as '$($pairJson.deviceName)' (device id $($pairJson.deviceId))." -ForegroundColor Green
        Write-Host "Token stored in Windows Credential Manager (not displayed)." -ForegroundColor DarkGray
    }
    else
    {
        if ($observedNormalized -ne $storedFingerprint)
        {
            Write-Host "FINGERPRINT MISMATCH - nothing was sent to the server." -ForegroundColor Red
            Write-Host "  Observed: $(Format-Fingerprint $observedNormalized)"
            Write-Host "  Stored:   $(Format-Fingerprint $storedFingerprint)"
            Write-Host "The certificate changed or this is not the expected server. If this is intentional, re-pair with -Pair." -ForegroundColor Red
            exit 1
        }

        if ($expectedFingerprintInput -and $expectedFingerprintInput -ne $observedNormalized)
        {
            Write-Host "FINGERPRINT MISMATCH - nothing was sent to the server." -ForegroundColor Red
            Write-Host "  Observed: $(Format-Fingerprint $observedNormalized)"
            Write-Host "  Expected: $(Format-Fingerprint $expectedFingerprintInput)"
            exit 1
        }

        $token = $storedToken
        $pinnedFingerprint = $storedFingerprint
        $client = [System.Net.Http.HttpClient]::new([DeckhandPinnedHandler]::new($pinnedFingerprint))
        $client.BaseAddress = [Uri]($baseUrl + '/')
        $client.Timeout = [TimeSpan]::FromSeconds(15)
        Write-Host "Using stored credential for $baseUrl (pinned fingerprint verified)." -ForegroundColor Green
    }

    switch ($actionName)
    {
        'status'
        {
            $method = 'GET'
            $path = 'api/status'
            $display = 'GET /api/status'
        }
        'list'
        {
            $method = 'GET'
            $path = 'api/apps'
            $display = 'GET /api/apps'
        }
        { @('obs', 'monitor', 'pc') -contains $_ }
        {
            $method = 'GET'
            $path = "api/$actionName"
            $display = "GET /api/$actionName"
        }
        'updates'
        {
            $method = 'GET'
            $path = 'api/winget'
            $display = 'GET /api/winget'
        }
        'launch'
        {
            $method = 'POST'
            $path = "api/apps/$AppId/launch"
            $display = "POST /api/apps/$AppId/launch"
        }
        'close'
        {
            $method = 'POST'
            $path = "api/apps/$AppId/close"
            $display = "POST /api/apps/$AppId/close"
        }
        'force-close'
        {
            $method = 'POST'
            $path = "api/apps/$AppId/force-close"
            $display = "POST /api/apps/$AppId/force-close"
        }
    }

    Write-Host "Calling protected endpoint $display..." -ForegroundColor Cyan
    $result = Invoke-DeckhandRequest -Client $client -Method $method -Path $path -Token $token
    if ($result.StatusCode -eq 401)
    {
        Write-Host "The stored device token was rejected (HTTP 401). It may have been revoked from the tray." -ForegroundColor Red
        Write-Host "Nothing was retried. Pair again with the -Pair switch (or -Code) to get a new token." -ForegroundColor Yellow
        exit 1
    }

    if ($result.StatusCode -ne 200)
    {
        Stop-WithApiError $result
    }

    Write-Host "$display -> HTTP 200" -ForegroundColor Green
    Write-Host ($result.Body | ConvertFrom-Json | ConvertTo-Json -Depth 5)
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
