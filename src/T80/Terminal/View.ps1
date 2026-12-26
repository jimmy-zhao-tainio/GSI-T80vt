# Session-local commands. The client sends paths or typed values over the
# private pipe and waits for placement before resuming the PowerShell prompt.
function global:Send-T80View {
    param([string[]]$Files, [bool]$Inspect, [switch]$Listing, [string[]]$Names, [bool[]]$Directories, [byte]$Action, [IO.MemoryStream]$Data)
    if (!$Data -and !$Files.Count) { return }
    $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', '__PIPE__', [IO.Pipes.PipeDirection]::InOut)
    try {
        $pipe.Connect(3000)
        $writer = [IO.BinaryWriter]::new($pipe, [Text.Encoding]::UTF8, $true)
        if ($Data) {
            $writer.Write([byte]73)
            $writer.Write([int]$Data.Length)
            $Data.WriteTo($pipe)
        } else {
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
                if ($Data) { throw 'T80 could not inspect the pipeline.' }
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

function global:Start-T80Room {
    [CmdletBinding()]
    param([Parameter(Position=0)][ValidateNotNullOrEmpty()][string]$Path, [switch]$Setup,
          [switch]$Simulate, [ValidatePattern('^[1-6]$')][string]$Subs, [switch]$Flex)
    if ($Flex -and ($Simulate -or $Setup)) { throw 'Use room -Flex [project folder].' }
    if ($Simulate) {
        if ($Setup -or $PSBoundParameters.ContainsKey('Path')) { throw 'Use room -Simulate [-Subs 1..6].' }
        $mode = if ($Subs) { "simulate:$Subs" } else { 'simulate' }
        Send-T80View -Files $mode -Action 79
        return
    }
    if ($PSBoundParameters.ContainsKey('Subs')) { throw 'Use -Subs with -Simulate.' }
    if ($Setup -or $Flex) {
        if (!$Path) { $Path = if ($Flex) { '.\room-flex' } else { '.\living-room' } }
        $provider = $drive = $null
        $literal = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path, [ref]$provider, [ref]$drive)
        if ($provider.Name -ne 'FileSystem' -or [IO.File]::Exists($literal)) { throw "Expected a project directory: $Path" }
        $action = if ($Flex) { 75 } else { 74 }
        Send-T80View -Files $literal -Action $action
        return
    }
    $source = 'demo'
    if ($PSBoundParameters.ContainsKey('Path')) {
        $folder = Get-Item -LiteralPath $Path -Force -ErrorAction Stop
        if ($folder -isnot [IO.DirectoryInfo]) { throw "Expected a measurement directory: $Path" }
        $source = $folder.FullName
    }
    Send-T80View -Files $source -Action 79
}
if (!(Get-Command room -ErrorAction Ignore)) { Set-Alias room Start-T80Room -Scope Global }

function global:Start-T80Pulse {
    [CmdletBinding()]
    param([Parameter(Position=0)][ValidateNotNullOrEmpty()][string]$Path)
    $source = 'demo'
    if ($PSBoundParameters.ContainsKey('Path')) {
        $file = Get-Item -LiteralPath $Path -Force -ErrorAction Stop
        if ($file -isnot [IO.FileInfo]) { throw "Expected a mono impulse file: $Path" }
        $source = $file.FullName
    }
    Send-T80View -Files $source -Action 85
}
if (!(Get-Command pulse -ErrorAction Ignore)) { Set-Alias pulse Start-T80Pulse -Scope Global }

function global:Show-T80Mist {
    [CmdletBinding(DefaultParameterSetName='Wav')]
    param([Parameter(ParameterSetName='Wav', Position=0)][string]$Wav,
          [Parameter(ParameterSetName='Wav')][ValidateRange(0,16777215)][int]$Start=0,
          [Parameter(ParameterSetName='Wav')][ValidateRange(1,1000000)][int]$Gain=1,
          [Parameter(ParameterSetName='Pulse', Mandatory=$true)][switch]$Pulse,
          [Parameter(ParameterSetName='Geometry', Mandatory=$true)][switch]$Geometry,
          [Parameter(ParameterSetName='Materials', Mandatory=$true)][switch]$Materials,
          [Parameter(ParameterSetName='Vault', Mandatory=$true)][switch]$Vault,
          [Parameter(ParameterSetName='Scene', Mandatory=$true)][ValidateNotNullOrEmpty()][string]$Scene)
    if ($PSBoundParameters.ContainsKey('Scene')) {
        $file = Get-Item -LiteralPath $Scene -Force -ErrorAction Stop
        if ($file -isnot [IO.FileInfo] -or $file.Extension -ne '.lisp') { throw 'Expected a Lisp scene file.' }
        Send-T80View -Files @('scene', $file.FullName) -Action 77
        return
    }
    if ($Vault) {
        Send-T80View -Files 'vault' -Action 77
        return
    }
    if ($Materials) {
        Send-T80View -Files 'materials' -Action 77
        return
    }
    if ($Geometry) {
        Send-T80View -Files 'geometry' -Action 77
        return
    }
    if ($Pulse) {
        Send-T80View -Files 'pulse' -Action 77
        return
    }
    if (!$PSBoundParameters.ContainsKey('Wav')) {
        Send-T80View -Files 'cube' -Action 77
        return
    }
    $file = Get-Item -LiteralPath $Wav -Force -ErrorAction Stop
    if ($file -isnot [IO.FileInfo] -or $file.Extension -ne '.wav') { throw 'Expected a WAV file.' }
    Send-T80View -Files @($file.FullName, [string]$Start, [string]$Gain) -Action 77
}
if (!(Get-Command mist -ErrorAction Ignore)) { Set-Alias mist Show-T80Mist -Scope Global }

function global:Start-T80Listen {
    [CmdletBinding(DefaultParameterSetName='Playback')]
    param(
        [Parameter(ParameterSetName='Demo')][switch]$Demo,
        [Parameter(ParameterSetName='Mic')][switch]$Mic,
        [Parameter(ParameterSetName='Sweep')][switch]$Sweep,
        [Parameter(ParameterSetName='SweepFile', Mandatory=$true)][ValidateNotNullOrEmpty()][string]$SweepFile
    )
    if ($PSBoundParameters.ContainsKey('SweepFile')) {
        $file = Get-Item -LiteralPath $SweepFile -Force -ErrorAction Stop
        if ($file -isnot [IO.FileInfo] -or $file.Extension -ne '.wav') { throw 'Expected a sweep WAV file.' }
        Send-T80View -Files @('sweep-file', $file.FullName) -Action 65
        return
    }
    $source = if ($Sweep) { 'sweep' } elseif ($Mic) { 'mic' } elseif ($Demo) { 'demo' } else { 'playback' }
    Send-T80View -Files $source -Action 65
}
if (!(Get-Command listen -ErrorAction Ignore)) { Set-Alias listen Start-T80Listen -Scope Global }

function global:Get-T80Weather {
    [CmdletBinding()]
    param([Parameter(Position=0, ValueFromRemainingArguments)][string[]]$Location)
    $place = ($Location -join ' ').Trim()
    if (!$place) { $place = $env:T80_WEATHER }
    if (!$place) { $place = 'Stockholm, SE' }
    if ($place.Length -gt 160 -or $place -match '[\p{Cc}]') { throw 'Invalid location.' }
    Send-T80View -Files $place -Action 87
}
if (!(Get-Command weather -ErrorAction Ignore)) { Set-Alias weather Get-T80Weather -Scope Global }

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
    [CmdletBinding(DefaultParameterSetName='Path')]
    param(
        [Parameter(Mandatory, Position=0, ValueFromRemainingArguments, ParameterSetName='Path')]
        [object[]]$Path,
        [Parameter(Mandatory, ValueFromPipeline, ParameterSetName='Rows')]
        [AllowNull()][AllowEmptyString()][object]$InputObject,
        [Parameter(ParameterSetName='Rows')][ValidateNotNullOrEmpty()][string[]]$Property
    )
    begin {
        if ($PSCmdlet.ParameterSetName -eq 'Path') { return }
        $names = [Collections.Generic.List[string]]::new()
        $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        $numeric = [Globalization.CultureInfo]::InvariantCulture
        $files = 'DirectoryName','Name','Length','Extension','LastWriteTime','FullName'
        $processes = 'ProcessName','Id','CPU','WorkingSet64','PrivateMemorySize64','Handles'
        # I: payload size, shape, variable-width rows, then column names.
        # Each string uses the BinaryWriter UTF-8 byte count. A new column
        # can appear late in a stream without rewriting earlier rows.
        $data = [IO.MemoryStream]::new()
        $out = [IO.BinaryWriter]::new($data, [Text.UTF8Encoding]::new($false,$true))
        $out.Write([int]0)
        $out.Write([int]0)
        $rows = 0
        foreach ($name in $Property) {
            if (!$seen.Add($name)) { throw "Duplicate column: $name" }
            $names.Add($name)
        }
    }
    process {
        if ($PSCmdlet.ParameterSetName -eq 'Path') { view -Path $Path -FullScreen; return }
        if (++$rows -gt 100000) { throw 'Inspection limit exceeded (100000 rows).' }
        $item = $InputObject
        $file = $item -is [IO.FileSystemInfo]
        if ($rows -eq 1) { $fileLayout = $file -and !$Property }
        $scalar = $null -eq $item -or $item -is [string] -or $item -is [ValueType]
        $dict = $item -is [Collections.IDictionary]
        if (!$Property -and !($rows -gt 1 -and $file -and $fileLayout)) {
            if ($file) { $fields = $files }
            elseif ($item -is [Diagnostics.Process]) { $fields = $processes }
            elseif ($scalar) { $fields = 'Value' }
            elseif ($dict) { $fields = $item.psbase.Keys }
            else { $fields = $item.psobject.Properties.Name }
            foreach ($field in $fields) {
                if ($seen.Add($field)) { $names.Add($field) }
            }
        }
        if ($names.Count -gt 128 -or $rows * $names.Count -gt 2000000) {
            throw 'Inspection limit exceeded (128 columns, 2000000 cells). Select fewer properties.'
        }
        $out.Write([byte]$names.Count)
        if ($file -and $fileLayout -and $names.Count -eq 6) {
            if ($item -is [IO.FileInfo]) { $out.Write('s' + $item.DirectoryName) }
            else { $out.Write('s' + $item.Parent.FullName) }
            $out.Write('s' + $item.Name)
            if ($item -is [IO.FileInfo]) { $out.Write('n' + $item.Length.ToString($numeric)) }
            else { $out.Write('') }
            $out.Write('s' + $item.Extension)
            $out.Write('s' + $item.LastWriteTime.ToString('o', $numeric))
            $out.Write('s' + $item.FullName)
        } else {
            foreach ($name in $names) {
                $v = $null
                if ($scalar -and $name -eq 'Value') { $v = $item }
                elseif ($dict) { $v = $item[$name] }
                elseif ($null -ne $item) {
                    try { $v = $item.psobject.Properties[$name].Value } catch {}
                }
                if ($null -eq $v) { $out.Write('') }
                elseif ($v -is [bool]) { if ($v) { $out.Write('btrue') } else { $out.Write('bfalse') } }
                elseif ($v -is [datetime] -or $v -is [datetimeoffset]) { $out.Write('s' + $v.ToString('o', $numeric)) }
                elseif ($v -is [double] -or $v -is [single]) {
                    $literal = $v.ToString('R', $numeric)
                    $number = [decimal]0
                    if ([decimal]::TryParse($literal, 'Float', $numeric, [ref]$number) -and ($number -ne 0 -or $v -eq 0)) {
                        $out.Write('n' + $literal)
                    } else { $out.Write('s' + $literal) }
                }
                elseif ($v -is [ValueType] -and $v -isnot [Enum] -and [int][Type]::GetTypeCode($v.GetType()) -in 5..15) {
                    $out.Write('n' + $v.ToString($numeric))
                } else { $out.Write('s' + [string]$v) }
            }
        }
        if ($data.Length -gt 32MB) { throw 'Inspection limit exceeded (32 MiB).' }
    }
    end {
        if ($PSCmdlet.ParameterSetName -eq 'Path' -or !$rows) { return }
        if (!$names.Count) { throw 'No properties to inspect.' }
        foreach ($name in $names) {
            if ([string]::IsNullOrWhiteSpace($name) -or $name -match '\p{Cc}') { throw 'Invalid column name.' }
            $out.Write($name)
        }
        if ($data.Length -gt 32MB) { throw 'Inspection limit exceeded (32 MiB).' }
        $data.Position = 0
        $out.Write([int]$rows)
        $out.Write([int]$names.Count)
        Send-T80View -Data $data
    }
}
