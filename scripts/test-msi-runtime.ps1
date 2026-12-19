param(
    [Parameter(Mandatory=$true)] [string] $LightMsi,
    [Parameter(Mandatory=$true)] [string] $FullMsi,
    [Parameter(Mandatory=$true)] [guid] $FullProduct
)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows') {
    throw 'This fixture temporarily hides runtimes and must run only on a disposable GitHub Windows runner.'
}
$paths = @((Split-Path -Parent (Get-Command dotnet -CommandType Application).Source),
           "$env:ProgramFiles/dotnet")
$installationKey = Get-Item -LiteralPath 'HKLM:\SOFTWARE\dotnet\Setup\InstalledVersions\x64' -ErrorAction SilentlyContinue
$registered = if ($installationKey) { $installationKey.GetValue('InstallLocation') }
if ($registered) { $paths += $registered }
$paths = $paths | ForEach-Object { if (Test-Path -LiteralPath $_) { (Resolve-Path -LiteralPath $_).Path.TrimEnd('\') } } | Sort-Object -Unique
$moves = [Collections.Generic.List[object]]::new()
$work = Join-Path $env:RUNNER_TEMP ('ssmcp-msi-runtime-' + [guid]::NewGuid())
New-Item -ItemType Directory -Path $work | Out-Null
function Hide-Desktop([string] $Major) {
    foreach ($root in $paths) {
        $desktop = Join-Path $root 'shared/Microsoft.WindowsDesktop.App'
        if (!(Test-Path -LiteralPath $desktop)) { continue }
        foreach ($item in (Get-ChildItem -LiteralPath $desktop -Directory | Where-Object { $_.Name.StartsWith("$Major.") })) {
            $hidden = Join-Path $root ('.ssmcp-ci-hidden-' + [guid]::NewGuid())
            Move-Item -LiteralPath $item.FullName -Destination $hidden
            $moves.Add(@($hidden, $item.FullName))
        }
    }
}
function Invoke-Msi([string] $Action, [string] $Target, [string] $Label, [int] $Expected) {
    $log = Join-Path $work "$Label.log"
    $proc = Start-Process "$env:SystemRoot/System32/msiexec.exe" -ArgumentList "$Action `"$Target`" /qn /norestart /l*v `"$log`"" -PassThru
    try {
        if (!$proc.WaitForExit(40000)) { $proc.Kill(); throw "$Label timed out" }
        if ($proc.ExitCode -ne $Expected) {
            if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Tail 80 | Write-Host }
            throw "$Label returned $($proc.ExitCode), expected $Expected"
        }
        if ($Expected -eq 1603 -and (Get-Content -LiteralPath $log -Raw) -notmatch 'SSMCP Light requires Microsoft \.NET 11 Desktop Runtime \(x64\)') {
            throw "$Label did not provide the missing Desktop Runtime explanation"
        }
        Write-Host "$Label returned expected code $Expected"
    } finally { $proc.Dispose() }
}
$LightMsi = (Resolve-Path -LiteralPath $LightMsi).Path
$FullMsi = (Resolve-Path -LiteralPath $FullMsi).Path
$fullCode = $FullProduct.ToString('B').ToUpperInvariant()
try {
    Hide-Desktop '11'
    if ($moves.Count -eq 0) { throw 'Expected a registered .NET 11 desktop runtime to hide.' }
    $v10Present = $paths | Where-Object {
        $d = Join-Path $_ 'shared/Microsoft.WindowsDesktop.App'
        (Test-Path -LiteralPath $d) -and (Get-ChildItem -LiteralPath $d -Directory -Filter '10.*' | Where-Object { $_.Name -match '^10\.\d+\.\d+$' })
    }
    if (!$v10Present) { throw 'Expected .NET 10 Desktop Runtime to remain during negative MSI test.' }
    Invoke-Msi '/i' $LightMsi 'Light with .NET 10 but without .NET 11' 1603
    Hide-Desktop '10'
    Invoke-Msi '/i' $LightMsi 'Light with neither .NET 10 nor .NET 11' 1603
    try { Invoke-Msi '/i' $FullMsi 'Full without .NET 11' 0 }
    finally { Invoke-Msi '/x' $fullCode 'Full uninstall without .NET 11' 0 }
} finally {
    for ($i = $moves.Count - 1; $i -ge 0; $i--) {
        Move-Item -LiteralPath $moves[$i][0] -Destination $moves[$i][1]
    }
    Remove-Item -LiteralPath $work -Recurse -Force
}

