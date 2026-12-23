#Requires -Version 7
# ILens release script.
#
# Ships the release that <Version> in Core/Core.csproj names: it squashes every
# commit since the previous release tag into one release commit, tags it, pushes
# both, creates the GitHub release with the ZIP attached and submits the update
# to winget. Releases follow one rhythm: development commits stay local, and
# only the squashed release commit and its tag reach GitHub.
#
# A release takes two runs, with the parts that need a person between them:
#
#   -Check          Read-only. Runs every check a release has to pass and prints
#                   what the release notes are written from: the commits since
#                   the previous release and the files they change. Changes no
#                   repository, install or GitHub state.
#   -Notes <file>   The release itself, unattended from its checks to its end.
#                   The file holds the release-note bullets, UTF-8, one Markdown
#                   bullet per user-visible change, and lies outside the
#                   repository, since an untracked file stops the release at its
#                   clean-tree check.
#
# Between the two runs a person reads the README for anything this release made
# wrong and writes the bullets. Running the script with -Notes is the approval to
# publish: it pushes to main and to the tag without asking again.
#
# Checks, in both modes, before anything changes:
#   - The installed ILens is a build of exactly this working tree, as
#     field-test.ps1 -Verify reports. A release is field tested first.
#   - The tree is clean, the branch is main, origin and gh are set up, the user
#     guide names the version about to ship, the previous release tag exists,
#     there are commits since it, and the next tag exists neither here nor on
#     origin.
#   - Attribution is current: third-party-licenses/check.ps1 passes.
#   - No credential is in what the release publishes: the tracked files and the
#     notes, and again right before the push the release commit's and the tag's
#     messages. A credential is the text of the current gh token, or text in the
#     form of a GitHub, NuGet, AWS, Slack, Anthropic or OpenAI key or token or of
#     a private key. A hit is named by
#     its file and line, never by its text, and stops the run. Binary files are
#     not read; the ZIP holds only the files check-staged.ps1 allows, which are
#     the tracked README, guide and license texts and the binary built from the
#     tracked source.
#
# The release, with -Notes:
#   1. dotnet publish runs the project's release target: it builds the binary
#      into Build/dist, runs the end-to-end tests against it, stages the license
#      files, runs check-staged.ps1, raises <Version> to N+1 and commits that.
#   2. The winget manifests under winget/ are raised to N+1 as well.
#   3. Everything since the previous tag becomes one commit, "Release N" and the
#      bullets, holding the tree as it was; it is tagged v<N> with "ILens N" and
#      the bullets, which become the release page's text.
#   4. The ZIP is built, the credential check runs again over what will be
#      pushed, and the commit and the tag are pushed.
#   5. The GitHub release is created with the ZIP, and field-test.ps1 -Released
#      removes the backup of the release before.
#   6. Best effort, never failing the release: the cross-platform workflow is
#      started on the tag, the winget update is submitted with wingetcreate,
#      and check-updates.ps1 lists the library updates to decide.
#
# The GitHub token reaches wingetcreate through its environment variable
# WINGET_CREATE_GITHUB_TOKEN, set for that one call and removed after it, never
# on a command line, where wingetcreate warns that it may be logged and other
# programs can read it.
#
# What is left after the run: watch the cross-platform run it names, wait for
# the winget pull request to be merged, and once winget lists the version,
# install it with winget upgrade --id Tadis.ILens --force.
#
# Exit codes: 0 = with -Check, ready to release; with -Notes, released, the
#                 best-effort steps reported apart
#             1 = a check refused the release; nothing changed
#             2 = a setup problem or a failure before the squash; nothing was
#                 pushed
#             3 = a failure after the squash; what is done and what is left is
#                 printed

param(
    [switch]$Check,
    [string]$Notes
)

$ErrorActionPreference = 'Stop'
# Native exit codes are read through $LASTEXITCODE and mapped to this script's own.
$PSNativeCommandUseErrorActionPreference = $false

$repoRoot = $PSScriptRoot
$repo = 'tadis174/ILens'
# GitHub refuses a release whose text is longer than this. The text is the tag's
# message, so a refusal would come after the push and leave a tag without a
# release page.
$maxNotesLength = 125000

function Stop-Run([int]$code, [string]$message) {
    Write-Host $message
    exit $code
}

if ($Check -eq [bool]$Notes) {
    Stop-Run 2 '[SETUP] Give exactly one of -Check and -Notes <file>.'
}

# A relative notes path means the caller's folder, which the next line leaves.
if ($Notes) { $Notes = [System.IO.Path]::GetFullPath($Notes, (Get-Location).Path) }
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

# --- Credentials ---------------------------------------------------------------

# Patterns written for git grep -E and for .NET alike: no \b, no lookaround.
$credentialPatterns = [ordered]@{
    'GitHub token'   = '(gh[pousr]_[A-Za-z0-9]{36,}|github_pat_[A-Za-z0-9_]{22,})'
    'NuGet API key'  = 'oy2[a-z0-9]{43}'
    'AWS access key' = 'AKIA[0-9A-Z]{16}'
    'Slack token'    = 'xox[abprs]-[A-Za-z0-9-]{10,}'
    'Anthropic key'  = 'sk-ant-[A-Za-z0-9_-]{20,}'
    'OpenAI key'     = 'sk-proj-[A-Za-z0-9_-]{20,}'
    'private key'    = '-----BEGIN [A-Z ]*PRIVATE KEY-----'
}

function Get-GhToken {
    $token = (& gh auth token 2>$null | Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or -not $token) { return $null }
    return $token
}

# git grep's hits as "path:line (kind)", without the text that matched. Its
# standard error goes to the console, so that a warning is not read as a hit,
# and an error names no matched text.
function Get-TreeHits([string[]]$grepArgs, [string]$kind, [string]$stdin) {
    if ($stdin) {
        $output = $stdin | & git grep -n -I @grepArgs HEAD
    } else {
        $output = & git grep -n -I @grepArgs HEAD
    }
    # git grep exits 1 for no match and above for an error.
    if ($LASTEXITCODE -gt 1) { throw "git grep failed with exit code ${LASTEXITCODE}." }
    if ($LASTEXITCODE -eq 1) { return @() }
    return @($output | Where-Object { "$_".StartsWith('HEAD:') } | ForEach-Object {
        # HEAD:<path>:<line>:<text>; a Windows path holds no colon.
        $parts = "$_".Split(':', 4)
        "$($parts[1]):$($parts[2]) ($kind)"
    })
}

function Get-TextHits([string]$text, [string]$where, [string]$token) {
    $hits = @()
    foreach ($kind in $credentialPatterns.Keys) {
        if ($text -cmatch $credentialPatterns[$kind]) { $hits += "$where ($kind)" }
    }
    if ($token -and $text.Contains($token)) { $hits += "$where (the current gh token)" }
    return $hits
}

# Searches the tracked tree at HEAD and the texts given for credentials, prints
# each hit's place and returns whether there was none. The token is handed to
# git on standard input, never as an argument.
function Test-NoCredentials([hashtable]$texts) {
    $token = Get-GhToken
    $hits = @()
    foreach ($kind in $credentialPatterns.Keys) {
        $hits += Get-TreeHits @('-E', '-e', $credentialPatterns[$kind]) $kind $null
    }
    if ($token) {
        $hits += Get-TreeHits @('-F', '-f', '-') 'the current gh token' $token
    }
    foreach ($where in $texts.Keys) {
        $hits += Get-TextHits $texts[$where] $where $token
    }
    if (-not $token) {
        Write-Host '[WARN] gh auth token printed no token, so the tree was not searched for its text.'
    }
    if ($hits.Count -gt 0) {
        Write-Host "[REFUSED] $($hits.Count) place(s) hold text in the form of a credential:"
        $hits | ForEach-Object { Write-Host "  $_" }
        return $false
    }
    Write-Host 'Credentials: none found in the tracked files or the release texts.'
    return $true
}

# Only the squashed tree is pushed, so the commits before it need no rewrite.
$credentialAdvice = 'Remove each credential from the tracked files or the notes, revoke any that is real, commit, and run the script again.'

# --- Checks --------------------------------------------------------------------

function Invoke-FieldTestGate {
    Write-Host 'Checking that the installed ILens is a build of this working tree...'
    & pwsh -NoProfile -File (Join-Path $repoRoot 'field-test.ps1') -Verify | Out-Host
    switch ($LASTEXITCODE) {
        0 { return }
        1 { Stop-Run 1 '[REFUSED] This working tree has not been field tested: install it with field-test.ps1, use it from a real MCP client, and run this script again.' }
        default { Stop-Run 2 "[SETUP] field-test.ps1 -Verify could not complete (exit $LASTEXITCODE)." }
    }
}

# Returns the previous release's number. Every command it runs writes to the console,
# since its output would otherwise join the return value.
function Invoke-Preflight([int]$version) {
    if (Invoke-Git status --porcelain) {
        Stop-Run 1 '[REFUSED] The working tree is not clean. Commit or discard every change, untracked files included.'
    }
    $branch = Invoke-Git rev-parse --abbrev-ref HEAD
    if ($branch -ne 'main') { Stop-Run 1 "[REFUSED] The current branch is $branch, not main." }
    & git remote get-url origin *> $null
    if ($LASTEXITCODE -ne 0) { Stop-Run 2 '[SETUP] No remote named origin is configured.' }
    & gh auth status *> $null
    if ($LASTEXITCODE -ne 0) { Stop-Run 2 '[SETUP] gh is not signed in: run gh auth login.' }

    $guide = Join-Path $repoRoot 'Build/doc/guide.html'
    if (-not (Test-Path -LiteralPath $guide)) {
        Stop-Run 1 '[REFUSED] Build/doc/guide.html is missing. Restore it from git.'
    }
    if ((Get-Content -LiteralPath $guide -Raw) -notmatch "class=""version"">Version $version\D") {
        Stop-Run 1 "[REFUSED] Build/doc/guide.html does not name version $version in its header: update the guide for this release first."
    }

    # Compared as numbers: as text, v9 sorts after v10.
    $tags = @(Invoke-Git tag --list 'v*' | Where-Object { $_ -match '^v\d+$' } | ForEach-Object { [int]$_.Substring(1) })
    if ($tags.Count -eq 0) { Stop-Run 2 '[SETUP] No release tag v<N> exists in this clone.' }
    $previous = ($tags | Measure-Object -Maximum).Maximum
    if ([int](Invoke-Git rev-list --count "v$previous..HEAD") -eq 0) {
        Stop-Run 1 "[REFUSED] There is no commit since v$previous, so there is nothing to release."
    }
    if (Invoke-Git tag --list "v$version") {
        Stop-Run 1 "[REFUSED] The tag v$version exists here already: an earlier run stopped part way. Delete the local tag to start again, or finish the steps it printed by hand."
    }
    $remoteTag = & git ls-remote --tags origin "v$version" 2>&1
    if ($LASTEXITCODE -ne 0) { Stop-Run 2 "[SETUP] Could not read origin's tags: $remoteTag" }
    if ($remoteTag) { Stop-Run 1 "[REFUSED] The tag v$version exists on origin already." }
    # The push is not forced, so origin's main has to stand at the previous
    # release, or none exists yet; otherwise the push would fail after the squash.
    $remoteMain = & git ls-remote origin refs/heads/main 2>&1
    if ($LASTEXITCODE -ne 0) { Stop-Run 2 "[SETUP] Could not read origin's main: $remoteMain" }
    if ($remoteMain -and ("$remoteMain".Split()[0] -ne (Invoke-Git rev-parse "v$previous^{commit}"))) {
        Stop-Run 1 "[REFUSED] origin's main does not stand at v${previous}: fetch it and find out what was pushed since."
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
    return $previous
}

# --- Check mode ----------------------------------------------------------------

$version = Get-ReleaseVersion
Invoke-FieldTestGate
$previous = Invoke-Preflight $version

if ($Check) {
    if (-not (Test-NoCredentials @{})) { Stop-Run 1 $credentialAdvice }
    Write-Host ''
    Write-Host "Ready to release ILens $version. The previous release is v$previous; the tag v$version will be created on GitHub."
    Write-Host ''
    Write-Host "Commits since v${previous}:"
    Invoke-Git log "v$previous..HEAD" --oneline | ForEach-Object { Write-Host "  $_" }
    Write-Host ''
    Write-Host "Files changed since v${previous}:"
    Invoke-Git diff "v$previous..HEAD" --stat | ForEach-Object { Write-Host "  $_" }
    Write-Host ''
    Write-Host 'Before the release: read README.md for anything this release made wrong, and write the release notes, one bullet per user-visible change, against the previous release. Then run publish.ps1 -Notes <file>.'
    exit 0
}

# --- Release mode --------------------------------------------------------------

$notesPath = $Notes
if (-not (Test-Path -LiteralPath $notesPath -PathType Leaf)) {
    Stop-Run 2 "[SETUP] The notes file $notesPath does not exist."
}
$bullets = (Get-Content -LiteralPath $notesPath -Raw -Encoding utf8).Trim()
if (-not $bullets) { Stop-Run 1 '[REFUSED] The notes file is empty.' }
$commitMessage = "Release $version`n`n$bullets`n"
$tagMessage = "ILens $version`n`n$bullets`n"
# PowerShell counts UTF-16 code units, never fewer than the characters GitHub counts.
if ($tagMessage.Length -gt $maxNotesLength) {
    Stop-Run 1 "[REFUSED] The release text is $($tagMessage.Length) characters long; GitHub takes at most $maxNotesLength. Shorten the notes."
}
if (-not (Test-NoCredentials @{ 'the notes file' = $bullets })) { Stop-Run 1 $credentialAdvice }

Write-Host ''
Write-Host "Releasing ILens $version (previous release v$previous)."
$headStart = Invoke-Git rev-parse HEAD

# 1. Build, test, stage, bump and commit, through the project's release target.
& dotnet publish (Join-Path $repoRoot 'Core/Core.csproj') -c Release | Out-Host
if ($LASTEXITCODE -ne 0) {
    Stop-Run 2 "[FAILED] dotnet publish failed (exit $LASTEXITCODE). Nothing was pushed; if it failed before its version bump, Core/Core.csproj still names $version. Fix the cause, commit, and run this script again."
}
$next = Get-ReleaseVersion
$undoBump = "Undo the version bump with git reset --hard $headStart, which discards only what this run changed, before running again."
if ($next -ne $version + 1) {
    Stop-Run 2 "[FAILED] After dotnet publish, Core/Core.csproj names $next, not $($version + 1). Nothing was pushed. $undoBump"
}

# 2. Raise the winget manifests to the next release, as the csproj was. A clone
#    with core.autocrlf has CRLF lines, and .NET's $ does not match before a
#    carriage return, so each pattern takes the line's \r and puts it back.
$zeros = '0' * 64
foreach ($name in 'Tadis.ILens.installer.yaml', 'Tadis.ILens.locale.en-US.yaml', 'Tadis.ILens.yaml') {
    $path = Join-Path $repoRoot "winget/$name"
    $content = Get-Content -LiteralPath $path -Raw
    $content = $content -replace "(?m)^PackageVersion: $version(\r?)$", ('PackageVersion: ' + $next + '$1')
    if ($name -eq 'Tadis.ILens.installer.yaml') {
        $content = $content -replace "/releases/download/v$version/ILens-windows-x64\.zip", "/releases/download/v$next/ILens-windows-x64.zip"
        $content = $content -replace '(?m)^    InstallerSha256: [0-9a-fA-F]{64}(\r?)$', ('    InstallerSha256: ' + $zeros + '$1')
        if ($content -notmatch "/releases/download/v$next/ILens-windows-x64\.zip") {
            Stop-Run 2 "[FAILED] winget/$name names no download of v$next after the bump. Nothing was pushed. $undoBump"
        }
    }
    if ($content -notmatch "(?m)^PackageVersion: $next\r?$") {
        Stop-Run 2 "[FAILED] winget/$name does not name PackageVersion $next after the bump. Nothing was pushed. $undoBump"
    }
    Set-Content -LiteralPath $path -Value $content -NoNewline
}
Invoke-Git add winget/ | Out-Null

# 3. One release commit holding the tree as it is, and its tag. The messages go
#    through files, since the bullets hold backticks and quotes.
$treeBefore = Invoke-Git write-tree
$messageFile = New-TemporaryFile
$tagFile = New-TemporaryFile
Set-Content -LiteralPath $messageFile -Value $commitMessage -Encoding utf8 -NoNewline
Set-Content -LiteralPath $tagFile -Value $tagMessage -Encoding utf8 -NoNewline
$headBefore = Invoke-Git rev-parse HEAD
Write-Host "Squashing; the commit before the squash is $headBefore."

$done = [System.Collections.Generic.List[string]]::new()
$left = [System.Collections.Generic.List[string]]::new()
function Stop-AfterSquash([string]$message) {
    Write-Host "[FAILED] $message"
    Write-Host 'Done:'
    $done | ForEach-Object { Write-Host "  $_" }
    Write-Host 'Left to do by hand, in this order:'
    $left | ForEach-Object { Write-Host "  $_" }
    exit 3
}
# From the reset on, an error that no step catches ends the run with the lists,
# never with the exit code of a check that changed nothing.
$squashing = $false
trap {
    if ($squashing) { Stop-AfterSquash "Unexpected error: $_" }
    Write-Host "[FAILED] Unexpected error: $_"
    exit 2
}

$squashing = $true
Invoke-Git reset --soft "v$previous" | Out-Null
$commitOutput = & git commit -q --cleanup=whitespace -F $messageFile 2>&1
if ($LASTEXITCODE -ne 0) {
    $left.Add("Put the commits back with git reset --soft $headBefore, which keeps the tree as it is.")
    Stop-AfterSquash "git commit failed (exit $LASTEXITCODE): $commitOutput"
}
$done.Add("The release commit replaces the commits since v$previous; the commit before it was $headBefore.")
$left.Add("git tag -a v$version -F <file with the tag message>")
$left.Add("Compress-Archive -Path Build\dist\* -DestinationPath Build\ILens-windows-x64.zip -Force")
$left.Add("git push origin HEAD:refs/heads/main; git push origin v$version")
$left.Add("gh release create v$version Build/ILens-windows-x64.zip --title ""ILens $version"" --notes-from-tag")
$left.Add('pwsh -NoProfile -File field-test.ps1 -Released')

if ((Invoke-Git rev-parse 'HEAD^{tree}') -ne $treeBefore) { Stop-AfterSquash 'The release commit does not hold the tree from before the squash.' }
if (Invoke-Git status --porcelain) { Stop-AfterSquash 'The working tree is not clean after the release commit.' }
if ([int](Invoke-Git rev-list --count "v$previous..HEAD") -ne 1) { Stop-AfterSquash "More than one commit stands after v$previous." }

# By default git tag drops lines that begin with #, which a bullet can.
& git tag -a --cleanup=whitespace "v$version" -F $tagFile
if ($LASTEXITCODE -ne 0) { Stop-AfterSquash "git tag failed (exit $LASTEXITCODE)." }
$done.Add("Tagged v$version.")
$left.RemoveAt(0)
Remove-Item -LiteralPath $messageFile, $tagFile

# 4. The ZIP keeps one name across releases: the install script downloads
#    releases/latest/download/ILens-windows-x64.zip, which GitHub matches by name.
$zip = Join-Path $repoRoot 'Build/ILens-windows-x64.zip'
try {
    Compress-Archive -Path (Join-Path $repoRoot 'Build/dist/*') -DestinationPath $zip -Force
} catch {
    Stop-AfterSquash "Building the ZIP failed: $_"
}
$done.Add('Built Build/ILens-windows-x64.zip.')
$left.RemoveAt(0)

# The last look before anything leaves this machine: the tree and the messages
# as they will be pushed.
$clean = Test-NoCredentials @{
    'the release commit message' = (Invoke-Git log -1 --format=%B | Out-String)
    'the tag message' = (Invoke-Git tag -l --format='%(contents)' "v$version" | Out-String)
}
if (-not $clean) {
    $left.Clear()
    $left.Add("Undo the release commit, the tag and the version bumps, which the next run makes again: git tag -d v$version; git reset --hard $headStart")
    $left.Add('Then remove each credential, revoke any that was committed, commit, and run the script again.')
    Stop-AfterSquash 'Nothing was pushed: a credential stands in what the push would publish.'
}

$push = & git push origin HEAD:refs/heads/main 2>&1
if ($LASTEXITCODE -ne 0) { Stop-AfterSquash "Pushing main failed: $push" }
$push = & git push origin "v$version" 2>&1
if ($LASTEXITCODE -ne 0) {
    $left[0] = "git push origin v$version"
    Stop-AfterSquash "Pushing the tag failed: $push"
}
$done.Add("Pushed main and v$version.")
$left.RemoveAt(0)

# 5. The release page, with the tag's message as its text.
& gh release create "v$version" $zip --repo $repo --title "ILens $version" --notes-from-tag | Out-Host
if ($LASTEXITCODE -ne 0) { Stop-AfterSquash "gh release create failed (exit $LASTEXITCODE)." }
$done.Add("Created the GitHub release v$version.")
$left.RemoveAt(0)

$warnings = [System.Collections.Generic.List[string]]::new()
& pwsh -NoProfile -File (Join-Path $repoRoot 'field-test.ps1') -Released | Out-Host
if ($LASTEXITCODE -ne 0) { $warnings.Add("field-test.ps1 -Released failed (exit $LASTEXITCODE): run it again.") }

# 6. Best effort from here on: the release is live.
$runLine = $null
& gh workflow run cross-platform.yml --repo $repo --ref "v$version" | Out-Host
if ($LASTEXITCODE -ne 0) {
    $warnings.Add("Starting the cross-platform workflow failed: gh workflow run cross-platform.yml --ref v$version")
} else {
    # The list can show the run before it for some seconds.
    $releaseCommit = Invoke-Git rev-parse HEAD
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

$zipUrl = "https://github.com/$repo/releases/download/v$version/ILens-windows-x64.zip"
$wingetLine = $null
if (-not (Get-Command wingetcreate -ErrorAction SilentlyContinue)) {
    $warnings.Add("wingetcreate is not installed (winget install Microsoft.WingetCreate). Submit by hand: wingetcreate update --urls $zipUrl --version $version --submit Tadis.ILens")
} else {
    $token = Get-GhToken
    if (-not $token) {
        $warnings.Add("gh printed no token for wingetcreate. Submit by hand: wingetcreate update --urls $zipUrl --version $version --submit Tadis.ILens")
    } else {
        $env:WINGET_CREATE_GITHUB_TOKEN = $token
        # Shown as it comes: should wingetcreate refuse the token and ask for a
        # sign-in, its prompt has to reach the console.
        try {
            & wingetcreate update --urls $zipUrl --version $version --submit Tadis.ILens 2>&1 | Tee-Object -Variable winget | Out-Host
            $wingetExit = $LASTEXITCODE
        } finally {
            Remove-Item Env:WINGET_CREATE_GITHUB_TOKEN -ErrorAction SilentlyContinue
            $token = $null
        }
        if ($wingetExit -ne 0) {
            $warnings.Add("wingetcreate failed (exit $wingetExit). Submit by hand: wingetcreate update --urls $zipUrl --version $version --submit Tadis.ILens")
        } else {
            $pr = ($winget | Select-String -Pattern 'https://github\.com/microsoft/winget-pkgs/pull/\d+' | Select-Object -First 1).Matches.Value
            $wingetLine = if ($pr) { "Winget pull request: $pr" } else { 'Winget: wingetcreate exited 0 but printed no pull request link.' }
        }
    }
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

# Report.
$url = (& gh release view "v$version" --repo $repo --json url --jq .url 2>$null | Out-String).Trim()
$stars = (& gh api "repos/$repo" --jq .stargazers_count 2>$null | Out-String).Trim()
$owner = $repo.Split('/')[0]
try {
    $issues = & gh issue list --repo $repo --state all --limit 1000 --json author 2>$null | ConvertFrom-Json
    $byOthers = @($issues | Where-Object { $_.author.login -ne $owner }).Count
} catch { $byOthers = '?' }

Write-Host ''
Write-Host "Released ILens ${version}: $url"
Write-Host "Local state: $(Invoke-Git log -1 --oneline)"
Write-Host "Open the release page in a browser and check that the ZIP downloads."
if ($runLine) { Write-Host $runLine }
if ($wingetLine) { Write-Host $wingetLine }
Write-Host $updatesLine
Write-Host "Reach: $stars star(s), $byOthers issue(s) opened by others."
if ($warnings.Count -gt 0) {
    Write-Host ''
    Write-Host "[WARN] $($warnings.Count) best-effort step(s) did not complete:"
    $warnings | ForEach-Object { Write-Host "  $_" }
}
Write-Host ''
Write-Host "Left: once winget lists version $version, install it here with winget upgrade --id Tadis.ILens --force."
exit 0
