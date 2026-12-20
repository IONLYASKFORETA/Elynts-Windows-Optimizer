# Builds the two native bridges the service calls: elynt_adlx.dll (AMD ADLX: Radeon tuning and AMD's driver settings)
# and elynt_igcl.dll (Intel IGCL: Arc tuning and Intel's driver settings). Without them both vendors' features show as
# unavailable, so CI runs this before building (the Windows tests then load the real bridges) and pack.ps1 runs it
# before packing (every beta and stable build carries them).
#
#   ./build/build-bridges.ps1
#
# Needs Git and Visual Studio's C++ x64 tools; GitHub's Windows runners have both.
# Output: out/native (the two DLLs, plus the SDKs' licence files, which Intel's licence says must travel with its code).

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$sdks = Join-Path $root 'out/sdk'
$work = Join-Path $root 'out/native-build'
$out = Join-Path $root 'out/native'

# Each SDK is pinned to one commit. Their sources are compiled into the elevated service, so a change upstream only
# reaches users through a reviewed change to these lines.
$adlx = @{ Name = 'ADLX'; Url = 'https://github.com/GPUOpen-LibrariesAndSDKs/ADLX'; Commit = '58f816d5e2d362cdd8ab6962bda0d16d0705d79f' }
$igcl = @{ Name = 'IGCL'; Url = 'https://github.com/intel/drivers.gpu.control-library'; Commit = '1db55c364b15649427a71a05d950ab9c1eaf9a07' }

function Invoke-Checked([scriptblock] $command) {
    & $command
    if ($LASTEXITCODE -ne 0) { throw "Failed ($LASTEXITCODE): $command" }
}

# Fetches just the pinned commit, so a rerun only downloads when the pin changes.
function Get-Sdk([hashtable] $sdk) {
    $dir = Join-Path $sdks $sdk.Name
    if (-not (Test-Path (Join-Path $dir '.git'))) {
        Invoke-Checked { git init --quiet $dir }
        Invoke-Checked { git -C $dir remote add origin $sdk.Url }
    }
    Invoke-Checked { git -C $dir fetch --quiet --depth 1 origin $sdk.Commit }
    Invoke-Checked { git -C $dir checkout --quiet --force --detach FETCH_HEAD }
    $commit = git -C $dir rev-parse HEAD
    if ($sdk.Commit -notmatch '^[0-9a-f]{40}$') {
        Write-Host "::warning::$($sdk.Name) isn't pinned: built from $commit. Pin that commit in build/build-bridges.ps1."
    }
    Write-Host "$($sdk.Name) SDK at $commit"
    return $dir
}

# The SDK's own licence file, copied beside the bridges under a name that says whose it is.
function Copy-Licence([string] $dir, [string] $name) {
    $licence = Get-ChildItem $dir -File | Where-Object { $_.Name -match '^(LICENSE|License|COPYING)' } | Select-Object -First 1
    if (-not $licence) { throw "No licence file at the root of the $name SDK, and its licence has to ship with the bridge." }
    Copy-Item $licence.FullName (Join-Path $out "$name-LICENSE.txt")
}

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = if (Test-Path $vswhere) {
    & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
}
if (-not $vs) { throw "Visual Studio's C++ x64 tools aren't installed, so the AMD and Intel bridges can't be built." }
$vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'

$adlxDir = Get-Sdk $adlx
$igclDir = Get-Sdk $igcl

Remove-Item $work, $out -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory $work, $out | Out-Null

# /MT links the C runtime in, so the bridges load on PCs without the Visual C++ redistributable.
$flags = '/nologo /O2 /EHsc /LD /MT /std:c++17'
$native = Join-Path $root 'native'
$script = Join-Path $work 'build.cmd'
@"
@echo off
call "$vcvars" >nul || exit /b 1
cd /d "$work" || exit /b 1
cl $flags /I"$adlxDir" "$native\ElyntAdlx\ElyntAdlx.cpp" "$adlxDir\SDK\ADLXHelper\Windows\Cpp\ADLXHelper.cpp" "$adlxDir\SDK\Platform\Windows\WinAPIs.cpp" /Fe:elynt_adlx.dll || exit /b 1
cl $flags /I"$igclDir\include" "$native\ElyntIgcl\ElyntIgcl.cpp" "$igclDir\Source\cApiWrapper.cpp" /Fe:elynt_igcl.dll || exit /b 1
"@ | Set-Content $script -Encoding ascii
Invoke-Checked { cmd /c $script }

Copy-Item (Join-Path $work 'elynt_adlx.dll'), (Join-Path $work 'elynt_igcl.dll') $out
Copy-Licence $adlxDir 'ADLX'
Copy-Licence $igclDir 'IGCL'
Write-Host "Built the AMD and Intel bridges into $out"
