# Publishes the site to artifacts/site and the test apps to artifacts/apps. -SiteOnly skips the test apps.
param([switch]$SiteOnly)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$out = [IO.Path]::GetFullPath("$PSScriptRoot/../artifacts")

function Invoke-Batch([string[][]]$jobs) {
    $failed = $false
    $jobs | ForEach-Object -ThrottleLimit 4 -Parallel {
        $a = $_
        Set-Location $using:PSScriptRoot
        $log = & dotnet @a --nologo -v m 2>&1 | Out-String
        [pscustomobject]@{ Code = $LASTEXITCODE; Cmd = $a -join ' '; Log = $log }
    } | ForEach-Object {
        "[$($_.Code)] dotnet $($_.Cmd)"
        if ($_.Code) { $_.Log; $failed = $true }
    }
    if ($failed) { throw 'build failed' }
}
# Each job has its own bin and obj, so one project can be published several ways at once.
function Get-App($project, $folder, $name, [string[]]$more) {
    , (@('publish', "TestApps/$project", '-c', 'Release', '-o', "$out/apps/$folder/$name", "-p:ArtifactsPath=$out/jobs/$folder-$name") + @($more | Where-Object { $_ }))
}

if (-not $SiteOnly) {
    $jobs = @(foreach ($app in 'Hello', 'Keys', 'AsyncMain', 'AsyncInt', 'Limits', 'Watcher') { foreach ($tfm in 'net10.0', 'net11.0') { Get-App $app $tfm $app '-f', $tfm } })
    # The same async app compiled with runtime-async, which Mono may not support.
    $jobs += , (Get-App 'AsyncMain' 'rtasync' 'AsyncMain' '-f', 'net11.0', '-p:Features=runtime-async=on')
    $jobs += , (Get-App 'Stress' 'net11.0' 'Stress' '-f', 'net11.0')
    $jobs += , (Get-App 'ConsoloniaApp' 'net8.0' 'ConsoloniaAppTemplate')

    # The same apps on a local Consolonia build, which has the mouse and 24-bit color.
    $consolonia = [IO.Path]::GetFullPath("$PSScriptRoot/../../Consolonia/src")
    if (Test-Path $consolonia) {
        $jobs += , (Get-App 'ConsoloniaApp' 'ansi' 'ConsoloniaAppTemplate')
        $jobs += , (Get-App 'ConsoloniaText' 'ansi' 'ConsoloniaText')
        $jobs += , @('build', "$consolonia/Consolonia/Consolonia.csproj", '-c', 'Debug')
    }
    Invoke-Batch $jobs
    if (Test-Path $consolonia) {
        foreach ($name in 'ConsoloniaAppTemplate', 'ConsoloniaText') { Copy-Item "$consolonia/Consolonia/bin/Debug/net8.0/Consolonia*.dll" "$out/apps/ansi/$name" }
        Invoke-Batch @(, @('publish', "$consolonia/Consolonia.Gallery", '-c', 'Debug', '-o', "$out/apps/ansi/Consolonia.Gallery"))
    }
}

# Incremental publish keeps a stale System.Console, so the site always starts clean.
foreach ($d in "$out/site", "$out/jobs/site") { if (Test-Path $d) { Remove-Item $d -Recurse -Force } }
Invoke-Batch @(, @('publish', 'DotNetTools.Net.Web', '-c', 'Release', '-o', "$out/site", "-p:ArtifactsPath=$out/jobs/site"))
