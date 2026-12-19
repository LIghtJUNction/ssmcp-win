param ([Parameter(Mandatory=$true)] [string] $Payload)
$ErrorActionPreference = 'Stop'
$Payload = (Resolve-Path $Payload).Path
$config = Get-Content "$Payload/SSMCP.runtimeconfig.json" -Raw | ConvertFrom-Json
$frameworks = @($config.runtimeOptions.frameworks) + @($config.runtimeOptions.framework)
if (!($frameworks | Where-Object { $_.name -eq 'Microsoft.WindowsDesktop.App' -and $_.version -match '^10\.' })) {
    throw 'Light package must explicitly depend on the .NET 10 Windows Desktop runtime'
}
foreach ($file in @('coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll', 'PresentationFramework.dll')) {
    if (Test-Path "$Payload/$file") { throw "Light package unexpectedly bundles $file" }
}

# Only provide the real hostfxr, deliberately no shared .NET frameworks.
# The x64 apphost must not start the app or silently use the runner's framework.
$dotnetRoot = Split-Path -Parent (Get-Command dotnet -CommandType Application).Source
$fxr = Get-ChildItem "$dotnetRoot/host/fxr" -Directory | Where-Object { $_.Name -match '^10\.' } | Select-Object -Last 1
if (!$fxr) { throw 'The runner has no .NET 10 hostfxr for the missing-runtime fixture' }
$emptyRoot = Join-Path $env:RUNNER_TEMP ('ssmcp-no-runtime-' + [Guid]::NewGuid())
New-Item -ItemType Directory -Force -Path "$emptyRoot/host/fxr/$($fxr.Name)" | Out-Null
Copy-Item "$($fxr.FullName)/hostfxr.dll" "$emptyRoot/host/fxr/$($fxr.Name)/hostfxr.dll"
try {
    $run = [Diagnostics.ProcessStartInfo]::new("$Payload/SSMCP.exe")
    $run.UseShellExecute = $false
    $run.EnvironmentVariables['DOTNET_ROOT_X64'] = $emptyRoot
    $run.EnvironmentVariables['DOTNET_ROOT'] = $emptyRoot
    $run.EnvironmentVariables['DOTNET_DISABLE_GUI_ERRORS'] = '1'
    $process = [Diagnostics.Process]::Start($run)
    try {
        if (!$process.WaitForExit(20000)) {
            $process.Kill()
            throw 'Light app unexpectedly started without a shared runtime'
        }
        if ($process.ExitCode -ne -2147450730) {
            throw "Expected Windows apphost missing-framework error 0x80008096, got $($process.ExitCode)"
        }
        Write-Host 'Light application requests the Windows Desktop runtime when absent.'
    } finally { $process.Dispose() }
} finally { Remove-Item -LiteralPath $emptyRoot -Recurse -Force }
