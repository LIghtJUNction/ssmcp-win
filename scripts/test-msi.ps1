param (
    [Parameter(Mandatory=$true)] [string] $Msi,
    [Parameter(Mandatory=$true)] [string] $PreviousMsi,
    [Parameter(Mandatory=$true)] [string] $Payload,
    [Parameter(Mandatory=$true)] [guid] $ProductCode,
    [Parameter(Mandatory=$true)] [guid] $PreviousProductCode,
    [Parameter(Mandatory=$true)] [string] $PeerMsi,
    [Parameter(Mandatory=$true)] [guid] $PeerProductCode,
    [Parameter(Mandatory=$true)] [ValidateSet('full','light')] [string] $Flavor
)
$ErrorActionPreference = 'Stop'
$Msi = (Resolve-Path $Msi).Path
$PreviousMsi = (Resolve-Path $PreviousMsi).Path
$Payload = (Resolve-Path $Payload).Path
$PeerMsi = (Resolve-Path $PeerMsi).Path
$install = Join-Path $env:LOCALAPPDATA 'SSMCP Desktop'
$shortcutPath = Join-Path ([Environment]::GetFolderPath('Programs')) 'SSMCP.lnk'
$stateDir = Join-Path $env:LOCALAPPDATA 'ssmcp'
$configDir = Join-Path $env:USERPROFILE '.config\ssmcp'
$stateSentinel = Join-Path $stateDir 'msi-ci-state.txt'
$configSentinel = Join-Path $configDir 'msi-ci-config.txt'
$pluginDir = Join-Path $configDir 'config.d'
$pluginSentinel = Join-Path $pluginDir 'plugin-upgrade-fixture.toml.disabled'

function Invoke-Installer([string] $Action, [string] $Path, [string] $Stage, [int[]] $Allowed = @(0)) {
    $log = Join-Path $env:RUNNER_TEMP "ssmcp-msi-$Stage.log"
    $arguments = '{0} "{1}" /qn /norestart /l*v "{2}"' -f $Action, $Path, $log
    $proc = Start-Process -FilePath (Join-Path $env:WINDIR 'System32\msiexec.exe') -PassThru -Wait -ArgumentList $arguments
    if ($proc.ExitCode -notin $Allowed) {
        if (Test-Path $log) { Get-Content $log -Tail 100 | Write-Host }
        throw "Windows Installer step $Stage exited $($proc.ExitCode)"
    }
    Write-Host "$Stage passed ($($proc.ExitCode))"
}

# Windows Installer records managed and unmanaged per-user products in
# different registry locations; query the supported product APIs instead.
if (-not ('SsmcpMsi' -as [type])) {
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class SsmcpMsi
{
    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiGetProductInfoExW(string product, string sid,
        uint context, string property, StringBuilder value, ref uint length);

    public static string State(Guid product, uint context)
    {
        uint length = 32;
        StringBuilder value = new StringBuilder((int)length);
        uint result = MsiGetProductInfoExW(product.ToString("B").ToUpperInvariant(),
            null, context, "State", value, ref length);
        if (result == 1605) return null;  // ERROR_UNKNOWN_PRODUCT
        if (result != 0) throw new InvalidOperationException("MsiGetProductInfoEx: " + result);
        return value.ToString();
    }
}
'@
}

function Assert-Registration([guid] $Expected, [guid] $Absent) {
    $current = [SsmcpMsi]::State($Expected, 2) # MSIINSTALLCONTEXT_USERUNMANAGED
    if ($current -ne '5' -or [SsmcpMsi]::State($Expected, 4) -eq '5' -or [SsmcpMsi]::State($Absent, 2) -eq '5') {
        throw "Expected only $Expected installed in the current user's non-machine context (state=$current)"
    }
}

$dirty = @($install, $shortcutPath, $stateSentinel, $configSentinel, $pluginSentinel) | Where-Object { Test-Path $_ }
if ($dirty.Count -gt 0) {
    Write-Host ("Dirty paths before MSI smoke test: " + ($dirty -join ', '))
    if (Test-Path $install) {
        Get-ChildItem -LiteralPath $install -Recurse -Force | ForEach-Object { Write-Host "  LEFTOVER: $($_.FullName)" }
    }
    throw 'Run the MSI smoke test only in a clean test profile'
}
New-Item -ItemType Directory -Force -Path $stateDir,$configDir,$pluginDir | Out-Null
Set-Content -LiteralPath $stateSentinel -Value 'retained-state'
Set-Content -LiteralPath $configSentinel -Value 'retained-config'
Set-Content -LiteralPath $pluginSentinel -Value '# retained disabled plugin'
try {
    Invoke-Installer '/i' $PreviousMsi 'install-old'
    Assert-Registration $PreviousProductCode $ProductCode
    if (!(Test-Path (Join-Path $install 'upgrade-fixture.txt'))) { throw 'Missing previous-version fixture file' }
    Invoke-Installer '/i' $Msi 'upgrade'
    Assert-Registration $ProductCode $PreviousProductCode
    if (Test-Path (Join-Path $install 'upgrade-fixture.txt')) { throw 'Upgrade left an obsolete installed file' }
    foreach ($file in Get-ChildItem -LiteralPath $Payload -File -Recurse) {
        $relative = [IO.Path]::GetRelativePath($Payload, $file.FullName)
        $installed = Join-Path $install $relative
        if (!(Test-Path -LiteralPath $installed) -or (Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath $installed).Hash) {
            throw "Installed payload differs: $relative"
        }
    }
    $installedVersion = & (Join-Path $install 'cli\ssmcp.exe') --version
    if ($LASTEXITCODE -ne 0 -or ($installedVersion | Out-String).Trim() -ne 'ssmcp 0.30.80') {
        throw 'Installed CLI did not execute correctly'
    }
    $installedRouteUsage = & (Join-Path $install 'cli\ssmcp.exe') route --help
    if ($LASTEXITCODE -ne 0 -or ($installedRouteUsage | Out-String) -notmatch 'route terminal USER@RELAY DEVICE cmd\|powershell COMMAND') {
        throw 'Installed CLI does not advertise the dedicated terminal command'
    }
    $installedPlugins = & (Join-Path $install 'cli\ssmcp.exe') plugin search | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or !($installedPlugins.plugins.id -contains 'p2mcp') -or
        !($installedPlugins.plugins.id -contains 'desktop-commander')) {
        throw 'Installed CLI does not advertise the two official plugin presets'
    }
    if ((Get-Content -LiteralPath $pluginSentinel) -ne '# retained disabled plugin') {
        throw 'Upgrade did not preserve the disabled plugin fragment'
    }
    $shell = New-Object -ComObject WScript.Shell
    if (!(Test-Path $shortcutPath) -or $shell.CreateShortcut($shortcutPath).TargetPath -ne (Join-Path $install 'SSMCP.exe')) {
        throw 'Start menu shortcut missing or targeting the wrong file'
    }
    $marker = 'HKCU:\Software\LIghtJUNction\SSMCP Desktop\Installer'
    if ((Get-ItemPropertyValue -LiteralPath $marker -Name PackageFlavor) -ne $Flavor) {
        throw 'Missing or wrong package flavor marker'
    }
    Invoke-Installer '/i' $PeerMsi 'reject-peer-same-version' @(1603,1638)
    Assert-Registration $ProductCode $PeerProductCode
    if ((Get-ItemPropertyValue -LiteralPath $marker -Name PackageFlavor) -ne $Flavor) {
        throw 'Equal-version peer changed the package flavor'
    }
    Invoke-Installer '/i' $PreviousMsi 'reject-downgrade' @(1603,1638)
    Assert-Registration $ProductCode $PreviousProductCode
    Invoke-Installer '/x' $Msi 'uninstall'
    if ((Test-Path $install) -or (Test-Path $shortcutPath) -or
        [SsmcpMsi]::State($ProductCode, 2) -eq '5' -or
        (Get-Content -LiteralPath $stateSentinel) -ne 'retained-state' -or
        (Get-Content -LiteralPath $configSentinel) -ne 'retained-config' -or
        (Get-Content -LiteralPath $pluginSentinel) -ne '# retained disabled plugin') {
        throw 'Uninstall did not remove application files/shortcut or did not preserve config and credentials'
    }
} finally {
    Remove-Item -LiteralPath $stateSentinel,$configSentinel,$pluginSentinel -ErrorAction SilentlyContinue
}
