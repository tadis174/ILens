# Holds two runs of Tests/compare-builds.ps1 alike, file by file, for a change to that
# script or to Tests/ask-server.ps1: the calls each run asked, the answers each build
# gave, the report, what a server that stopped left, and the lines the run wrote to its
# output with its exit code, which compare-builds.ps1 keeps in output.txt. Run the
# script from before the change and the changed one with the same options, each with an
# -OutputDirectory of its own, and give both directories here. A copy of the script from
# before the change needs ask-server.ps1 beside it, as git show writes them:
#   git show HEAD:Tests/compare-builds.ps1 > <dir>/compare-builds.ps1
#   git show HEAD:Tests/ask-server.ps1 > <dir>/ask-server.ps1
#
# What may differ between runs held alike: the time of each answer, "(<n> ms)" at the
# end of the line above it; the time sums, "Time old <n> ms, new <n> ms"; the time each
# request took, "<n>ms", in the log of a server that stopped; and each run's own output
# directory, which the lines it wrote name. The files at the top of each
# directory are compared, not those in a folder below it, and line by line, whatever
# their line ends.
#
# Example:
#   Tests/compare-runs.ps1 Build/compare/before Build/compare/after
#
# Output: for each file that differs, a line with how many of its lines differ and, below
# it, the first three of them as each run wrote them; a line for each file only one run
# holds; then one line with the counts.
#
# Exit codes: 0 = the runs are alike, 1 = a file differs or only one run holds it,
# 2 = anything else: usage, a directory that does not exist, or an error of this script.
# An unknown option or a third value ends the script with 2 as well; an option given
# without its value fails PowerShell's binding before the script runs, which ends it
# with PowerShell's message and exit 1.

# PowerShell's binding fails before the script's first statement, and pwsh -File then
# ends with 1, which a caller would read as "the runs differ". So an argument no
# parameter takes lands in $Unbound, which the script checks.
[CmdletBinding()]
param(
    [Parameter(Position = 0)][string]$First,
    [Parameter(Position = 1)][string]$Second,
    [Parameter(ValueFromRemainingArguments)][object[]]$Unbound
)

$ErrorActionPreference = 'Stop'
# An error nothing below handles ends the script with 2. PowerShell's own exit code for
# it is 1, which a caller would read as "the runs differ". Output cut short by the caller,
# as by Select-Object -First, stops the script at its next write with a
# PipelineStoppedException; the trap goes on after the statement that holds the write,
# and the loop over the files has a trap of its own, so that every file is still
# compared and the exit code is that of the whole comparison. Ctrl+C sets
# $PSCmdlet.Stopping, which both traps pass on.
trap {
    if ($_.Exception -is [System.Management.Automation.PipelineStoppedException] -and -not $PSCmdlet.Stopping) { continue }
    Write-Host "[SETUP] $($_.Exception.Message)"
    exit 2
}

# Whether it was given, since a lone value such as '' or 0 tests as false.
if ($PSBoundParameters.ContainsKey('Unbound')) {
    Write-Host "[SETUP] No option takes $(@($Unbound | ForEach-Object { "'$_'" }) -join ', ')."
    exit 2
}
if (-not $First -or -not $Second) {
    Write-Host "[SETUP] Give the output directories of two runs."
    exit 2
}
foreach ($directory in $First, $Second) {
    if (-not (Test-Path -LiteralPath $directory -PathType Container)) {
        Write-Host "[SETUP] Run directory not found: $directory"
        exit 2
    }
}

# Each run's directory as compare-builds.ps1 writes it in its lines, and the files at its
# top by their names, which Windows compares without case.
$runs = @(
    foreach ($directory in $First, $Second) {
        # Without a separator at its end, as compare-builds.ps1 writes its own directory.
        $path = [System.IO.Path]::TrimEndingDirectorySeparator((Resolve-Path -LiteralPath $directory).Path)
        $files = @{}
        foreach ($file in Get-ChildItem -LiteralPath $path -File) { $files[$file.Name] = $file.FullName }
        [pscustomobject]@{ Path = $path; Own = [regex]::new([regex]::Escape($path), 'IgnoreCase'); Files = $files }
    }
)
$names = [System.Collections.Generic.SortedSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
foreach ($run in $runs) { foreach ($name in $run.Files.Keys) { [void]$names.Add($name) } }

# A line with what may differ between runs held alike written alike. A failure file holds a
# stopped server's log, whose lines give the time each request took.
function Get-Comparable([string]$line, [regex]$own, [bool]$log) {
    $line = $own.Replace($line, '<run>')
    if ($line.StartsWith('===== ')) { $line = $line -replace '\(\d+ ms\)$', '(<n> ms)' }
    if ($log) { $line = $line -replace '\b\d+(\.\d+)?ms\b', '<n>ms' }
    return $line -replace 'Time old \d+ ms, new \d+ ms', 'Time old <n> ms, new <n> ms'
}

# A line as the output shows it, cut where it is long.
function Format-Shown($line) {
    if ($null -eq $line) { return '(no line)' }
    if ($line.Length -gt 300) { return $line.Substring(0, 300) + '...' }
    return $line
}

# The lines of two files that differ after what may differ is written alike: how many,
# and the first three of them, each as both runs wrote it. A line one file lacks differs.
# The files are read line by line, since a corpus's answers run to hundreds of MB, and a
# line both files hold as it stands is passed without rewriting it.
function Compare-File([string]$a, [string]$b, [regex]$ownA, [regex]$ownB, [bool]$log) {
    $x = [System.IO.File]::ReadLines($a).GetEnumerator()
    $y = [System.IO.File]::ReadLines($b).GetEnumerator()
    $number = 0
    $differing = 0
    $shown = [System.Collections.Generic.List[string]]::new()
    try {
        while ($true) {
            $hasX = $x.MoveNext()
            $hasY = $y.MoveNext()
            if (-not $hasX -and -not $hasY) { break }
            $number++
            $lineX = if ($hasX) { $x.Current }
            $lineY = if ($hasY) { $y.Current }
            if ($hasX -and $hasY -and ($lineX -ceq $lineY -or (Get-Comparable $lineX $ownA $log) -ceq (Get-Comparable $lineY $ownB $log))) { continue }
            $differing++
            if ($shown.Count -lt 6) {
                $shown.Add("    line ${number}, first:  $(Format-Shown $lineX)")
                $shown.Add("    line ${number}, second: $(Format-Shown $lineY)")
            }
        }
    }
    finally {
        $x.Dispose()
        $y.Dispose()
    }
    return [pscustomobject]@{ Differing = $differing; Shown = $shown }
}

$alike = 0; $differ = 0; $alone = 0
foreach ($name in $names) {
    # Goes on with this loop after a cut, as the comment on the trap at the top says.
    trap [System.Management.Automation.PipelineStoppedException] {
        if ($PSCmdlet.Stopping) { break }
        continue
    }
    $a = $runs[0].Files[$name]
    $b = $runs[1].Files[$name]
    if (-not $a -or -not $b) {
        $alone++
        "ONLY IN $(if ($a) { 'FIRST' } else { 'SECOND' }): $name"
        continue
    }
    $compared = Compare-File $a $b $runs[0].Own $runs[1].Own $name.EndsWith('-failure.txt', [System.StringComparison]::OrdinalIgnoreCase)
    if ($compared.Differing -eq 0) { $alike++; continue }
    $differ++
    @("DIFFERS: ${name}: $($compared.Differing) line$(if ($compared.Differing -ne 1) { 's' })") + $compared.Shown
}

"$alike files alike, $differ differ, $alone held by one run only."
if ($differ -or $alone) { exit 1 }
exit 0
