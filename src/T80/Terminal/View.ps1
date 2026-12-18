# Session-local commands. The client sends resolved paths over the private
# pipe and waits for the terminal to anchor this batch before the next prompt.
function global:Send-T80View {
    param([string[]]$Files, [bool]$Inspect, [switch]$Listing, [string[]]$Names, [bool[]]$Directories, [string]$At, [byte]$Edit)
    if (!$Files.Count) { return }
    if ($At -and ($Files.Count -ne 1 -or [IO.Path]::GetExtension($Files[0]) -ne '.gsi')) {
        throw 'An address needs one GSI workspace.'
    }
    $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', '__PIPE__', [IO.Pipes.PipeDirection]::InOut)
    try {
        $pipe.Connect(3000)
        $writer = [IO.BinaryWriter]::new($pipe, [Text.Encoding]::UTF8, $true)
        if ($Edit) { $writer.Write($Edit) }
        elseif ($Listing) { $writer.Write([byte]76) }
        elseif ($At) { $writer.Write([byte](80 + [int]$Inspect)) }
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
        if ($At) {
            $bytes = [Text.Encoding]::UTF8.GetBytes($At)
            $writer.Write([int]$bytes.Length)
            $writer.Write($bytes)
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
            if ($pipe.ReadByte() -ne 1) { throw 'T80 could not display this batch.' }
        } finally { [Console]::Write([string][char]13 + '      ' + [char]13) }
    } finally { $pipe.Dispose() }
}

function global:Edit-T80 {
    [CmdletBinding()]
    param([Parameter(Position=0)][string]$Path)
    if (!$Path) { Send-T80View -Files $PWD.ProviderPath -Edit 78 }
    else { Send-T80View -Files $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path) -Edit 69 }
}
if (!(Get-Command vi -ErrorAction Ignore)) { Set-Alias vi Edit-T80 -Scope Global }
if (!(Get-Command vim -ErrorAction Ignore)) { Set-Alias vim Edit-T80 -Scope Global }

function global:view {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory, Position=0, ValueFromPipeline, ValueFromRemainingArguments)]
        [object[]]$Path,
        [switch]$FullScreen, [string]$At
    )
    begin { $files = [Collections.Generic.List[string]]::new() }
    process {
        foreach ($p in $Path) {
            if ($p -is [IO.FileInfo]) { $items = $p }
            elseif (Test-Path -LiteralPath $p) { $items = Get-Item -LiteralPath $p -Force }
            else { $items = Get-Item -Path $p -ErrorAction Stop }
            foreach ($item in $items) {
                if ($item -isnot [IO.FileInfo]) { throw "Expected a file: $item" }
                if ($files.Count -ge 32) { throw 'Gallery limit exceeded (32 files).' }
                $files.Add($item.FullName)
            }
        }
    }
    end { Send-T80View -Files $files.ToArray() -Inspect $FullScreen.IsPresent -At $At }
}

function global:inspect {
    [CmdletBinding()]
    param([Parameter(Mandatory, Position=0, ValueFromPipeline, ValueFromRemainingArguments)]
        [object[]]$Path, [string]$At)
    begin { $batch = [Collections.Generic.List[object]]::new() }
    process {
        foreach ($p in $Path) {
            if ($batch.Count -ge 32) { throw 'Gallery limit exceeded (32 files).' }
            $batch.Add($p)
        }
    }
    end { if ($batch.Count) { view -Path $batch.ToArray() -FullScreen -At $At } }
}
