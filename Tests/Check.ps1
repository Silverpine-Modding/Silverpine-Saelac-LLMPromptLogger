#requires -Version 7.0
param([string]$SilverpineGameDir = (Join-Path $PSScriptRoot '..\..\..'))

$ErrorActionPreference = 'Stop'
$game = (Resolve-Path -LiteralPath $SilverpineGameDir).Path
foreach ($project in '..\LLMPromptLogger.csproj','PromptLoggerChecks.csproj','Host\Host.csproj') {
    dotnet build (Join-Path $PSScriptRoot $project) -c Release --nologo "-p:SilverpineGameDir=$game"
    if ($LASTEXITCODE -ne 0) { throw "Build failed for $project" }
}

$checks = Join-Path $PSScriptRoot 'bin\Release\net48\PromptLoggerChecks.exe'
$hostDll = Join-Path $PSScriptRoot 'Host\bin\Release\net9.0\Host.dll'
dotnet $hostDll $game $checks
if ($LASTEXITCODE -ne 0) { throw 'Silverpine Mono checks failed.' }

# Mono's allocation counter is a stub. Run only the formatting benchmark on CoreCLR.
foreach ($file in 'BepInEx\core\BepInEx.dll','BepInEx\core\0Harmony.dll',
        'Silverpine_Data\Managed\UnityEngine.CoreModule.dll','Silverpine_Data\Managed\UnityEngine.dll',
        'Silverpine_Data\Managed\Assembly-CSharp.dll') {
    [void][Reflection.Assembly]::LoadFrom((Join-Path $game $file))
}
$testAssembly = [Reflection.Assembly]::LoadFrom($checks)
$testAssembly.GetType('Program').GetMethod('AllocationCheck',
    [Reflection.BindingFlags]'Static,NonPublic').Invoke($null, @())
Write-Output 'Passed both .NET allocation checks.'
