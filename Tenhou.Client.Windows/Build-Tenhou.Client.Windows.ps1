<#
.SYNOPSIS
Build and stage the MSVC x64 client. Use -Clean to remove its outputs.
.DESCRIPTION
Supports -Configuration Release|Debug, -Clean, -Fresh, -CMake PATH, -VsDevCmd PATH.
Use ../Build-Tenhou.ps1 for the solution's local tool settings.
#>
[CmdletBinding(PositionalBinding = $false)]
param(
    [ValidateSet('Release', 'Debug')][string]$Configuration = 'Release',
    [switch]$Tests,
    [switch]$Clean,
    [switch]$Fresh,
    [string]$CMake = '',
    [string]$VsDevCmd = ''
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../scripts/Build.Common.ps1')
if ($Clean) { Remove-TenhouBuildOutput $PSScriptRoot; return }
$target = if ($Tests) { 'tenhou_client_checks' } else { 'tenhou_rebuild' }
if ($Tests) { $ConfigurationPath = "Tests/$Configuration" } else { $ConfigurationPath = $Configuration }
$output = Join-Path $PSScriptRoot "bin/$ConfigurationPath"
$build = Join-Path $PSScriptRoot "obj/native/$ConfigurationPath"
Invoke-TenhouNativeBuild -SourceDirectory $PSScriptRoot -BuildDirectory $build `
    -OutputDirectory $output -Configuration $Configuration -Target $target -CMake $CMake -VsDevCmd $VsDevCmd -Fresh:$Fresh
Copy-TenhouBuildOutput $PSScriptRoot $output `
    -Tests:$Tests -ResourceCleanupScript (Join-Path $build 'generated/remove_retired_sprites.cmake') -CMake $CMake
