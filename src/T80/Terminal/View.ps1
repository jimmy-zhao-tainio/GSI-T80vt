# Session-local commands. The client sends resolved paths over the private
# pipe and waits for the terminal to anchor this batch before the next prompt.
function global:Send-T80View {
    param([string[]]$Files, [bool]$Inspect, [switch]$Listing, [string[]]$Names, [bool[]]$Directories, [byte]$Action)
    if (!$Files.Count) { return }
    $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', '__PIPE__', [IO.Pipes.PipeDirection]::InOut)
    try {
        $pipe.Connect(3000)
        $writer = [IO.BinaryWriter]::new($pipe, [Text.Encoding]::UTF8, $true)
        if ($Action) { $writer.Write($Action) }
        elseif ($Listing) { $writer.Write([byte]76) }
        else { $writer.Write($Inspect) }
        $writer.Write([int]$Files.Count)
        for ($i=0; $i -lt $Files.Count; $i++) {
            $bytes = [Text.Encoding]::UTF8.GetBytes($Files[$i])
            $writer.Write([int]$bytes.Length)
            $writer.Write($bytes)
            if ($Listing) {
                $writer.Write($Directories[$i])
                $bytes = [Text.Encoding]::UTF8.GetBytes($Names[$i])
                $writer.Write([int]$bytes.Length)
                $writer.Write($bytes)
            }
        }
        $writer.Flush()
        # The window may still be draining earlier output. Mark the exact
        # insertion point in that stream before the shell redraws its prompt.
        $reader = [IO.BinaryReader]::new($pipe, [Text.Encoding]::ASCII, $true)
        $token = $reader.ReadBytes(6)
        if ($token.Length -ne 6) { throw 'T80 did not accept this batch.' }
        if ([Console]::CursorLeft -ne 0) { [Console]::WriteLine() }
        [Console]::Write([Text.Encoding]::ASCII.GetString($token))
        try {
            if ($pipe.ReadByte() -ne 1) {
                if ($Action -eq 70) { throw 'T80 could not run the Lisp file.' }
                if ($Action -eq 80) { throw 'T80 could not open the Lisp prompt.' }
                throw 'T80 could not display this batch.'
            }
        } finally { [Console]::Write([string][char]13 + '      ' + [char]13) }
    } finally { $pipe.Dispose() }
}

function global:Edit-T80 {
    [CmdletBinding()]
    param([Parameter(Position=0)][string]$Path)
    if (!$Path) { Send-T80View -Files $PWD.ProviderPath -Action 78 }
    else { Send-T80View -Files $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path) -Action 69 }
}
if (!(Get-Command vi -ErrorAction Ignore)) { Set-Alias vi Edit-T80 -Scope Global }
if (!(Get-Command vim -ErrorAction Ignore)) { Set-Alias vim Edit-T80 -Scope Global }

function global:Invoke-T80Lisp {
    [CmdletBinding()]
    param([Parameter(Position=0)][ValidateNotNullOrEmpty()][string]$Path)
    if (!$PSBoundParameters.ContainsKey('Path')) {
        if ($PWD.Provider.Name -ne 'FileSystem') { throw 'The Lisp prompt needs a filesystem directory.' }
        Send-T80View -Files $PWD.ProviderPath -Action 80
        return
    }
    $provider = $drive = $null
    $literal = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path, [ref]$provider, [ref]$drive)
    if ($provider.Name -ne 'FileSystem') { throw "Expected a file: $Path" }
    $file = Get-Item -LiteralPath $literal -Force -ErrorAction Stop
    if ($file -isnot [IO.FileInfo]) { throw "Expected a file: $Path" }
    Send-T80View -Files $file.FullName -Action 70
}
if (!(Get-Command lisp -ErrorAction Ignore)) { Set-Alias lisp Invoke-T80Lisp -Scope Global }

function global:view {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory, Position=0, ValueFromPipeline, ValueFromRemainingArguments)]
        [object[]]$Path,
        [switch]$FullScreen
    )
    begin { $files = [Collections.Generic.List[string]]::new() }
    process {
        foreach ($p in $Path) {
            if ($p -is [IO.FileInfo]) { $items = $p }
            else {
                # Windows PowerShell can add backticks to a relative literal
                # when the working directory itself contains brackets.
                $literal = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($p)
                if (Test-Path -LiteralPath $literal) { $items = Get-Item -LiteralPath $literal -Force -ErrorAction Stop }
                else { $items = Get-Item -Path $p -ErrorAction Stop }
            }
            foreach ($item in $items) {
                if ($item -isnot [IO.FileInfo]) { throw "Expected a file: $item" }
                if ($files.Count -ge 32) { throw 'Gallery limit exceeded (32 files).' }
                $files.Add($item.FullName)
            }
        }
    }
    end { Send-T80View -Files $files.ToArray() -Inspect $FullScreen.IsPresent }
}

function global:inspect {
    [CmdletBinding()]
    param([Parameter(Mandatory, Position=0, ValueFromPipeline, ValueFromRemainingArguments)]
        [object[]]$Path)
    begin { $batch = [Collections.Generic.List[object]]::new() }
    process {
        foreach ($p in $Path) {
            if ($batch.Count -ge 32) { throw 'Gallery limit exceeded (32 files).' }
            $batch.Add($p)
        }
    }
    end { if ($batch.Count) { view -Path $batch.ToArray() -FullScreen } }
}
