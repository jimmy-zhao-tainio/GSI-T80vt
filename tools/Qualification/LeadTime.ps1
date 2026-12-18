# Join two first findings at a pinned input revision. No access to SQLite or the engine.
# The intervention interval ends at outcome onset, even when confirmation is later.
#Requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory, Position=0)][string] $Workspace,
    [ValidateRange(0, [long]::MaxValue)][long] $Revision = 2,
    [ValidateRange(0, [long]::MaxValue)][long] $MinimumLead = 5,
    [string[]] $Branch = @('main', 'tight'),
    [string] $WarningWatch = 'slow',
    [string] $OutcomeWatch = 'backlog',
    [switch] $Cases,
    [string] $DmlExe = (Join-Path $PSScriptRoot '..\..\out\dml.exe')
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$Workspace = (Get-Item -LiteralPath $Workspace).FullName
$DmlExe = (Get-Item -LiteralPath $DmlExe).FullName
$workspaceId = $null
foreach ($name in $Branch) {
    $pin = "$name@$Revision"
    $brief = & $DmlExe brief $Workspace $pin
    if ($LASTEXITCODE) { throw "Cannot open $pin" }
    $identity = $brief[0].Split([char]9)
    if ($identity[3] -cne $pin -or ($workspaceId -and $workspaceId -cne $identity[1])) {
        throw 'Workspace or revision changed.'
    }
    $workspaceId = $identity[1]
    $subjects = [int]$brief[1].Split([char]9)[3]
    $totals = [Collections.Generic.Dictionary[string,int]]::new([StringComparer]::Ordinal)
    foreach ($row in $brief[2..($brief.Count - 1)]) {
        $fields = $row.Split([char]9)
        $totals.Add($fields[0], [int]$fields[2])
    }
    if (!$totals.ContainsKey($WarningWatch) -or !$totals.ContainsKey($OutcomeWatch)) {
        throw "Expected $WarningWatch and $OutcomeWatch at $pin"
    }

    # Subject identifiers are case-sensitive and may themselves contain slashes.
    $warnings = [Collections.Generic.SortedDictionary[string,long]]::new([StringComparer]::Ordinal)
    $outcomes = [Collections.Generic.SortedDictionary[string,long]]::new([StringComparer]::Ordinal)
    $cursor = @()
    do {
        $page = & $DmlExe changes $Workspace $pin 0 2048 @cursor
        if ($LASTEXITCODE) { throw "Cannot read changes at $pin" }
        $next = $null
        foreach ($row in $page) {
            $fields = $row.Split([char]9)
            if ($fields[0] -ceq 'cut' -and $fields[1] -ceq $pin) {
                $next = $fields[3]
                continue
            }
            $address = $fields[1] -split '/', 3
            if ($fields[0] -cne 'first' -or $address[0] -cne $pin) { throw "Unexpected row at $pin" }
            if ($address[1] -ceq $WarningWatch) { $warnings.Add($address[2], [long]$fields[5]) }
            if ($address[1] -ceq $OutcomeWatch) { $outcomes.Add($address[2], [long]$fields[3]) }
        }
        if (!$next) { throw "Missing cursor at $pin" }
        $cursor = @($next)
    } while ($next -cne '-')
    if ($warnings.Count -ne $totals[$WarningWatch] -or $outcomes.Count -ne $totals[$OutcomeWatch]) {
        throw "Incomplete history at $pin"
    }

    $inTime = $tooLate = $noWarning = 0
    $example = $null
    foreach ($id in $outcomes.Keys) {
        $lead = $null
        if (!$warnings.ContainsKey($id)) {
            $noWarning++
            $result = 'NoWarning'
        } else {
            $lead = $outcomes[$id] - $warnings[$id]
            if ($lead -ge $MinimumLead) {
                $inTime++
                $result = 'InTime'
                if (!$example) { $example = "$pin/$WarningWatch/$id" }
            } else {
                $tooLate++
                $result = 'TooLate'
            }
        }
        if ($Cases) {
            [pscustomobject]@{
                Pin = $pin
                Subject = $id
                Status = $result
                Lead = $lead
                Warning = "$pin/$WarningWatch/$id"
                Outcome = "$pin/$OutcomeWatch/$id"
            }
        }
    }
    if (!$Cases) {
        [pscustomobject]@{
            Pin = $pin
            Subjects = $subjects
            Warnings = $warnings.Count
            Outcomes = $outcomes.Count
            InTime = $inTime
            TooLate = $tooLate
            NoWarning = $noWarning
            Unpaired = $warnings.Count - $inTime - $tooLate
            Example = $example
        }
    }
}
