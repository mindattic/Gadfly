#Requires -Version 5.1
<#
.SYNOPSIS
    This repo's run menu: 1) Redeploy  2) Run Debug  3) Run Release  (the MindAttic standard, MAT-T279).

.DESCRIPTION
    Copied from MindAttic.Agency\shared\templates\run.ps1 (Write-RunPs1 in deploy-lib.ps1). run.bat beside it
    (Write-RunBat) opens the same menu on a double-click. Everything else lives in deploy-lib.ps1's Invoke-AppRun:
      1) Redeploy     build Release and deploy it, flat, to <Release folder>\<repo>\ (what /release does)
      2) Run Debug    the Debug build from the repo's bin folder, in this console; extra arguments pass through
      3) Run Release  the deployed copy, started the way a double-click would start it
    Picks combine: 13 is Deploy & Run (redeploy, then run the installed Release copy).

    Finding deploy-lib.ps1, first match wins:
      1. $env:MINDATTIC_DEPLOY_LIB, the full path of a deploy-lib.ps1 (a dev copy, or a workspace elsewhere)
      2. walking up from this folder, at each ancestor <dir>:
           <dir>\MindAttic.Agency\shared\deploy-lib.ps1           (the canonical copy, current with main)
           <dir>\mindattic-agent-standard\shared\deploy-lib.ps1   (the workspace-root mirror; lags until
                                                                    sync-workspace-copy.ps1 runs)
      3. the same two under D:\Projects\MindAttic (repos in another workspace root, e.g. D:\Projects\GunGreenEyes)

    The repo's own differences go in the override block below (or in .agent\run.json; this block's keys win).

.EXAMPLE
    .\run.ps1                    the menu
    .\run.ps1 -Redeploy -RunDebug --level 3     (a pass-through spelled like a common parameter, e.g. --verbose,
                                                 is taken by PowerShell itself; put it in DebugArgs instead)
    .\run.ps1 -RunRelease                       Run: the installed copy, no build
    .\run.ps1 -Redeploy -RunRelease             Deploy & Run
    .\run.ps1 -Redeploy -DryRun  print what would be built and launched, do nothing
#>
param(
    [switch]$Redeploy,
    [switch]$RunDebug,
    [switch]$RunRelease,
    [switch]$DryRun,
    [Parameter(ValueFromRemainingArguments = $true)][string[]]$AppArgs = @()
)
$ErrorActionPreference = 'Stop'

# The override block: every key is optional; delete what you don't need. See deploy-lib.ps1's header for each key.
# Gadfly runs locally only (LocalDB 'Gadfly'): both runs are Development.
# Run Debug is mock mode; seed with a pass-through flag, last: .\run.ps1 -RunDebug --seed-demo (or --seed-classroom).
# Run Release is the pilot host (GAD-T831): live AI panel and live voice (real ElevenLabs/OpenAI/Claude calls, billed),
# a voice id until an exam or org picks its own, and a DataProtection key ring in <Release folder>\Gadfly\DataProtection-Keys,
# which a redeploy keeps (deploy-lib's $DeployLibKeep), so it is not invalidated.
# Gadfly.Worker.exe and the CLI (gadfly.exe) deploy beside the server; the tour runs from source (docs/TOUR.md).
$Override = @{
    Exe         = 'Gadfly.Server.exe'
    DebugArgs   = @('--environment', 'Development', '--urls', 'https://localhost:7311;http://localhost:5311', '--Gadfly:AiMode=mock')
    # Release binds every interface, not just localhost, so Erin's machine can reach it (GAD-T831); Run Debug stays
    # on localhost only. Gemini voice pinned off: the examiner speaks with ElevenLabs (GAD-T1119).
    ReleaseArgs = @('--environment', 'Development', '--urls', 'https://+:7311;http://+:5311',
        '--Gadfly:AiMode=live', '--Gadfly:Voice:Mode=live', '--Gadfly:Voice:Gemini:Enabled=false',
        '--MindAttic:Avatar:ElevenLabs:VoiceId=21m00Tcm4TlvDq8ikWAM')
    OpenUrl     = 'https://localhost:7311'               # the Release launcher (start.bat) opens this once the port answers (MAT-T705)
    Plan        = @{ Kind = 'dotnet'; Projects = @(
            "$PSScriptRoot\Gadfly.Server\Gadfly.Server.csproj",
            "$PSScriptRoot\Gadfly.Worker\Gadfly.Worker.csproj",
            "$PSScriptRoot\Gadfly.Cli\Gadfly.Cli.csproj") }
}

function Find-DeployLib {
    if ($env:MINDATTIC_DEPLOY_LIB -and (Test-Path -LiteralPath $env:MINDATTIC_DEPLOY_LIB)) { return $env:MINDATTIC_DEPLOY_LIB }
    $roots = @()
    $d = $PSScriptRoot
    while ($d) { $roots += $d; $d = Split-Path -Parent $d }
    $roots += 'D:\Projects\MindAttic'
    foreach ($r in $roots) {
        foreach ($rel in 'MindAttic.Agency\shared\deploy-lib.ps1', 'mindattic-agent-standard\shared\deploy-lib.ps1') {
            $p = Join-Path $r $rel
            if (Test-Path -LiteralPath $p) { return $p }
        }
    }
    throw 'deploy-lib.ps1 not found: clone MindAttic.Agency beside this repo, or set MINDATTIC_DEPLOY_LIB to its path.'
}

. (Find-DeployLib)
$Override.ReleaseArgs += "--DataProtection:KeysPath=$(Join-Path $DeployLibAppsRoot 'Gadfly\DataProtection-Keys')"
Invoke-AppRun -Repo $PSScriptRoot -Redeploy:$Redeploy -RunDebug:$RunDebug -RunRelease:$RunRelease -DryRun:$DryRun `
    -AppArgs $AppArgs -Override $Override
