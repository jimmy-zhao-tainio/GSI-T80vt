# Explicitly bind one PowerShell session to one already-open Codex thread.
param(
    [Parameter(Mandatory)][guid]$Thread,
    [string]$Codex = 'codex.exe'
)

$exe = (Get-Command -Name $Codex -CommandType Application, ExternalScript -ErrorAction Stop | Select-Object -First 1).Source
$target = $Thread.ToString()
$prior = Get-Command ai -ErrorAction SilentlyContinue
if ($prior -and ($prior.CommandType -ne 'Function' -or $prior.Definition -notlike '*# T80 shell link*')) {
    throw 'The command ai is already in use.'
}
$send = {
    # T80 shell link
    # PowerShell passes "good, this" as one array when typed unquoted.
    # Render each comma list before joining the rest of the sentence.
    $message = ($args | ForEach-Object { $_ -join ', ' }) -join ' '
    if ([string]::IsNullOrWhiteSpace($message)) { return }
    # Success prints a queue receipt. Leave diagnostics on the error stream.
    $receipt = & $exe queue --thread $target --message $message
    if ($LASTEXITCODE -ne 0) {
        $receipt
        Write-Error "Codex queue failed (exit $LASTEXITCODE)."
    }
}.GetNewClosure()
Set-Item Function:global:ai -Value $send

# A reply is a comment followed by a chord, never a submitted command.
# Leave an existing binding alone. In that case the operator can use a
# normal PowerShell comment and Enter instead.
if (!(Get-Command Set-PSReadLineKeyHandler -ListImported -ErrorAction SilentlyContinue)) { return }
if ((Get-PSReadLineKeyHandler -Bound).Key -match '^(Ctrl\+Shift|Shift\+Ctrl)\+F11$') { return }
Set-PSReadLineKeyHandler -Chord Ctrl+Shift+F11 -BriefDescription T80Reply -ScriptBlock {
    $line = ''
    $pos = 0
    [Microsoft.PowerShell.PSConsoleReadLine]::GetBufferState([ref]$line, [ref]$pos)
    if (!$line.StartsWith('# ') -or $pos -ne $line.Length -or $line -match '[\x00-\x1f\x7f-\x9f]') { return }
    [Microsoft.PowerShell.PSConsoleReadLine]::RevertLine()
    [Microsoft.PowerShell.PSConsoleReadLine]::AcceptLine()
    $y = [Math]::Max(0, [Console]::CursorTop - 1)
    [Console]::SetCursorPosition(0, $y)
    [Console]::Write(' ' * ([Console]::BufferWidth - 1))
    [Console]::SetCursorPosition(0, $y)
    $Host.UI.WriteLine($line.Substring(2))
}
