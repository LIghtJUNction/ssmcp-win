param(
    [Parameter(Mandatory=$true)] [string] $Msi,
    [Parameter(Mandatory=$true)] [guid] $ProductCode,
    [string] $PreviousMsi,
    [guid] $PreviousProductCode,
    [switch] $OptOut
)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows') {
    throw 'This fixture is only for a disposable Windows runner.'
}
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class SsmcpInstallerMouse {
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int x, int y, uint data, UIntPtr info);
    public static void Click(int x, int y) {
        if (!SetCursorPos(x,y)) throw new InvalidOperationException("Cannot point to MSI control.");
        mouse_event(2,0,0,0,UIntPtr.Zero);
        mouse_event(4,0,0,0,UIntPtr.Zero);
    }
}
'@
function Click-Native($element) {
    $r = $element.Current.BoundingRectangle
    if ($r.IsEmpty -or $r.Width -lt 1 -or $r.Height -lt 1) { throw 'MSI control has no visible click target.' }
    [SsmcpInstallerMouse]::Click([int]($r.Left + $r.Width / 2), [int]($r.Top + $r.Height / 2))
}
$ae = [Windows.Automation.AutomationElement]
$scope = [Windows.Automation.TreeScope]
function Find-ByName($parent, [string] $name, $treeScope) {
    $parent.FindFirst($treeScope, [Windows.Automation.PropertyCondition]::new($ae::NameProperty, $name))
}
function Wait-For([scriptblock] $query, [string] $label, [int] $Seconds = 35) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($timer.Elapsed.TotalSeconds -lt $Seconds) {
        $result = & $query
        if ($result) { return $result }
        Start-Sleep -Milliseconds 200
    }
    throw "Timed out waiting for $label"
}
function Get-InstalledApp {
    Get-Process -Name 'SSMCP' -ErrorAction SilentlyContinue | Where-Object {
        $_.Path -eq "$env:LOCALAPPDATA\SSMCP Desktop\SSMCP.exe"
    }
}
if (Get-InstalledApp) { throw 'An SSMCP GUI is already running before the fixture.' }
$Msi = (Resolve-Path -LiteralPath $Msi).Path
$log = Join-Path $env:RUNNER_TEMP ('ssmcp-finish-' + [guid]::NewGuid() + '.log')
$msiexec = "$env:SystemRoot\System32\msiexec.exe"
$previousPid = $null
if ($PreviousMsi) {
    $PreviousMsi = (Resolve-Path -LiteralPath $PreviousMsi).Path
    $prevLog = Join-Path $env:RUNNER_TEMP ('ssmcp-prev-' + [guid]::NewGuid() + '.log')
    $prevInstall = Start-Process $msiexec -ArgumentList "/i `"$PreviousMsi`" /qn /norestart /l*v `"$prevLog`"" -Wait -PassThru
    if ($prevInstall.ExitCode -ne 0) {
        if (Test-Path -LiteralPath $prevLog) { Get-Content -LiteralPath $prevLog -Tail 100 | Write-Host }
        throw "Predecessor install exited $($prevInstall.ExitCode)"
    }
    $running = Start-Process "$env:LOCALAPPDATA\SSMCP Desktop\SSMCP.exe" -PassThru
    $previousPid = $running.Id
    Wait-For {
        Get-InstalledApp | Where-Object { $_.Id -eq $previousPid -and $_.MainWindowHandle -ne [IntPtr]::Zero } | Select-Object -First 1
    } 'running predecessor SSMCP main window' 25 | Out-Null
}
$installer = Start-Process $msiexec -ArgumentList "/i `"$Msi`" /qf /norestart /l*v `"$log`"" -PassThru
try {
    $dialog = Wait-For { Find-ByName ($ae::RootElement) 'SSMCP Setup Complete' ($scope::Children) } 'MSI Finish dialog'
    $checkbox = Wait-For { Find-ByName $dialog 'Open SSMCP' ($scope::Descendants) } 'Open SSMCP checkbox'
    if ((Get-Content -LiteralPath $log -Raw) -notmatch 'SSMCP_OPEN_AFTER_INSTALL\s*=\s*1|Adding SSMCP_OPEN_AFTER_INSTALL property[.] Its value is .1.') {
        throw 'MSI did not initialize a checked Open SSMCP option.'
    }
    if (Get-InstalledApp) { throw 'SSMCP is still running or launched before Finish.' }
    if ($OptOut) {
        Click-Native $checkbox
        Wait-For {
            (Get-Content -LiteralPath $log -Raw) -match '(Deleting|Modifying) SSMCP_OPEN_AFTER_INSTALL property'
        } 'checkbox clearing the default launch property' 8 | Out-Null
    }
    $button = Wait-For { Find-ByName $dialog 'Finish' ($scope::Descendants) } 'Finish button'
    Click-Native $button
    if (!$installer.WaitForExit(18000) -or $installer.ExitCode -ne 0) { throw 'Interactive installation did not exit successfully.' }
    if ($OptOut) {
        Start-Sleep -Seconds 2
        if (Get-InstalledApp) { throw 'SSMCP launched after opting out.' }
        Write-Host 'Interactive Finish: checked by default; opt-out prevented launch.'
    } else {
        $app = Wait-For {
            Get-InstalledApp | Where-Object { $_.MainWindowHandle -ne [IntPtr]::Zero } | Select-Object -First 1
        } 'installed SSMCP main window' 20
        if ($app.SessionId -ne [Diagnostics.Process]::GetCurrentProcess().SessionId) {
            throw 'SSMCP did not open in the interactive installer session.'
        }
        Write-Host 'Interactive Finish: checked by default and launched the installed SSMCP GUI.'
    }
} catch {
    if (Test-Path -LiteralPath $log) {
        Select-String -LiteralPath $log -Pattern 'Return value 3|WixCloseApplications|FilesInUse|Error 2|1603' -Context 2,2 | Select-Object -Last 20 | Write-Host
        Get-Content -LiteralPath $log -Tail 60 | Write-Host
    }
    throw
} finally {
    Get-InstalledApp | Stop-Process -Force -ErrorAction SilentlyContinue
    if (!$installer.HasExited) { $installer.Kill(); $installer.WaitForExit(5000) | Out-Null }
    $installer.Dispose()
    foreach ($guid in @($ProductCode, $PreviousProductCode)) {
        if ($guid -and $guid -ne [guid]::Empty) {
            $code = $guid.ToString('B').ToUpperInvariant()
            $remove = Start-Process $msiexec -ArgumentList "/x $code /qn /norestart" -Wait -PassThru
            if ($remove.ExitCode -notin @(0, 1605)) { throw "Interactive fixture cleanup returned $($remove.ExitCode)" }
        }
    }
}

