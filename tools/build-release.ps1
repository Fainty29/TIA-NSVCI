<#
.SYNOPSIS
  Builds TIA NSVCI and produces the setup EXE and the portable ZIP in build\out.
.DESCRIPTION
  Steps (stops at the first failure, exit 1):
  version from Version.cs, MSBuild Release, unit tests, clean build\, stage copy,
  forbidden-text scan of the stage, Inno Setup (ISCC), portable ZIP, SHA-256 output.
  Works on Windows PowerShell 5.1 and PowerShell 7.
.PARAMETER Iscc
  Path to ISCC.exe. Default: per-user, then x86, then x64 Program Files (Inno Setup 6).
.PARAMETER MsBuild
  Path to MSBuild.exe. Default: vswhere, then msbuild on PATH.
.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File tools/build-release.ps1
#>
param(
    [string]$Iscc,
    [string]$MsBuild
)

$ErrorActionPreference = 'Stop'

function Invoke-Step([string]$Title, [scriptblock]$Body) {
    Write-Host ""
    Write-Host "== $Title" -ForegroundColor Cyan
    & $Body
}

function Assert-ExitCode([string]$What) {
    if ($LASTEXITCODE -ne 0) { throw "$What failed (exit code $LASTEXITCODE)." }
}

function Find-MsBuild([string]$Explicit) {
    if ($Explicit) {
        if (-not (Test-Path -LiteralPath $Explicit)) { throw "MSBuild not found: $Explicit" }
        return $Explicit
    }
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $vswhere) {
        $found = & $vswhere -latest -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' |
            Select-Object -First 1
        if ($found -and (Test-Path -LiteralPath $found)) { return $found }
    }
    $cmd = Get-Command msbuild -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    throw 'MSBuild not found. Install Visual Studio (MSBuild component) or pass -MsBuild <path>.'
}

function Find-Iscc([string]$Explicit) {
    if ($Explicit) {
        if (-not (Test-Path -LiteralPath $Explicit)) { throw "ISCC.exe not found: $Explicit" }
        return $Explicit
    }
    $candidates = @(
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
    )
    foreach ($c in $candidates) { if (Test-Path -LiteralPath $c) { return $c } }
    throw ('Inno Setup 6 not found. Install it (https://jrsoftware.org/isdl.php) or pass -Iscc <path>. Searched: ' +
        ($candidates -join '; '))
}

try {
    $repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
    Set-Location -LiteralPath $repo
    Import-Module (Join-Path $PSScriptRoot 'ForbiddenScan.psm1') -Force

    $build = Join-Path $repo 'build'
    $stage = Join-Path $build 'stage'
    $portable = Join-Path $build 'portable'
    $out = Join-Path $build 'out'
    $releaseDir = Join-Path $repo 'TiaNsvci\bin\Release'

    $version = $null
    Invoke-Step 'Version' {
        $text = [System.IO.File]::ReadAllText((Join-Path $repo 'Version.cs'))
        $m = [regex]::Match($text, 'AssemblyInformationalVersion\("([^"]+)"\)')
        if (-not $m.Success) { throw 'AssemblyInformationalVersion not found in Version.cs.' }
        $script:version = $m.Groups[1].Value
        Write-Host "Version $script:version"
    }

    Invoke-Step 'Resolve tools' {
        $script:msbuildExe = Find-MsBuild $MsBuild
        $script:isccExe = Find-Iscc $Iscc
        Write-Host "MSBuild: $script:msbuildExe"
        Write-Host "ISCC:    $script:isccExe"
    }

    Invoke-Step 'Unit tests' {
        # Pure-logic tests; run once under the default (V20) build.
        & dotnet test 'TiaNsvci.Core.Tests\TiaNsvci.Core.Tests.csproj' -c Release
        Assert-ExitCode 'dotnet test'
    }

    Invoke-Step 'Clean build' {
        if (Test-Path -LiteralPath $build) { Remove-Item -LiteralPath $build -Recurse -Force }
        New-Item -ItemType Directory -Force -Path $stage, $out | Out-Null
    }

    # Both builds come from ONE source tree (same namespaces). V21 references the
    # split Openness assemblies, which must be present as a local reference set
    # (refs\v21net48, Siemens binaries, git-ignored). Without them we ship a
    # V20-only setup; the launcher then falls back to V20 on a V21 machine.
    $v21Refs = Join-Path $repo 'refs\v21net48\Siemens.Engineering.Base.dll'
    $variants = @('V20')
    if (Test-Path -LiteralPath $v21Refs) {
        $variants += 'V21'
    } else {
        Write-Host 'WARNING: refs\v21net48 missing - building a V20-only setup (no V21 variant).' -ForegroundColor Yellow
    }

    # *.xml: NuGet XML doc files (ClosedXML.xml etc.), not needed at run time.
    # Siemens.Engineering*.dll: loaded from the TIA install, never shipped.
    $exclude = @('*.pdb', '*.xml', 'Siemens.Engineering*.dll', '*.settings.json', '*.machines.json',
        'UsageStats.json', 'portable.txt')

    foreach ($variant in $variants) {
        Invoke-Step "Build + stage $variant" {
            # Rebuild: stale files from the other variant never reach the stage.
            # PathMap: the compiler writes X:\src instead of the local repo path
            # into the binaries (PDB path in the PE debug directory).
            & $script:msbuildExe 'TiaNsvci.slnx' -restore -p:RestorePackagesConfig=true -t:Rebuild `
                -p:Configuration=Release "-p:TiaApi=$variant" "-p:PathMap=$repo=X:\src" -v:minimal
            Assert-ExitCode "MSBuild ($variant)"

            if (-not (Test-Path -LiteralPath (Join-Path $releaseDir 'TiaNsvci.exe'))) {
                throw "TiaNsvci.exe not found in $releaseDir after the $variant build"
            }
            $dest = Join-Path $stage $variant
            $root = (Resolve-Path -LiteralPath $releaseDir).Path.TrimEnd('\')
            $count = 0
            Get-ChildItem -LiteralPath $root -Recurse -File -Force | ForEach-Object {
                $name = $_.Name
                foreach ($pat in $exclude) { if ($name -like $pat) { return } }
                $rel = $_.FullName.Substring($root.Length).TrimStart('\')
                $d = Join-Path $dest $rel
                New-Item -ItemType Directory -Force -Path (Split-Path -Parent $d) | Out-Null
                Copy-Item -LiteralPath $_.FullName -Destination $d
                $count++
            }
            Write-Host "$count files in $dest"
        }
    }

    Invoke-Step 'Launcher' {
        # Siemens-free version launcher (built by the solution). Shipped at the
        # app root as BOTH TiaNsvci.exe and nsvci.exe: it detects the TIA Portal
        # and forwards to the V20\ or V21\ build of the same exe name.
        $lsrc = Join-Path $repo 'TiaNsvci.Launcher\bin\Release\TiaNsvci.Launcher.exe'
        if (-not (Test-Path -LiteralPath $lsrc)) { throw "Launcher not found: $lsrc" }
        Copy-Item -LiteralPath $lsrc -Destination (Join-Path $stage 'TiaNsvci.exe')
        # nsvci.exe is the console build of the same launcher.
        $csrc = Join-Path $repo 'TiaNsvci.CliLauncher\bin\Release\TiaNsvci.CliLauncher.exe'
        if (-not (Test-Path -LiteralPath $csrc)) { throw "CLI launcher not found: $csrc" }
        Copy-Item -LiteralPath $csrc -Destination (Join-Path $stage 'nsvci.exe')
        Write-Host 'Launchers staged at root as TiaNsvci.exe and nsvci.exe'
    }

    Invoke-Step 'CLI launcher check' {
        # The output must arrive through a pipe (scripts, MCP clients). Run from
        # a copy in portable mode, so no user settings are read or written.
        $probe = Join-Path $build 'probe'
        Copy-Item -LiteralPath $stage -Destination $probe -Recurse
        [System.IO.File]::WriteAllText((Join-Path $probe 'portable.txt'), '')
        $text = (& (Join-Path $probe 'nsvci.exe') --version) -join "`n"
        Assert-ExitCode 'nsvci --version'
        if (-not $text.Contains('"' + $script:version + '"')) { throw "nsvci.exe passes no output on: '$text'" }
        Remove-Item -LiteralPath $probe -Recurse -Force
        Write-Host 'nsvci.exe output OK'
    }

    Invoke-Step 'Licenses' {
        # The licenses of the bundled libraries require their texts in every
        # copy: ship them once at the stage root. Then verify every bundled DLL
        # (in either variant folder) is listed - names are deduplicated because
        # V20\ and V21\ carry the same third-party DLLs.
        foreach ($f in 'LICENSE', 'THIRD-PARTY-NOTICES.txt') {
            Copy-Item -LiteralPath (Join-Path $repo $f) -Destination $stage
        }
        $notices = [System.IO.File]::ReadAllText((Join-Path $repo 'THIRD-PARTY-NOTICES.txt'))
        $missing = @(Get-ChildItem -LiteralPath $stage -Recurse -Filter '*.dll' -File |
            Where-Object { $_.Name -notlike 'TiaNsvci*' } |
            Select-Object -ExpandProperty Name -Unique |
            Where-Object { $notices -notmatch "(?<![\w.])$([regex]::Escape($_))" })
        if ($missing.Count -gt 0) {
            throw "Not listed in THIRD-PARTY-NOTICES.txt: $($missing -join ', ')"
        }
        Write-Host 'Licenses staged and bundled DLLs verified'
    }

    Invoke-Step 'Forbidden-text scan of stage' {
        $problems = Test-ForbiddenTree -Root $stage
        if ($problems.Count -gt 0) {
            $problems | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
            throw 'Forbidden-text scan failed.'
        }
        Write-Host 'Scan OK'
    }

    Invoke-Step 'Setup (Inno Setup)' {
        $iss = Join-Path $repo 'installer\TiaNsvci.iss'
        & $script:isccExe "/DAppVersion=$script:version" "/DStageDir=$stage" "/DOutputDir=$out" $iss
        Assert-ExitCode 'ISCC'
    }

    Invoke-Step 'Portable ZIP' {
        Copy-Item -LiteralPath $stage -Destination $portable -Recurse
        $readme = @(
            'TIA NSVCI - portable',
            '',
            'Run TiaNsvci.exe from this folder. It is a small launcher that detects your',
            'TIA Portal (V20 or V21) and starts the matching build from the V20\ or V21\',
            'sub-folder. Settings are stored in %AppData%\TIA NSVCI.',
            '',
            'Portable mode: create an empty file named portable.txt next to TiaNsvci.exe',
            '(this folder). Settings are then stored here (for example on a USB stick),',
            'shared by both builds.',
            '',
            'Needs .NET Framework 4.8, TIA Portal V20 or V21 with Openness, and Git for Windows.',
            'The first start opens a system check that lists what is missing.',
            'The Siemens Openness assemblies are not included. They load from your TIA Portal',
            'installation (the monolithic DLL on V20, the split assemblies on V21).'
        ) -join "`r`n"
        [System.IO.File]::WriteAllText((Join-Path $portable 'README-PORTABLE.txt'), $readme + "`r`n",
            (New-Object System.Text.UTF8Encoding($false)))

        Add-Type -AssemblyName System.IO.Compression
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $zipPath = Join-Path $out "TiaNsvci-$script:version-portable.zip"
        $proot = (Resolve-Path -LiteralPath $portable).Path.TrimEnd('\')
        $zip = [System.IO.Compression.ZipFile]::Open($zipPath, [System.IO.Compression.ZipArchiveMode]::Create)
        try {
            Get-ChildItem -LiteralPath $proot -Recurse -File -Force | ForEach-Object {
                $entry = $_.FullName.Substring($proot.Length).TrimStart('\').Replace('\', '/')
                [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                    $zip, $_.FullName, $entry, [System.IO.Compression.CompressionLevel]::Optimal)
            }
        }
        finally { $zip.Dispose() }
        Remove-Item -LiteralPath $portable -Recurse -Force
    }

    Write-Host ""
    Write-Host '== Result' -ForegroundColor Green
    $setup = Join-Path $out "TiaNsvci-Setup-$version.exe"
    $zipFile = Join-Path $out "TiaNsvci-$version-portable.zip"
    foreach ($f in @($setup, $zipFile)) {
        if (-not (Test-Path -LiteralPath $f)) { throw "Expected output missing: $f" }
        $item = Get-Item -LiteralPath $f
        $hash = (Get-FileHash -LiteralPath $f -Algorithm SHA256).Hash
        Write-Host $f
        Write-Host ("  {0:N0} bytes  SHA-256 {1}" -f $item.Length, $hash)
    }
    exit 0
}
catch {
    Write-Host ""
    Write-Host "Release build FAILED: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
