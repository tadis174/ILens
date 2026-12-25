#Requires -Version 7
# ILens release script.
#
# Holds the steps of a release that are particular to ILens: what has to hold
# before one, the build of the files it offers, and what follows once it is
# live. A release ships the version that <Version> in Core/Core.csproj names,
# N below. Development commits stay local, and only one commit for each release
# and its tag reach GitHub.
#
# Modes (exactly one):
#   -Check   Runs ILens's own checks and changes no repository, install or
#            GitHub state:
#              - The installed ILens is a build of exactly this working tree, as
#                field-test.ps1 -Verify reports. A release is field tested first.
#              - N is the highest release tag plus one, and the user guide and the
#                tool reference name it.
#              - Attribution is current: third-party-licenses/check.ps1 passes.
#   -Build   Runs the same checks, then makes the release's files and raises the
#            version. Pushes nothing.
#              1. dotnet publish runs the project's release target: it refuses a
#                 working tree that is not clean, builds the binary into
#                 Build/dist, runs the end-to-end tests against it, stages the
#                 license files, runs check-staged.ps1, raises <Version> to N+1
#                 and commits that.
#              2. The winget manifests under winget/ are raised to N+1 as well
#                 and left staged.
#              3. Build/dist becomes Build/ILens-windows-x64.zip.
#              4. It prints the tree the release commit has to hold, as git
#                 write-tree names it.
#   -Finish  Once the release page of N exists: removes the field test's backup
#            of the release before, starts the cross-platform workflow on the
#            tag, lists the library updates to decide with check-updates.ps1 and
#            prints the state of the release. It refuses unless HEAD is the
#            commit tagged vN with nothing changed since, so that it cannot
#            remove the backup a later field test made. Only the first two steps
#            change anything, and running it again starts a second workflow run.
#
# Between -Build and -Finish the release is published, which this script leaves
# to the person who makes it:
#   - Search the tracked files, the notes and the ZIP for credentials, since a
#     push cannot be taken back.
#   - Put everything since the previous release tag, the staged manifests
#     included, into one commit "Release N" with the release notes, one bullet
#     for each change a user notices, and tag it vN with an annotated tag whose
#     message is "ILens N" and the same bullets. git rev-parse vN^{tree} has to
#     print the tree -Build printed; another tree holds changes the ZIP lacks and
#     the tests never saw.
#   - Push main and the tag, and create the GitHub release "ILens N" on the tag
#     with those bullets as its text and the ZIP attached.
#   - Submit the ZIP's address on the release page to winget as Tadis.ILens with
#     wingetcreate, which reads the GitHub token from the environment variable
#     WINGET_CREATE_GITHUB_TOKEN; a token on a command line can be logged.
#
# Exit codes: 0 = done; with -Finish, a step that did not complete is named
#             1 = a check refused; nothing changed
#             2 = a setup problem or a failed build; nothing was pushed, and the
#                 output says what to undo

param(
    [switch]$Check,
    [switch]$Build,
    [switch]$Finish
)

$ErrorActionPreference = 'Stop'
# Native exit codes are read through $LASTEXITCODE and mapped to this script's own.
$PSNativeCommandUseErrorActionPreference = $false

$repoRoot = $PSScriptRoot
$repo = 'tadis174/ILens'

function Stop-Run([int]$code, [string]$message) {
    Write-Host $message
    exit $code
}

# How to undo what -Build changed so far; empty while it has changed nothing.
$script:undo = ''

# An error no step catches is never the exit code of a check that changed nothing.
trap {
    Write-Host "[FAILED] Unexpected error: $_"
    if ($script:undo) { Write-Host $script:undo }
    exit 2
}

if (@($Check, $Build, $Finish | Where-Object { $_ }).Count -ne 1) {
    Stop-Run 2 '[SETUP] Give exactly one of -Check, -Build and -Finish.'
}
Set-Location $repoRoot

function Invoke-Git {
    $output = & git @args 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "git $($args -join ' ') failed with exit code ${LASTEXITCODE}: $output"
    }
    return $output
}

function Get-ReleaseVersion {
    $node = (Select-Xml -Path (Join-Path $repoRoot 'Core/Core.csproj') -XPath '/Project/PropertyGroup/Version').Node
    return [int]$node.InnerText.Trim()
}

# --- Checks --------------------------------------------------------------------

function Invoke-Checks([int]$version) {
    # Compared as numbers: as text, v9 sorts after v10.
    $tags = @(Invoke-Git tag --list 'v*' | Where-Object { $_ -match '^v\d+$' } | ForEach-Object { [int]$_.Substring(1) })
    if ($tags.Count -eq 0) { Stop-Run 2 '[SETUP] No release tag v<N> exists in this clone.' }
    $previous = ($tags | Measure-Object -Maximum).Maximum
    if ($version -ne $previous + 1) {
        Stop-Run 1 "[REFUSED] Core/Core.csproj names version $version, but the release after v$previous is $($previous + 1). Where -Build has raised the version already, publish what it built or undo it as it said."
    }

    foreach ($page in 'Build/doc/guide.html', 'Build/doc/reference.html') {
        $path = Join-Path $repoRoot $page
        if (-not (Test-Path -LiteralPath $path)) {
            Stop-Run 1 "[REFUSED] $page is missing. Restore it from git."
        }
        if ((Get-Content -LiteralPath $path -Raw) -notmatch "class=""version"">Version $version\D") {
            Stop-Run 1 "[REFUSED] $page does not name version $version in its header: update it for this release first."
        }
    }

    # check.ps1 reads the restored package list, which a clean clone does not have yet.
    if (-not (Test-Path -LiteralPath (Join-Path $repoRoot 'Build/obj/Core/project.assets.json'))) {
        & dotnet restore (Join-Path $repoRoot 'Core/Core.csproj') | Out-Host
        if ($LASTEXITCODE -ne 0) { Stop-Run 2 '[SETUP] dotnet restore failed.' }
    }
    & pwsh -NoProfile -File (Join-Path $repoRoot 'third-party-licenses/check.ps1') | Out-Host
    if ($LASTEXITCODE -ne 0) {
        Stop-Run 1 "[REFUSED] The attribution check failed (exit $LASTEXITCODE): bring third-party-licenses/ up to date and run this script again."
    }

    # Last, since it builds the tree, which takes longest.
    Write-Host 'Checking that the installed ILens is a build of this working tree...'
    & pwsh -NoProfile -File (Join-Path $repoRoot 'field-test.ps1') -Verify | Out-Host
    switch ($LASTEXITCODE) {
        0 { }
        1 { Stop-Run 1 '[REFUSED] This working tree has not been field tested: install it with field-test.ps1, use it from a real MCP client, and run this script again.' }
        default { Stop-Run 2 "[SETUP] field-test.ps1 -Verify could not complete (exit $LASTEXITCODE)." }
    }
}

# --- Build ---------------------------------------------------------------------

function Invoke-Build([int]$version) {
    $headStart = Invoke-Git rev-parse HEAD
    # dotnet publish refuses a tree that is not clean, so a reset discards only this run's
    # changes and any later one to a tracked file.
    $undoBuild = "git reset --hard $headStart undoes the version bump. It also discards every change to a tracked file made since, committed ones included, so keep such a change first."
    & dotnet publish (Join-Path $repoRoot 'Core/Core.csproj') -c Release | Out-Host
    if ($LASTEXITCODE -ne 0) {
        $exit = $LASTEXITCODE
        if ((Get-ReleaseVersion) -ne $version) { $script:undo = $undoBuild }
        Stop-Run 2 "[FAILED] dotnet publish failed (exit $exit). $script:undo Fix the cause, commit, and run this script again."
    }
    $script:undo = $undoBuild
    $next = Get-ReleaseVersion
    if ($next -ne $version + 1) {
        Stop-Run 2 "[FAILED] After dotnet publish, Core/Core.csproj names $next, not $($version + 1). $script:undo"
    }

    # A clone with core.autocrlf has CRLF lines, and .NET's $ does not match before
    # a carriage return, so each pattern takes the line's \r and puts it back.
    $zeros = '0' * 64
    foreach ($name in 'Tadis.ILens.installer.yaml', 'Tadis.ILens.locale.en-US.yaml', 'Tadis.ILens.yaml') {
        $path = Join-Path $repoRoot "winget/$name"
        $content = Get-Content -LiteralPath $path -Raw
        $content = $content -replace "(?m)^PackageVersion: $version(\r?)$", ('PackageVersion: ' + $next + '$1')
        if ($name -eq 'Tadis.ILens.installer.yaml') {
            $content = $content -replace "/releases/download/v$version/ILens-windows-x64\.zip", "/releases/download/v$next/ILens-windows-x64.zip"
            $content = $content -replace '(?m)^    InstallerSha256: [0-9a-fA-F]{64}(\r?)$', ('    InstallerSha256: ' + $zeros + '$1')
            if ($content -notmatch "/releases/download/v$next/ILens-windows-x64\.zip") {
                Stop-Run 2 "[FAILED] winget/$name names no download of v$next after the bump. $script:undo"
            }
        }
        if ($content -notmatch "(?m)^PackageVersion: $next\r?$") {
            Stop-Run 2 "[FAILED] winget/$name does not name PackageVersion $next after the bump. $script:undo"
        }
        Set-Content -LiteralPath $path -Value $content -NoNewline
    }
    Invoke-Git add winget/ | Out-Null

    # The ZIP keeps one name across releases: the install script downloads
    # releases/latest/download/ILens-windows-x64.zip, which GitHub matches by name.
    $zip = Join-Path $repoRoot 'Build/ILens-windows-x64.zip'
    try {
        Compress-Archive -Path (Join-Path $repoRoot 'Build/dist/*') -DestinationPath $zip -Force
    } catch {
        Stop-Run 2 "[FAILED] Building the ZIP failed: $_ $script:undo"
    }

    Write-Host ''
    Write-Host "Built ILens ${version}: Build/ILens-windows-x64.zip. Core/Core.csproj and the winget manifests now name $next, the manifests staged."
    Write-Host "The release commit has to hold the tree $(Invoke-Git write-tree)."
    Write-Host 'Nothing is pushed. The release commit, the tag and the release page come next, and then -Finish.'
    Write-Host "To undo the build: $script:undo"
}

# --- Finish --------------------------------------------------------------------

function Invoke-Finish([int]$version) {
    # field-test.ps1 -Released removes the only copy of the release before. Until
    # -Build has raised the version, $version is a release long live, and the backup
    # may be that release's, made by a field test since.
    if (-not (Invoke-Git tag --list "v$version") -or
        (Invoke-Git rev-parse HEAD) -ne (Invoke-Git rev-parse "v$version^{commit}") -or
        (Invoke-Git status --porcelain)) {
        Stop-Run 1 "[REFUSED] HEAD is not the release commit v$version with nothing changed since: -Finish runs right after that release is published."
    }
    $url = (& gh release view "v$version" --repo $repo --json url --jq .url 2>$null | Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or -not $url) {
        Stop-Run 1 "[REFUSED] GitHub shows no release page of v${version}: publish the release first, or see whether gh is signed in."
    }

    $warnings = [System.Collections.Generic.List[string]]::new()
    & pwsh -NoProfile -File (Join-Path $repoRoot 'field-test.ps1') -Released | Out-Host
    if ($LASTEXITCODE -ne 0) { $warnings.Add("field-test.ps1 -Released failed (exit $LASTEXITCODE): run it again.") }

    $runLine = $null
    & gh workflow run cross-platform.yml --repo $repo --ref "v$version" | Out-Host
    if ($LASTEXITCODE -ne 0) {
        $warnings.Add("Starting the cross-platform workflow failed: gh workflow run cross-platform.yml --ref v$version")
    } else {
        # The list can show the run before it for some seconds.
        $releaseCommit = Invoke-Git rev-parse "v$version^{commit}"
        for ($i = 0; $i -lt 12 -and -not $runLine; $i++) {
            Start-Sleep -Seconds 5
            try {
                $runs = & gh run list --repo $repo --workflow cross-platform.yml --limit 5 --json databaseId,headSha,url 2>$null | ConvertFrom-Json
            } catch { $runs = $null }
            $run = @($runs | Where-Object { $_.headSha -eq $releaseCommit })[0]
            if ($run) { $runLine = "Cross-platform run $($run.databaseId): $($run.url); watch it with gh run watch $($run.databaseId) --exit-status" }
        }
        if (-not $runLine) { $warnings.Add('The cross-platform run on the release commit did not show within a minute: look for it with gh run list --workflow cross-platform.yml.') }
    }

    Write-Host ''
    Write-Host 'Library updates (check-updates.ps1):'
    & pwsh -NoProfile -File (Join-Path $repoRoot 'check-updates.ps1') | Out-Host
    $updatesExit = $LASTEXITCODE
    $updatesLine = switch ($updatesExit) {
        0 { 'Library updates: nothing to decide.' }
        1 { 'Library updates: check-updates.ps1 lists something to decide, above.' }
        default { "Library updates: check-updates.ps1 failed (exit $updatesExit); run it again later." }
    }

    $stars = (& gh api "repos/$repo" --jq .stargazers_count 2>$null | Out-String).Trim()
    $owner = $repo.Split('/')[0]
    try {
        $issues = & gh issue list --repo $repo --state all --limit 1000 --json author 2>$null | ConvertFrom-Json
        $byOthers = @($issues | Where-Object { $_.author.login -ne $owner }).Count
    } catch { $byOthers = '?' }

    Write-Host ''
    Write-Host "Released ILens ${version}: $url"
    Write-Host 'Open the release page in a browser and check that the ZIP downloads.'
    if ($runLine) { Write-Host $runLine }
    Write-Host $updatesLine
    Write-Host "Reach: $stars star(s), $byOthers issue(s) opened by others."
    if ($warnings.Count -gt 0) {
        Write-Host ''
        Write-Host "[WARN] $($warnings.Count) step(s) did not complete:"
        $warnings | ForEach-Object { Write-Host "  $_" }
    }
    Write-Host ''
    Write-Host "Left: once winget lists version $version, install it here with winget upgrade --id Tadis.ILens --force."
}

# -------------------------------------------------------------------------------

$version = Get-ReleaseVersion
if ($Finish) {
    # The build raised the version, so the release is the one before it.
    Invoke-Finish ($version - 1)
    exit 0
}
Invoke-Checks $version
if ($Check) {
    Write-Host ''
    Write-Host "ILens's own checks pass for release $version."
    exit 0
}
Invoke-Build $version
exit 0
