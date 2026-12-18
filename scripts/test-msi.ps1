param (
    [Parameter(Mandatory=$true)] [string] $Msi,
    [Parameter(Mandatory=$true)] [string] $PreviousMsi,
    [Parameter(Mandatory=$true)] [string] $Payload,
    [Parameter(Mandatory=$true)] [string] $Version
)
$ErrorActionPreference = 'Stop'
$Msi = (Resolve-Path $Msi).Path
$PreviousMsi = (Resolve-Path $PreviousMsi).Path
$Payload = (Resolve-Path $Payload).Path
$install = Join-Path $env:LOCALAPPDATA 'SSMCP Desktop'
$shortcutPath = Join-Path ([Environment]::GetFolderPath('Programs')) 'SSMCP.lnk'
$stateDir = Join-Path $env:LOCALAPPDATA 'ssmcp'
$configDir = Join-Path $env:USERPROFILE '.config\ssmcp'
$stateSentinel = Join-Path $stateDir 'msi-ci-state.txt'
$configSentinel = Join-Path $configDir 'msi-ci-config.txt'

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

function Assert-Registration([string] $ExpectedVersion) {
    $apps = @(Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue |
        Where-Object DisplayName -eq 'SSMCP for Windows')
    if ($apps.Count -ne 1 -or $apps[0].DisplayVersion -ne $ExpectedVersion) {
        throw "Expected exactly one current-user registration for version $ExpectedVersion"
    }
}

if ((Test-Path $install) -or (Test-Path $shortcutPath) -or (Test-Path $stateSentinel) -or (Test-Path $configSentinel)) {
    throw 'Run the MSI smoke test only in a clean test profile'
}
New-Item -ItemType Directory -Force -Path $stateDir,$configDir | Out-Null
Set-Content -LiteralPath $stateSentinel -Value 'retained-state'
Set-Content -LiteralPath $configSentinel -Value 'retained-config'
try {
    Invoke-Installer '/i' $PreviousMsi 'install-old'
    Assert-Registration '0.2.2'
    if (!(Test-Path (Join-Path $install 'upgrade-fixture.txt'))) { throw 'Missing previous-version fixture file' }
    Invoke-Installer '/i' $Msi 'upgrade'
    Assert-Registration $Version
    if (Test-Path (Join-Path $install 'upgrade-fixture.txt')) { throw 'Upgrade left an obsolete installed file' }
    foreach ($file in Get-ChildItem -LiteralPath $Payload -File -Recurse) {
        $relative = [IO.Path]::GetRelativePath($Payload, $file.FullName)
        $installed = Join-Path $install $relative
        if (!(Test-Path -LiteralPath $installed) -or (Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath $installed).Hash) {
            throw "Installed payload differs: $relative"
        }
    }
    $installedVersion = & (Join-Path $install 'cli\ssmcp.exe') --version
    if ($LASTEXITCODE -ne 0 -or ($installedVersion | Out-String).Trim() -ne 'ssmcp 0.28.1') {
        throw 'Installed CLI did not execute correctly'
    }
    $shell = New-Object -ComObject WScript.Shell
    if (!(Test-Path $shortcutPath) -or $shell.CreateShortcut($shortcutPath).TargetPath -ne (Join-Path $install 'SSMCP.exe')) {
        throw 'Start menu shortcut missing or targeting the wrong file'
    }
    Invoke-Installer '/i' $PreviousMsi 'reject-downgrade' @(1603,1638)
    Assert-Registration $Version
    Invoke-Installer '/x' $Msi 'uninstall'
    if ((Test-Path $install) -or (Test-Path $shortcutPath) -or
        (Get-Content -LiteralPath $stateSentinel) -ne 'retained-state' -or
        (Get-Content -LiteralPath $configSentinel) -ne 'retained-config') {
        throw 'Uninstall did not remove application files/shortcut or did not preserve config and credentials'
    }
} finally {
    Remove-Item -LiteralPath $stateSentinel,$configSentinel -ErrorAction SilentlyContinue
}
