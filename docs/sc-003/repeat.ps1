# Run from any directory. No checkout, reset or write to either subject.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).ProviderPath
$work = Join-Path $root 'out/sc003'
$build = Join-Path $work 'build'
$utf8 = [Text.UTF8Encoding]::new($false)
$scopes = @(
    '../meta/MetaWeave/Script/Execution'
    '../meta/MetaWeave/Script/Sql'
    '../meta/Meta/Surfaces.CSharp'
    '../meta/Meta/Surfaces.Xml'
    '../meta/Meta/Operations'
    '../meta-bi/MetaTransform/Script/Sql'
    '../meta-bi/MetaTransform/Binding'
    '../meta-bi/MetaDataQuality/Core'
    '../meta-bi/MetaSqlScript/Core'
)

function Assert-Subject($repo, $rev) {
    $id = git -C $repo rev-parse HEAD
    if ($LASTEXITCODE -or $id -ne $rev) { throw "Expected $repo at $rev. Use a separate checkout." }
    $dirs = @($scopes | Where-Object { $_.StartsWith("$repo/") } | ForEach-Object { $_.Substring($repo.Length+1) })
    $dirty = git --no-optional-locks -C $repo status --porcelain -- $dirs
    if ($LASTEXITCODE -or $dirty) { throw "Changed survey roots in $repo $dirty" }
}
function Build-Probe($project) {
    dotnet build $project --artifacts-path $build -c Release -m:1 -v:q -p:NuGetAudit=false
    if ($LASTEXITCODE) {throw "Build failed $project"}
}
function Test-Record($name, [string[]]$lines) {
    $actual = Join-Path $work "$name.tsv"
    [IO.File]::WriteAllLines($actual,$lines,$utf8)
    $expected = [IO.File]::ReadAllLines((Join-Path $PSScriptRoot "$name.tsv"))
    if (![string]::Equals(($lines -join "`n"),($expected -join "`n"),[StringComparison]::Ordinal)) {
        throw "$name differs. Compare $actual with the recorded specimen."
    }
    "$name reproduced $($lines.Count-1) rows"
}
Push-Location $root
try {
    Assert-Subject '../meta' 'fedb9d8950b00f5d51adf151071f1e2a300fabc1'
    Assert-Subject '../meta-bi' '5c5ffafa4653f597f67003a83276d5c5d05a05a1'
    [void][IO.Directory]::CreateDirectory($work)
    foreach ($name in 'Weave','Import','Index') {
        Build-Probe "$PSScriptRoot/$name.csproj"
        $rows = @(dotnet "$build/bin/$name/release/$name.dll")
        if ($LASTEXITCODE) {throw "$name failed"}
        Test-Record $name $rows
        $rows | ConvertFrom-Csv -Delimiter ([char]9) | Group-Object family | ForEach-Object {
            $delta = @($_.Group | Where-Object {![string]::Equals($_.A,$_.B,[StringComparison]::Ordinal)})
            "$($_.Name)  $($delta.Count)/$($_.Count) differ"
        }
    }
    & "$PSScriptRoot/counterfactual.ps1"
    Build-Probe 'src/T80/T80.csproj'
    $lisp = "$build/bin/T80/release/lisp/t80-lisp.exe"
    foreach ($pass in 'survey','census') {
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $raw = @(& $lisp --observe "$PSScriptRoot/$pass.lisp" -- @scopes)
        if ($LASTEXITCODE) {throw "$pass failed"}
        "$pass $($clock.ElapsedMilliseconds) ms"
        [IO.File]::WriteAllLines("$work/$pass.jsonl",[string[]]$raw,$utf8)
        $reports = @($raw | ForEach-Object { $_ | ConvertFrom-Json })
        if ($pass -eq 'survey') {
            $reports[0].rows | ForEach-Object { "$($_.label) " + (($_.cells | ForEach-Object {$_.count}) -join ' ') }
            continue
        }
        if ($reports.Count -ne 2 * $scopes.Count) {throw 'Expected two flow reports per scope'}
        $observations = @("scope`tkind`tmethod`tfile`tx`ty`tshared`tdepth`tfacts")
        for($i=0; $i -lt $reports.Count; $i++) {
            $r = $reports[$i]
            $scope = $scopes[[int][math]::Floor($i/2)]
            "$scope $($r.instrument) $($r.total) retained, $($r.notes[0])"
            if ($r.rows.Count -ne $r.total -or $r.notes[0] -notmatch ' 0 input issues, .* 0 failed flow analyses') {
                throw 'Partial census'
            }
            $prefix = (Resolve-Path -LiteralPath $scope).ProviderPath + '\'
            foreach ($row in $r.rows) {
                $x = $row.cells[0].sites[0]
                $y = $row.cells[1].sites[0]
                $file = $x.path.Substring($prefix.Length).Replace('\','/')
                $observations += (@($scope,$r.instrument,$row.label,$file,$x.line,$y.line,
                    $row.cells[0].count,$row.cells[1].count,$row.detail) -join "`t")
            }
        }
        Test-Record 'Sites' $observations
    }
    $rules = @(& $lisp --run "$PSScriptRoot/mine.lisp")
    if ($LASTEXITCODE) {throw 'Condition search failed'}
    $rules
    foreach ($line in 'FIT  16 cases  0 errors','NEW INPUTS  33 cases  0 errors',
                      'NEW FORMS  147 cases  0 errors','OUTSIDE RELATION  98 cases  32 errors') {
        if (!($rules -cmatch [regex]::Escape($line))) {throw "Condition search changed $line"}
    }
    $pair = @(& $lisp --run "$PSScriptRoot/pairs.lisp" space left right)
    if ($LASTEXITCODE -or !($pair -match '16 DIFFER') -or !($pair -match 'validation')) {throw 'PAIR replay failed'}
    "Interactive reader checked. Vi at $build/bin/T80/release/t80.exe"
}
finally { Pop-Location }
