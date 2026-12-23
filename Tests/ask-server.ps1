# Asks an ILens server one tool call, or a series of them, over MCP and prints
# the answers as the server gave them. For checking a change or measuring on the
# working tree's build without running the whole suite and without installing
# the build.
#
# Without -ILensExe it builds Core (Release) first and asks that build output,
# so the answer comes from the working tree as it stands. It builds no test
# fixture: those under Build/bin/Tests/Debug/net10.0 are as Tests/run-test.ps1
# last built them. Relative paths, in -AllowRoot and in a call's arguments, are
# taken from the current directory.
#
# The answers go to the output, as UTF-8 where a shell or another program redirects
# it, and what the build prints goes to the error output, so that a saved output
# holds the answers alone. Only a run that ends with exit code 2 adds a line to it,
# [SETUP] or [FAIL], that says why, and after a [FAIL] the server's log. A PowerShell
# session calls the script directly, since one that starts a pwsh for it can read the
# UTF-8 in its console's code page.
#
# Modes (exactly one):
#   -Tool <name> [-Arguments <hashtable or JSON object>]
#                      One call. Prints the answer text and nothing else.
#   -CallsFile <path>  A JSON array of calls, [{ "name": ..., "arguments": {...} }, ...],
#                      asked of one server process, in order. Each answer follows
#                      a line naming its call and how long it took.
#   -ToolList          No call. Prints the size of each tool in the tool list a
#                      client receives, and the total, counted as
#                      Tests/ToolSchemaTests.cs counts toward its ceiling: name,
#                      description and raw input schema.
#   -ToolParameters    No call. Prints each tool's parameters as the tool list
#                      declares them: a parameter's schema without its description,
#                      and whether the tool requires it.
#
# Options:
#   -AllowRoot <dir>[,<dir>...]
#                      The directories the server may read assemblies from. Without
#                      it the server may read none: -ToolList and -ToolParameters
#                      need none, and a call that names an assembly gets the
#                      server's error that no allowed root is configured.
#   -ServerArgument <arg>[,<arg>...]
#                      Further startup arguments for the server, each option and each
#                      value an entry of its own: -ServerArgument '--max-total-size', '64'.
#   -Memory            After each answer, a line with the server's private bytes,
#                      the figure its memory budget is measured on.
#   -ServerLog <path>  Writes the server's stderr there, which names every
#                      assembly it loads and closes. Dropped otherwise.
#   -TimeoutSeconds <n>
#                      Gives up when an answer takes longer, and ends the server.
#                      Without it the script waits as long as the server takes.
#   -ILensExe <path>   Asks exactly that executable, with no build.
#
# Example:
#   Tests/ask-server.ps1 -AllowRoot Build/bin/Tests/Debug/net10.0 -Tool find_types `
#       -Arguments @{ assembly = 'Build/bin/Tests/Debug/net10.0/CallShapes.dll' }
#
# Exit codes: 0 = every call was answered, 1 = a tool answered with an error,
# 2 = anything else: usage, build, a server that did not start, stopped answering
# or took longer than -TimeoutSeconds, or an error of this script. An unknown
# option, a value without an option or a value of the wrong kind ends the script
# with 2 as well; an option given without its value fails PowerShell's binding
# before the script runs, which ends it with PowerShell's message and exit 1.
#
# Output cut short, by Select-Object -First or by Bash's head after pwsh, changes
# only what is shown: every call is still asked, the server log written, and the
# exit code is that of the whole run.

# PowerShell's binding fails before the script's first statement, and pwsh -File then
# ends with 1, which a caller would read as a tool's error answer. So no parameter binds
# by position, an argument no parameter takes lands in $Unbound, and -TimeoutSeconds is
# checked below, where the script can end with 2.
[CmdletBinding(PositionalBinding = $false)]
param(
    # Not mandatory: PowerShell asks for a missing mandatory value, and a session that
    # runs this script from a shell whose input stays open waits until its command is cut off.
    [string[]]$AllowRoot,
    [string[]]$ServerArgument,
    [string]$Tool,
    $Arguments,
    [string]$CallsFile,
    [switch]$ToolList,
    [switch]$ToolParameters,
    [switch]$Memory,
    [string]$ServerLog,
    $TimeoutSeconds = 0,
    [string]$ILensExe,
    [Parameter(ValueFromRemainingArguments)][object[]]$Unbound
)

$ErrorActionPreference = 'Stop'
# The dotnet build exit code is inspected via $LASTEXITCODE and mapped to this
# script's own exit codes below — a non-zero native exit must not throw.
$PSNativeCommandUseErrorActionPreference = $false
# PowerShell writes a redirected output in the console's code page, such as 850, which
# has no arrow and which a reader of UTF-8 cannot decode. A writer of its own gives the
# process UTF-8, where [Console]::OutputEncoding would change the code page of the
# console it shares with the shell that runs it, also for what that shell runs after it.
# Not in a background job, whose process speaks PowerShell's own protocol over its
# output: its host is not the ConsoleHost. PowerShell takes the writer up at its first
# write, so it does not reach a process that has written something before.
if ($Host.Name -eq 'ConsoleHost' -and [Console]::IsOutputRedirected) {
    $utf8Output = [System.IO.StreamWriter]::new([Console]::OpenStandardOutput(), [System.Text.UTF8Encoding]::new($false))
    $utf8Output.AutoFlush = $true
    [Console]::SetOut($utf8Output)
}
# An error nothing below handles ends the script with 2. PowerShell's own exit
# code for it is 1, which a caller would read as a tool's error answer.
# Output cut short by the caller, as by Select-Object -First, stops the script at
# its next write with a PipelineStoppedException, which no catch block sees. A
# trap's continue goes on after the statement of the trap's own block that holds
# the write: here the try below, whose finally block ends the server, and what
# follows a write there only writes lines the cut drops; the loop over the calls
# has a trap of its own, so that every call is still asked. A write therefore
# stands in a block with such a trap or last in a block inside it. Ctrl+C raises
# the same exception but sets $PSCmdlet.Stopping, which both traps pass on, so it
# ends the script, which runs only its finally blocks then. break on a cut, a trap
# for that type alone with an empty body, or a trap in a function that writes the
# line would end the calling script without a word.
trap {
    if ($_.Exception -is [System.Management.Automation.PipelineStoppedException] -and -not $PSCmdlet.Stopping) { continue }
    Write-Host "[SETUP] $($_.Exception.Message)"
    exit 2
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path

# Whether it was given, since a lone value such as '' or 0 tests as false.
if ($PSBoundParameters.ContainsKey('Unbound')) {
    Write-Host "[SETUP] No option takes $(@($Unbound | ForEach-Object { "'$_'" }) -join ', ')."
    exit 2
}
# A whole number only: [int] in the param block rounded 1.5 to 2 and read 0.4 as 0, which
# means no limit.
$number = 0
if (-not [int]::TryParse([string]$TimeoutSeconds, [System.Globalization.NumberStyles]::Integer, [cultureinfo]::InvariantCulture, [ref]$number)) {
    Write-Host "[SETUP] -TimeoutSeconds takes a whole number, not $TimeoutSeconds."
    exit 2
}
$TimeoutSeconds = $number

if (@($Tool, $CallsFile, $ToolList.IsPresent, $ToolParameters.IsPresent | Where-Object { $_ }).Count -ne 1) {
    Write-Host "[SETUP] Give exactly one of -Tool, -CallsFile, -ToolList and -ToolParameters."
    exit 2
}

$calls = @()
if ($Tool) {
    if ($Arguments -is [string]) { $Arguments = $Arguments | ConvertFrom-Json -AsHashtable }
    $calls = @(@{ name = $Tool; arguments = $Arguments })
}
elseif ($CallsFile) {
    if (-not (Test-Path $CallsFile)) {
        Write-Host "[SETUP] Calls file not found: $CallsFile"
        exit 2
    }
    $calls = @(Get-Content $CallsFile -Raw | ConvertFrom-Json -AsHashtable)
}

if (-not $ILensExe) {
    # Everything the build prints goes to the error output, since pwsh -File writes
    # the host's lines to the same output as the answers.
    [Console]::Error.WriteLine('Building Core (Release)...')
    dotnet build (Join-Path $repoRoot 'Core' 'Core.csproj') -c Release -v q | ForEach-Object { [Console]::Error.WriteLine($_) }
    if ($LASTEXITCODE -ne 0) {
        Write-Host "[SETUP] Core build failed."
        exit 2
    }
    $found = Get-ChildItem (Join-Path $repoRoot 'Build' 'bin' 'Core' 'Release') -Recurse -Filter 'ILens.exe' -ErrorAction SilentlyContinue
    $ILensExe = $found | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1 -ExpandProperty FullName
}

if (-not $ILensExe -or -not (Test-Path $ILensExe)) {
    Write-Host "[SETUP] ILens executable not found: $ILensExe"
    exit 2
}
$ILensExe = (Resolve-Path $ILensExe).Path

$psi = [System.Diagnostics.ProcessStartInfo]::new($ILensExe)
foreach ($root in $AllowRoot) {
    $psi.ArgumentList.Add('--allow-root')
    $psi.ArgumentList.Add($root)
}
foreach ($argument in $ServerArgument) {
    $psi.ArgumentList.Add($argument)
}
$psi.WorkingDirectory       = $PWD.ProviderPath
$psi.RedirectStandardInput  = $true
$psi.RedirectStandardOutput = $true
$psi.RedirectStandardError  = $true
$psi.UseShellExecute        = $false
$psi.StandardInputEncoding  = [System.Text.UTF8Encoding]::new($false)
$psi.StandardOutputEncoding = [System.Text.UTF8Encoding]::new($false)

$proc = [System.Diagnostics.Process]::Start($psi)
# Read stderr as it comes: the server logs there, and a pipe nobody reads fills
# up and blocks it.
$stderr = $proc.StandardError.ReadToEndAsync()

# ILens speaks MCP JSON-RPC 2.0 over stdio: one JSON object per line.
function Send-Message([hashtable]$message) {
    $proc.StandardInput.Write(($message | ConvertTo-Json -Depth 20 -Compress) + "`n")
    $proc.StandardInput.Flush()
}

# Reads up to the response to request $id and returns it as a JsonElement, so
# that an answer's text and a schema's raw text arrive exactly as sent. What
# else the server writes, such as a notification, is passed over.
function Receive-Response([int]$id) {
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    # A stop or an error while the answer is awaited leaves this set, and the finally
    # block below then kills the server rather than letting it end the call in flight.
    $script:awaitingAnswer = $true
    while ($true) {
        $read = $proc.StandardOutput.ReadLineAsync()
        # Waits in slices, since a stop, as by Ctrl+C, takes effect only between two
        # statements: one wait for the whole answer holds the stop until the answer comes.
        do {
            if ($TimeoutSeconds -gt 0 -and [DateTime]::UtcNow -ge $deadline) {
                throw "The server did not answer request $id within $TimeoutSeconds seconds."
            }
        } until ($read.Wait(200))
        $line = $read.GetAwaiter().GetResult()
        if ($null -eq $line) { throw "The server closed its output before answering request $id." }
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        $message = [System.Text.Json.JsonDocument]::Parse($line).RootElement
        $messageId = [System.Text.Json.JsonElement]::new()
        if ($message.TryGetProperty('id', [ref]$messageId) -and
            $messageId.ValueKind -eq [System.Text.Json.JsonValueKind]::Number -and
            $messageId.GetInt32() -eq $id) {
            $script:awaitingAnswer = $false
            return $message
        }
    }
}

function Get-RpcError([System.Text.Json.JsonElement]$response) {
    $rpcError = [System.Text.Json.JsonElement]::new()
    if (-not $response.TryGetProperty('error', [ref]$rpcError)) { return $null }
    return "MCP error $($rpcError.GetProperty('code').GetInt32()): $($rpcError.GetProperty('message').GetString())"
}

$toolFailed = $false
$problem = $null
$awaitingAnswer = $false
try {
    Send-Message @{ jsonrpc = '2.0'; id = 1; method = 'initialize'; params = @{
        protocolVersion = '2025-06-18'; capabilities = @{}; clientInfo = @{ name = 'ask-server'; version = '1' } } }
    $rejected = Get-RpcError (Receive-Response 1)
    if ($rejected) { throw "The server rejected initialize. $rejected" }
    Send-Message @{ jsonrpc = '2.0'; method = 'notifications/initialized' }

    if ($ToolList) {
        Send-Message @{ jsonrpc = '2.0'; id = 2; method = 'tools/list' }
        $total = 0
        foreach ($entry in (Receive-Response 2).GetProperty('result').GetProperty('tools').EnumerateArray()) {
            $name = $entry.GetProperty('name').GetString()
            # A tool without a description counts 0 for it, as in the test.
            $description = [System.Text.Json.JsonElement]::new()
            $descriptionLength = 0
            if ($entry.TryGetProperty('description', [ref]$description)) {
                $descriptionLength = ([string]$description.GetString()).Length
            }
            $size = $name.Length + $descriptionLength + $entry.GetProperty('inputSchema').GetRawText().Length
            $total += $size
            '{0,-28} {1,6}  (description {2})' -f $name, $size, $descriptionLength
        }
        "total $total"
    }

    if ($ToolParameters) {
        Send-Message @{ jsonrpc = '2.0'; id = 2; method = 'tools/list' }
        foreach ($entry in (Receive-Response 2).GetProperty('result').GetProperty('tools').EnumerateArray()) {
            $entry.GetProperty('name').GetString()
            $schema = $entry.GetProperty('inputSchema')
            $required = @()
            $requiredNames = [System.Text.Json.JsonElement]::new()
            if ($schema.TryGetProperty('required', [ref]$requiredNames)) {
                $required = @($requiredNames.EnumerateArray() | ForEach-Object { $_.GetString() })
            }
            # A tool without parameters has no properties at all.
            $properties = [System.Text.Json.JsonElement]::new()
            if (-not $schema.TryGetProperty('properties', [ref]$properties)) { continue }
            foreach ($parameter in $properties.EnumerateObject()) {
                $declared = @($parameter.Value.EnumerateObject() |
                    Where-Object { $_.Name -ne 'description' } |
                    ForEach-Object { "$($_.Name)=$($_.Value.GetRawText())" }) -join '  '
                if ($parameter.Name -in $required) { $declared += '  required' }
                '  {0,-28} {1}' -f $parameter.Name, $declared
            }
        }
    }

    $id = 2
    foreach ($call in $calls) {
        # Goes on with this loop after a cut, as the comment on the trap at the top says.
        trap [System.Management.Automation.PipelineStoppedException] {
            if ($PSCmdlet.Stopping) { break }
            continue
        }
        $callArguments = $call['arguments'] ?? @{}
        $watch = [System.Diagnostics.Stopwatch]::StartNew()
        Send-Message @{ jsonrpc = '2.0'; id = $id; method = 'tools/call'; params = @{ name = $call['name']; arguments = $callArguments } }
        $response = Receive-Response $id
        $watch.Stop()

        if ($CallsFile) {
            "===== $($call['name']) $($callArguments | ConvertTo-Json -Depth 20 -Compress) ($($watch.ElapsedMilliseconds) ms)"
        }
        $rpcError = Get-RpcError $response
        if ($rpcError) {
            $toolFailed = $true
            $rpcError
        }
        else {
            $result = $response.GetProperty('result')
            $isError = [System.Text.Json.JsonElement]::new()
            if ($result.TryGetProperty('isError', [ref]$isError) -and
                $isError.ValueKind -eq [System.Text.Json.JsonValueKind]::True) {
                $toolFailed = $true
            }
            ($result.GetProperty('content').EnumerateArray() |
                Where-Object { $_.GetProperty('type').GetString() -eq 'text' } |
                ForEach-Object { $_.GetProperty('text').GetString() }) -join "`n"
        }
        if ($Memory) {
            $proc.Refresh()
            $megabytes = ($proc.PrivateMemorySize64 / 1MB).ToString('F1', [cultureinfo]::InvariantCulture)
            "===== private bytes: $megabytes MB"
        }
        $id++
    }
}
catch {
    $problem = $_.Exception.Message
}
finally {
    # A server that answers nothing, or a stop, as by Ctrl+C, in the middle of a call:
    # closing its input would let a server busy with the call hold the stop up to 10 s.
    # The kill fails only where the server has ended already.
    if ($awaitingAnswer) { try { $proc.Kill($true) } catch { } }
    else {
        try { $proc.StandardInput.Close() } catch { }
        if (-not $proc.WaitForExit(10000)) { $proc.Kill($true) }
    }
}

$log = $stderr.Result
if ($ServerLog) { Set-Content -Path $ServerLog -Value $log -Encoding utf8 -NoNewline }

if ($problem) {
    Write-Host "[FAIL] $problem"
    if ($log) { Write-Host $log.TrimEnd() }
    exit 2
}
if ($toolFailed) { exit 1 }
exit 0
