#requires -Version 5.1
<#
.SYNOPSIS
    Installs or removes the optional Deckhand sensor service. Run it as administrator.

.DESCRIPTION
    The service reads CPU, motherboard and drive temperatures, which Windows only gives to
    administrators. It runs as LocalSystem, accepts no input, and publishes the readings on a local
    pipe that only one user can open. Deckhand works without it, only without those temperatures.

    Publish it first from a normal (not elevated) PowerShell in the repository root:

        dotnet publish src\Deckhand.SensorService -c Release -o artifacts\sensor-service

    The files are copied to "Program Files\Deckhand\SensorService", where normal users cannot change
    them. The script does not install the PawnIO driver that the readings need; it only checks for it.

.PARAMETER Uninstall
    Stops and removes the service and its files.

.PARAMETER UserName
    User allowed to read the sensors, as DOMAIN\name. Defaults to the user running this script. Set it
    if you elevate with a different administrator account.

.PARAMETER SourceDirectory
    Folder with the published service.
#>
[CmdletBinding()]
param(
    [switch]$Uninstall,
    [string]$UserName,
    [string]$SourceDirectory = (Join-Path $PSScriptRoot '..\artifacts\sensor-service')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$serviceName = 'DeckhandSensors'
$executableName = 'Deckhand.SensorService.exe'
$target = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'Deckhand\SensorService'

function Remove-ExistingService
{
    $service = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
    if ($null -ne $service)
    {
        if ($service.Status -ne 'Stopped')
        {
            Stop-Service -Name $serviceName
            $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(20))
        }

        & "$env:SystemRoot\System32\sc.exe" delete $serviceName | Out-Null
        if ($LASTEXITCODE -ne 0)
        {
            throw "Windows could not remove the existing service (error $LASTEXITCODE)."
        }

        Write-Host "Removed the existing service."
    }

    if (Test-Path -LiteralPath $target)
    {
        Remove-Item -LiteralPath $target -Recurse -Force
    }
}

function Assert-ProtectedFolder([string]$Path)
{
    # SYSTEM, Administrators, TrustedInstaller and CREATOR OWNER may write; nobody else.
    $trusted = @(
        'S-1-5-18',
        'S-1-5-32-544',
        'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464',
        'S-1-3-0')
    $write = [System.Security.AccessControl.FileSystemRights]'WriteData, AppendData, Delete, DeleteSubdirectoriesAndFiles, ChangePermissions, TakeOwnership'
    foreach ($item in @(Get-Item -LiteralPath $Path) + @(Get-ChildItem -LiteralPath $Path -Recurse -Force))
    {
        $rules = (Get-Acl -LiteralPath $item.FullName).GetAccessRules(
            $true, $true, [System.Security.Principal.SecurityIdentifier])
        foreach ($rule in $rules)
        {
            if ($rule.AccessControlType -eq 'Allow' -and
                ($rule.FileSystemRights -band $write) -and
                $trusted -notcontains $rule.IdentityReference.Value)
            {
                throw "'$($item.FullName)' can be changed by $($rule.IdentityReference.Value). The service was not installed."
            }
        }
    }
}

$identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object System.Security.Principal.WindowsPrincipal($identity)
if (-not $principal.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator))
{
    throw 'Run this script from an elevated PowerShell (Run as administrator).'
}

if ($Uninstall)
{
    Remove-ExistingService
    Write-Host 'The Deckhand sensor service is not installed any more.' -ForegroundColor Green
    return
}

$source = [System.IO.Path]::GetFullPath($SourceDirectory)
if (-not (Test-Path -LiteralPath (Join-Path $source $executableName)))
{
    throw "'$source' does not contain $executableName. Publish the service first; see the help of this script."
}

if ($UserName)
{
    $account = New-Object System.Security.Principal.NTAccount($UserName)
    $userSid = $account.Translate([System.Security.Principal.SecurityIdentifier]).Value
}
else
{
    $UserName = $identity.Name
    $userSid = $identity.User.Value
}

Remove-ExistingService
New-Item -ItemType Directory -Path $target -Force | Out-Null
Copy-Item -Path (Join-Path $source '*') -Destination $target -Recurse -Force
Assert-ProtectedFolder $target

$executable = Join-Path $target $executableName
New-Service -Name $serviceName `
    -BinaryPathName "`"$executable`" --user-sid $userSid" `
    -DisplayName 'Deckhand Sensors' `
    -Description 'Read-only hardware temperatures for the Deckhand agent.' `
    -StartupType Automatic | Out-Null
Start-Service -Name $serviceName

Write-Host "Installed and started. Only $UserName can read the sensors." -ForegroundColor Green
$driver = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO'
if (-not (Test-Path $driver) -and -not (Test-Path ($driver -replace 'SOFTWARE\\', 'SOFTWARE\WOW6432Node\')))
{
    Write-Host 'The PawnIO driver was not found. CPU temperatures need it: https://pawnio.eu' -ForegroundColor Yellow
}
