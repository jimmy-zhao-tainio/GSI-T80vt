# Only the interactive line reader opts a direct filesystem listing into links.
# Aliases and Get-ChildItem remain unchanged for scripts, pipelines and redirects.
function global:ConvertTo-T80ListingCommand([string]$Line) {
    $tokens = $errors = $null
    $ast = [Management.Automation.Language.Parser]::ParseInput($Line, [ref]$tokens, [ref]$errors)
    if ($errors.Count -or !$ast.EndBlock.Unnamed -or $ast.EndBlock.Statements.Count -ne 1 -or
        $ast.ParamBlock -or $ast.EndBlock.Traps.Count -or $ast.UsingStatements.Count) { return $Line }
    $p = $ast.EndBlock.Statements[0]
    if ($p -isnot [Management.Automation.Language.PipelineAst] -or
        $p.PipelineElements.Count -ne 1 -or $p.Background) { return $Line }
    $c = $p.PipelineElements[0]
    if ($c -isnot [Management.Automation.Language.CommandAst] -or
        $c.InvocationOperator -ne 'Unknown' -or $c.Redirections.Count) { return $Line }
    $name = $c.GetCommandName()
    if ($name -notin 'dir','ls','gci','Get-ChildItem' -or $tokens.Text -contains '--%') { return $Line }
    $lookup = $ExecutionContext.InvokeCommand
    $resolved = $lookup.GetCommand($name, 'All')
    if ($resolved -is [Management.Automation.AliasInfo]) {
        $resolved = $lookup.GetCommand($resolved.Definition, 'All')
    }
    if ($resolved.ImplementingType.FullName -ne 'Microsoft.PowerShell.Commands.GetChildItemCommand') { return $Line }
    $Line.Insert($c.Extent.EndOffset, ' | Out-T80Listing')
}

function global:Out-T80Listing {
    [CmdletBinding()]
    param([Parameter(ValueFromPipeline)] [object]$Entry)
    begin {
        $paths = [Collections.Generic.List[string]]::new()
        $labels = [Collections.Generic.List[string]]::new()
        $flags = [Collections.Generic.List[bool]]::new()
        $batch = [Math]::Max(1, [Math]::Min([Console]::WindowHeight - 2, 128))
        function Flush-T80Rows {
            if (!$paths.Count) { return }
            # Windows PowerShell's Console.WriteLine encodes through the OEM code page.
            $Host.UI.WriteLine([string]::Join([Environment]::NewLine, $labels.ToArray()))
            try { Send-T80View -Files $paths.ToArray() -Listing -Names $labels.ToArray() -Directories $flags.ToArray() }
            catch { } # The plain listing is still usable if the link channel closes.
            $paths.Clear()
            $labels.Clear()
            $flags.Clear()
        }
    }
    process {
        if ($Entry -is [IO.DirectoryInfo] -or $Entry -is [IO.FileInfo]) {
            $directory = $Entry -is [IO.DirectoryInfo]
            $name = $Entry.Name -replace '[\x00-\x1f\x7f-\x9f]', '?'
            $suffix = if ($directory) { '\' } else { '' }
            $limit = [Math]::Max(0, [Console]::BufferWidth - 1 - $suffix.Length)
            # Charge at most two columns per non-ASCII element and never cut a surrogate pair.
            if ($name.Length * 2 -gt $limit) {
                $enumerator = [Globalization.StringInfo]::GetTextElementEnumerator($name)
                $width = $cut = 0
                while ($enumerator.MoveNext()) {
                    $s = $enumerator.GetTextElement()
                    if ([int]$s[0] -lt 128) { $width++ } else { $width += 2 }
                    if ($width -le $limit - 3) { $cut = $enumerator.ElementIndex + $s.Length }
                    if ($width -gt $limit) {
                        $name = $name.Substring(0, $cut) + '...'.Substring(0, [Math]::Min(3, $limit))
                        break
                    }
                }
            }
            $paths.Add($Entry.FullName)
            $flags.Add($directory)
            $labels.Add($name + $suffix)
            if ($paths.Count -ge $batch) { Flush-T80Rows }
        } else {
            Flush-T80Rows
            $Entry
        }
    }
    end { Flush-T80Rows }
}

function global:Receive-T80Directory([byte]$Kind = 68) {
    $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', '__PIPE__', [IO.Pipes.PipeDirection]::InOut)
    try {
        $pipe.Connect(500)
        $pipe.WriteByte($Kind)
        $r = [IO.BinaryReader]::new($pipe)
        $n = $r.ReadInt32()
        if ($n -gt 0 -and $n -le 131072) { [Text.Encoding]::UTF8.GetString($r.ReadBytes($n)) }
    } finally { $pipe.Dispose() }
}

if (!(Get-Module PSReadLine)) { Import-Module PSReadLine -ErrorAction SilentlyContinue }
if (Test-Path Function:PSConsoleHostReadLine) {
    $global:T80ReadLine = (Get-Item Function:PSConsoleHostReadLine).ScriptBlock
    function global:PSConsoleHostReadLine {
        Set-StrictMode -Off
        try { $null = Receive-T80Directory 82 } catch { }
        try { $line = & $global:T80ReadLine }
        finally { try { $null = Receive-T80Directory 66 } catch { } }
        if (!$line) { return $line }
        ConvertTo-T80ListingCommand $line
    }
    Set-PSReadLineKeyHandler -Chord Ctrl+Shift+F12 -ScriptBlock {
        $line = ''
        $cursor = 0
        [Microsoft.PowerShell.PSConsoleReadLine]::GetBufferState([ref]$line, [ref]$cursor)
        try {
            $path = Receive-T80Directory
            if ($line.Length) { return }
            if ($path -and (Test-Path -LiteralPath $path -PathType Container)) {
                Microsoft.PowerShell.Management\Set-Location -LiteralPath $path -ErrorAction Stop
                # PSReadLine 2.0 redraws through the OEM encoder and would
                # replace the path with question marks before VGA sees it.
                $saved = [Console]::OutputEncoding
                try {
                    [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
                    [Microsoft.PowerShell.PSConsoleReadLine]::InvokePrompt()
                } finally { [Console]::OutputEncoding = $saved }
            }
        } catch { }
    }
}
