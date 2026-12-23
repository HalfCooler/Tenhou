<#
.SYNOPSIS
Build both products or choose -Target Windows|Server. Use -Tests for checks,
-Publish for standalone output, -Clean to remove all outputs of selected products.
.PARAMETER NativeReference
Include the C++ rule oracle with server tests.
#>
[CmdletBinding(PositionalBinding = $false)]
param(
    [switch]$Tests,
    [switch]$Publish,
    [ValidateSet('All','Windows','Server')]
    [string]$Target = 'All',
    [ValidateSet('Release', 'Debug')][string]$Configuration = 'Release',
    [switch]$Clean,
    [switch]$Fresh,
    [switch]$NativeReference,
    [string]$CMake = '',
    [string]$VsDevCmd = '',
    [string]$DotNet = '',
    [switch]$Help
)

chcp 65001 | Out-Null

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# ---------- If auto discover fails, fill in absolute paths below. ----------

# Local environment: fill in absolute paths as needed; '' enables auto discover.
$LocalEnvironment = @{
    CMake = ''       # e.g. C:/Program Files/CMake/bin/cmake.exe
    VsDevCmd = ''    # e.g. C:/Program Files/Microsoft Visual Studio/18/Community/Common7/Tools/VsDevCmd.bat
    DotNet = ''      # e.g. C:/Program Files/dotnet/dotnet.exe
}

# ---------- End of local environment ---------------------------------------

if ($Help) { Get-Help $PSCommandPath -Full; return }
if ($NativeReference -and (!$Tests -or $Target -eq 'Windows')) { throw 'Use -Tests with Server or All for -NativeReference.' }
if ($Publish -and ($Tests -or $Clean)) { throw 'Publish cannot be combined with Tests or Clean.' }
$settings = @{ Configuration = $Configuration; Clean = $Clean; Tests = $Tests; Fresh = $Fresh
    CMake = $(if ($CMake) { $CMake } else { $LocalEnvironment.CMake })
    VsDevCmd = $(if ($VsDevCmd) { $VsDevCmd } else { $LocalEnvironment.VsDevCmd })
}
if ($Target -ne 'Server') {
    & "$PSScriptRoot/Tenhou.Client.Windows/Build-Tenhou.Client.Windows.ps1" @settings
    if ($Publish) {
        $destination = "$PSScriptRoot/build/publish/Tenhou.Client.Windows"
        New-Item -ItemType Directory -Force -Path $destination | Out-Null
        Copy-Item "$PSScriptRoot/Tenhou.Client.Windows/bin/$Configuration/*" -Destination $destination -Recurse -Force
    }
}
if ($Target -ne 'Windows') {
    $dotnetTool = if ($DotNet) { $DotNet } else { $LocalEnvironment.DotNet }
    & "$PSScriptRoot/Tenhou.Server/Build-Tenhou.Server.ps1" @settings -DotNet $dotnetTool -NativeReference:$NativeReference -Publish:$Publish
}
