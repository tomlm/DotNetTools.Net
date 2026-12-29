# Publishes the test apps and the host: our System.Console on the multithreaded runtime.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$pack = Join-Path (Split-Path (Get-Command dotnet).Source) 'packs/Microsoft.NETCore.App.Runtime.Mono.browser-wasm'
$real = Get-ChildItem $pack -Recurse -Filter System.Console.dll | Where-Object FullName -match 'net11\.0' | Select-Object -First 1
[IO.File]::WriteAllBytes("$PSScriptRoot/SourceConsole/ecma.pub", [Reflection.AssemblyName]::GetAssemblyName($real.FullName).GetPublicKey())

# Each job owns its obj folder, so jobs within a batch are independent.
function Invoke-Batch([string[][]]$jobs) {
    $jobs | ForEach-Object -ThrottleLimit 4 -Parallel {
        $a = $_
        Set-Location $using:PSScriptRoot
        $log = & dotnet @a --nologo -v m 2>&1 | Out-String
        [pscustomobject]@{ Code = $LASTEXITCODE; Cmd = $a -join ' '; Log = $log }
    } | ForEach-Object {
        "[$($_.Code)] dotnet $($_.Cmd)"
        if ($_.Code) { $_.Log; $script:failed = $true }
    }
    if ($script:failed) { throw 'build failed' }
}
function Get-Paths($name) { "-p:BaseIntermediateOutputPath=$PSScriptRoot/out/obj/$name/", "-p:BaseOutputPath=$PSScriptRoot/out/bin/$name/" }

$jobs = @(foreach ($app in 'Hello', 'Keys', 'AsyncMain', 'AsyncInt', 'Limits') { foreach ($tfm in 'net10.0', 'net11.0') {
    , (@('publish', "apps/$app", '-c', 'Release', '-f', $tfm, '-o', "out/apps/$tfm/$app") + (Get-Paths "$app-$tfm"))
} })
# The same async app compiled with runtime-async, which Mono may not support.
$jobs += , (@('publish', 'apps/AsyncMain', '-c', 'Release', '-f', 'net11.0', '-o', 'out/apps/rtasync/AsyncMain', '-p:Features=runtime-async=on') + (Get-Paths 'AsyncMain-rtasync'))
# System.Console compiled from pinned upstream sources (files cached under out/src).
$tag = 'https://raw.githubusercontent.com/dotnet/runtime/v11.0.1/src/libraries'
Get-Content SourceConsole/sources.txt | Where-Object { -not (Test-Path "out/src/$_") } | ForEach-Object {
    New-Item -ItemType Directory -Force (Split-Path "out/src/$_") | Out-Null
    Invoke-WebRequest "$tag/$_" -OutFile "out/src/$_"
}
$jobs += , (@('build', 'SourceConsole', '-c', 'Release', '-o', 'out/console-threads', '-p:Threads=true') + (Get-Paths 'source-mt'))
$jobs += , (@('publish', 'apps/Stress', '-c', 'Release', '-f', 'net11.0', '-o', 'out/apps/net11.0/Stress') + (Get-Paths 'Stress'))
$jobs += , (@('publish', 'apps/ConsoloniaApp', '-c', 'Release', '-o', 'out/apps/net8.0/ConsoloniaAppTemplate') + (Get-Paths 'ConsoloniaApp'))
Invoke-Batch $jobs

# Incremental publish keeps a stale System.Console, so the host always starts clean.
foreach ($d in 'out/host', 'out/obj/host', 'out/bin/host') { if (Test-Path $d) { Remove-Item $d -Recurse -Force } }
Invoke-Batch @(, (@('publish', 'Host', '-c', 'Release', '-o', 'out/host', '-p:Threads=true', "-p:FakeConsolePath=$PSScriptRoot/out/console-threads/System.Console.dll") + (Get-Paths 'host')))

# Consolonia apps on the locally built Consolonia, which has the mouse and 24-bit color.
$jobs = @(foreach ($app in 'ConsoloniaApp', 'ConsoloniaText') { $name = $app -replace 'App$', 'AppTemplate'
    , (@('publish', "apps/$app", '-c', 'Release', '-o', "out/apps/ansi/$name") + (Get-Paths "ansi-$app"))
})
$jobs += , @('build', '../../../Consolonia/src/Consolonia/Consolonia.csproj', '-c', 'Debug')
Invoke-Batch $jobs
foreach ($name in 'ConsoloniaAppTemplate', 'ConsoloniaText') {
    Copy-Item ../../../Consolonia/src/Consolonia/bin/Debug/net8.0/Consolonia*.dll "out/apps/ansi/$name"
}
Invoke-Batch @(, @('publish', '../../../Consolonia/src/Consolonia.Gallery', '-c', 'Debug', '-o', 'out/apps/ansi/Consolonia.Gallery'))
