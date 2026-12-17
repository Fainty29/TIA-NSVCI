# Shared by export-public.ps1 and build-release.ps1.
# Generic checks: Siemens.Engineering*.dll files and absolute user paths
# (user profile folders on drive C). Additional patterns come from forbidden-names.txt next to
# this module when that file exists (one regex alternative per line).

function Get-ForbiddenPattern {
    # Written as a character class so this file does not match itself.
    $parts = New-Object System.Collections.Generic.List[string]
    $parts.Add('[C]:\\Users\\')
    $local = Join-Path $PSScriptRoot 'forbidden-names.txt'
    if (Test-Path -LiteralPath $local) {
        foreach ($line in [System.IO.File]::ReadAllLines($local)) {
            $t = $line.Trim()
            if ($t -and -not $t.StartsWith('#')) { $parts.Add($t) }
        }
    }
    return ($parts -join '|')
}

# Scans a folder tree. Returns a list of problem strings (empty list = clean).
# Text files are scanned line by line. Binary files (any 0 byte) are scanned
# as ASCII and as UTF-16LE (both byte alignments), so paths embedded in an
# EXE or DLL (PDB path, string tables) are found too.
function Test-ForbiddenTree {
    param([Parameter(Mandatory = $true)][string]$Root)

    $pattern = Get-ForbiddenPattern
    $regex = New-Object System.Text.RegularExpressions.Regex($pattern,
        [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
    $latin1 = [System.Text.Encoding]::GetEncoding(28591)
    $utf16 = [System.Text.Encoding]::Unicode
    $problems = New-Object System.Collections.Generic.List[string]

    Get-ChildItem -LiteralPath $Root -Recurse -File -Force -Filter 'Siemens.Engineering*.dll' |
        ForEach-Object { $problems.Add("Siemens DLL: $($_.FullName)") }

    # -Name gives paths relative to Root, also when Root is a short (8.3) path.
    Get-ChildItem -LiteralPath $Root -Recurse -File -Force -Name | ForEach-Object {
        $rel = $_
        if ($regex.IsMatch($rel)) { $problems.Add("Path: $rel") }
        $bytes = [System.IO.File]::ReadAllBytes((Join-Path $Root $rel))
        if ($bytes.Length -eq 0) { return }
        if ([System.Array]::IndexOf($bytes, [byte]0) -ge 0) {
            $views = @(
                @('ASCII', $latin1.GetString($bytes)),
                @('UTF-16LE', $utf16.GetString($bytes)),
                @('UTF-16LE+1', $(if ($bytes.Length -gt 1) { $utf16.GetString($bytes, 1, $bytes.Length - 1) } else { '' }))
            )
            foreach ($v in $views) {
                foreach ($m in $regex.Matches($v[1])) {
                    $start = [Math]::Max(0, $m.Index - 20)
                    $len = [Math]::Min($v[1].Length - $start, $m.Length + 60)
                    $ctx = ($v[1].Substring($start, $len) -replace '[^\x20-\x7E]', '.')
                    $problems.Add("${rel}: binary ($($v[0])): $ctx")
                }
            }
            return
        }
        $text = [System.Text.Encoding]::UTF8.GetString($bytes)
        if ($regex.IsMatch($text)) {
            $n = 0
            foreach ($line in ($text -split "`n")) {
                $n++
                if ($regex.IsMatch($line)) { $problems.Add("${rel}:${n}: " + $line.Trim()) }
            }
        }
    }
    return , $problems
}

Export-ModuleMember -Function Get-ForbiddenPattern, Test-ForbiddenTree
