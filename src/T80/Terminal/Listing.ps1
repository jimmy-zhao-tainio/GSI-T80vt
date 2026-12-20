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
    # A plain listing can still offer the parent when there are no children.
    $here = ' -Here'
    for ($i = 1; $i -lt $c.CommandElements.Count; $i++) {
        if ($c.CommandElements[$i].Extent.Text -notin '.', '.\', './', '-Force') { $here = ''; break }
    }
    $Line.Insert($c.Extent.EndOffset, " | Out-T80Listing$here")
}

function global:Out-T80Listing {
    [CmdletBinding()]
    param([Parameter(ValueFromPipeline)] [object]$Entry, [switch]$Here)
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
        if ($Here -and $PWD.Provider.Name -eq 'FileSystem') {
            $parent = ([IO.DirectoryInfo]$PWD.ProviderPath).Parent
            if ($parent -and $PWD.Path -ne ($PWD.Drive.Name + ':\')) {
                $paths.Add($parent.FullName)
                $flags.Add($true)
                $labels.Add('..')
                if ($paths.Count -ge $batch) { Flush-T80Rows }
            }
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

function global:Receive-T80Selection([byte]$Kind = 68) {
    $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', '__PIPE__', [IO.Pipes.PipeDirection]::InOut)
    try {
        $pipe.Connect(500)
        if ($Kind -eq 82 -and $PWD.Provider.Name -eq 'FileSystem') {
            # C is a read start with the shell's current filesystem directory.
            $bytes = [Text.Encoding]::UTF8.GetBytes($PWD.ProviderPath)
            $w = [IO.BinaryWriter]::new($pipe)
            $w.Write([byte]67)
            $w.Write([int]$bytes.Length)
            $w.Write($bytes)
            $w.Flush()
        } else { $pipe.WriteByte($Kind) }
        $r = [IO.BinaryReader]::new($pipe)
        $n = $r.ReadInt32()
        if ($n -gt 0 -and $n -le 131073) { [Text.Encoding]::UTF8.GetString($r.ReadBytes($n)) }
    } finally { $pipe.Dispose() }
}

if (!(Get-Module PSReadLine)) { Import-Module PSReadLine -ErrorAction SilentlyContinue }
if (Test-Path Function:PSConsoleHostReadLine) {
    $global:T80ReadLine = (Get-Item Function:PSConsoleHostReadLine).ScriptBlock
    function global:PSConsoleHostReadLine {
        Set-StrictMode -Off
        try { $null = Receive-T80Selection 82 } catch { }
        try { $line = & $global:T80ReadLine }
        finally { try { $null = Receive-T80Selection 66 } catch { } }
        if (!$line) { return $line }
        ConvertTo-T80ListingCommand $line
    }
    Set-PSReadLineKeyHandler -Chord Ctrl+Shift+F12 -ScriptBlock {
        $line = ''
        $cursor = 0
        [Microsoft.PowerShell.PSConsoleReadLine]::GetBufferState([ref]$line, [ref]$cursor)
        try {
            $entry = Receive-T80Selection
            if (!$entry -or $line.Length) { return }
            $path = $entry.Substring(1)
            $quoted = [Management.Automation.Language.CodeGeneration]::EscapeSingleQuotedStringContent($path)
            $command = if ($entry[0] -eq 'F') { "view '$quoted'" }
            else {
                $cwd = if ($PWD.Provider.Name -eq 'FileSystem') { [IO.DirectoryInfo]$PWD.ProviderPath }
                $dir = [IO.DirectoryInfo]$path
                # Shorten a command only if it still names the captured target.
                if ($path -ceq $cwd.Parent.FullName) { 'cd ..' }
                elseif ($cwd -and $dir.Parent.FullName -ceq $cwd.FullName -and
                    $dir.Name -cmatch '^[a-zA-Z0-9_.][a-zA-Z0-9_.-]*$') { "cd $($dir.Name)" }
                elseif ($path -match '[\[\]`]') { "cd -LiteralPath '$quoted'" }
                else { "cd '$quoted'" }
            }
            # PSReadLine 2.0 redraws through the OEM encoder.
            $saved = [Console]::OutputEncoding
            try {
                [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
                [Microsoft.PowerShell.PSConsoleReadLine]::Insert($command)
            } finally { [Console]::OutputEncoding = $saved }
        } catch { }
    }
}
