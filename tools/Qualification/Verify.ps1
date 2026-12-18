#Requires -Version 5.1
param(
    [string] $DmlExe = (Join-Path $PSScriptRoot '..\..\out\dml.exe'),
    [string] $WorkDirectory = (Join-Path ([IO.Path]::GetTempPath()) ("t80-qualification-" + [guid]::NewGuid().ToString('N')))
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$DmlExe = (Get-Item -LiteralPath $DmlExe).FullName
if (Test-Path -LiteralPath $WorkDirectory) { throw "Choose a new directory. $WorkDirectory already exists." }
$work = (New-Item -ItemType Directory -Path $WorkDirectory).FullName
Write-Host "Keeping qualification files in $work"
$db = Join-Path $work 'qualification.gsi'
$data = Join-Path $work 'inputs'
$project = Join-Path $PSScriptRoot 'Qualification.csproj'
dotnet run --project $project --configuration Release --artifacts-path (Join-Path $work 'build') -- $data
if ($LASTEXITCODE -ne 0) { throw "Qualification generator exited with $LASTEXITCODE" }

# Read the generator's independent cohort counts and source rows for the witness.
$waves = @{}
$witness = @{}
foreach ($line in Get-Content -LiteralPath (Join-Path $data 'expected.txt') -Encoding UTF8) {
    if ($line -cmatch '^wave(\d+) rows=(\d+) through=(\d+)$') {
        $wave = @{ rows = [int]$Matches[2] }
        $waves[[int]$Matches[1]] = $wave
    } elseif ($line -cmatch '^(original|tight|slow) (.+)$') {
        $wave[$Matches[1]] = ConvertFrom-StringData ($Matches[2].Replace(' ', "`n"))
    } elseif ($line -clike "q00506`t*") {
        $fields = $line.Split("`t")
        $step = [int]$fields[1]
        $batch = if ($step -lt 60) { 1 } else { 2 }
        $witness[$step] = "$step`t$batch`t" + ($fields[2..4] -join "`t")
    }
}

# Every operation opens the workspace in a separate process.
function Invoke-Dml([string] $Operation) {
    $result = & $DmlExe $Operation $db @args
    if ($LASTEXITCODE -ne 0) { throw "dml $Operation $args exited with $LASTEXITCODE" }
    $result
}

function Assert-Line([string[]] $Lines, [string] $Expected) {
    if ($Lines -cnotcontains $Expected) { throw "Expected $Expected`nReceived`n$($Lines -join "`n")" }
}

function Assert-Cut([int] $Revision) {
    $counts = $waves[$Revision]
    $rows = $waves[1].rows
    if ($Revision -eq 2) { $rows += $waves[2].rows }
    foreach ($branch in 'main', 'tight') {
        $pin = "$branch@$Revision"
        $policy = if ($branch -eq 'main') { $counts.original } else { $counts.tight }
        $brief = Invoke-Dml brief $pin
        Assert-Line $brief "workspace`t$id`tqualification`t$pin`tlive-branch"
        $gaps, $missing = if ($Revision -eq 1) { 616, 628 } else { 1000, 1000 }
        Assert-Line $brief "observations`t$rows`tsubjects`t10000`tgaps`t$gaps`tpartial-rows`t$missing"
        foreach ($watch in 'slow', 'timeout', 'backlog') {
            $hits = [int]$policy[$watch]
            $prefix = "$watch`tconfirmed`t$hits`tunconfirmed`t$(10000 - $hits)`tof-which-partial`t"
            if (-not ($brief -clike "$prefix*")) { throw "$pin expected $prefix`n$($brief -join "`n")" }
        }
        Write-Host "$pin verified $($policy.total) first confirmations over $rows observations"
    }

    $comparison = Invoke-Dml compare "main@$Revision" "tight@$Revision" slow
    Assert-Line $comparison "compare`tmain@$Revision`ttight@$Revision`tslow"
    $delta = $counts.slow
    Assert-Line $comparison "count`tleft-only`t$($delta['only-in-original'])"
    Assert-Line $comparison "count`tright-only`t$($delta['only-in-tight'])"
    Assert-Line $comparison "count`tleft-earlier`t0"
    Assert-Line $comparison "count`tright-earlier`t$($delta.earlier)"
    Assert-Line $comparison "count`tsame`t$($delta.same)"
    Assert-Line $comparison "count`tneither`t$(10000 - [int]$counts.tight.slow)"
}

function Assert-Finding([string] $Branch, [int] $Onset, [int] $Confirmed) {
    $address = "$Branch@2/slow/q00506"
    $why = Invoke-Dml why $address
    Assert-Line $why "first`t$address`tonset`t$Onset`tconfirmed`t$Confirmed`tbatch`t2"
    foreach ($step in ($Onset - 1)..$Confirmed) { Assert-Line $why $witness[$step] }
    Write-Host "$address verified onset $Onset and confirmation $Confirmed"
}

$created = Invoke-Dml create (Join-Path $PSScriptRoot '..\..\samples\qualification.dml')
$id = $created[0].Split("`t")[1]
$receipt1 = Invoke-Dml append wave1 (Join-Path $data 'wave1.tsv') 0
$fork = Invoke-Dml tune main tight slow factor 1.1
if ($fork -cnotlike "fork`ttight@1`tfrom`tmain`t*") { throw "Unexpected fork $fork" }
Assert-Cut 1

$pin = 'tight@1/slow/q00506'
$saved = Invoke-Dml why $pin
Assert-Line $saved "unconfirmed`tlast`t59`tgaps`t0`tpartial-rows`t0"
$trace = Invoke-Dml trace tight@1 q00506 57 4
foreach ($step in 57..59) { Assert-Line $trace $witness[$step] }
$question = 'Will the next observation confirm this streak?'
$first = "note`t1`t$pin`t-`t$question"
Assert-Line (Invoke-Dml point $pin $question) $first

$receipt2 = Invoke-Dml append wave2 (Join-Path $data 'wave2.tsv') 1
$history = Invoke-Dml history
Assert-Line $history "workspace`t$id`thead`t2"
Assert-Line $history $receipt1
Assert-Line $history $receipt2
Assert-Cut 2
Assert-Cut 1
if (((Invoke-Dml why $pin) -join "`n") -cne ($saved -join "`n")) { throw "Saved evidence changed at $pin" }
Assert-Finding main 66 68
Assert-Finding tight 58 60
$answer = 'Yes at 60. Main follows at 68.'
$second = "note`t2`ttight@2/slow/q00506`t1`t$answer"
Assert-Line (Invoke-Dml reply 1 tight@2 $answer) $second
$notes = Invoke-Dml notes
Assert-Line $notes $first
Assert-Line $notes $second

# Every seventh queue develops a backlog at age 8. This selects 143 queues
# in each warning cohort. Main warns at age 2 in cohorts 1, 7, 9 and age 10
# in cohort 6. Tight warns at age 2 in all four cohorts and in cohort 5.
$atFive = @{
    'main@2'  = @{ Subjects=10000; Warnings=4000; Outcomes=1429; InTime=429; TooLate=143; NoWarning=857; Unpaired=3428 }
    'tight@2' = @{ Subjects=10000; Warnings=5000; Outcomes=1429; InTime=715; TooLate=0; NoWarning=714; Unpaired=4285 }
}
foreach ($lead in 5, 7) {
    $results = @(& (Join-Path $PSScriptRoot 'LeadTime.ps1') -Workspace $db -DmlExe $DmlExe -Revision 2 -MinimumLead $lead)
    if ($results.Count -ne 2) { throw "Expected two lead-time results, received $($results.Count)" }
    foreach ($cut in $atFive.Keys) {
        $result = @($results | Where-Object { $_.Pin -ceq $cut })
        if ($result.Count -ne 1) { throw "Expected one lead-time result for $cut" }
        $expected = $atFive[$cut].Clone()
        if ($lead -eq 7) {
            # The earliest warnings give exactly six steps of notice.
            $expected.TooLate += $expected.InTime
            $expected.InTime = 0
        }
        foreach ($field in $expected.Keys) {
            $actual = $result[0].$field
            if ($actual -ne $expected[$field]) {
                throw "$cut minimum lead $lead expected $field=$($expected[$field]), received $actual"
            }
        }
        Write-Host "$cut verified $($expected.InTime) warnings in time at minimum lead $lead"
    }
}
Write-Host "Qualification passed. Reopen $db"
