$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).ProviderPath
$work = Join-Path $root 'out/sc003'
[void][IO.Directory]::CreateDirectory($work)
$file = Join-Path $root '../meta/MetaWeave/Script/Execution/MetaWeaveScriptExecutionSession.Tables.cs'
$body = [IO.File]::ReadAllText($file)
foreach ($marker in 'if (TryExecuteHashJoin(', 'return indexedJoin;') {
    if ([regex]::Matches($body,[regex]::Escape($marker)).Count -ne 1) { throw "Changed join guard at $file" }
}
$body = $body.Replace('if (TryExecuteHashJoin(', 'if (global::Gate.Allow() && TryExecuteHashJoin(')
$body = $body.Replace('return indexedJoin;', 'global::Gate.Accepted++; return indexedJoin;')
[IO.File]::WriteAllText((Join-Path $work 'Instrumented.Tables.cs'), $body)
dotnet build (Join-Path $PSScriptRoot 'Weave.csproj') --artifacts-path (Join-Path $work 'trace') -c Release -m:1 -v:q -p:NuGetAudit=false -p:TraceJoins=true
if ($LASTEXITCODE) {throw 'Trace build failed'}
$exe = Join-Path $work 'trace/bin/Weave/release/Weave.dll'
$enabled = @(dotnet $exe)
if ($LASTEXITCODE) {throw 'Trace run failed'}
$disabled = @(dotnet $exe --disable)
if ($LASTEXITCODE) {throw 'Counterfactual failed'}
$stock = [IO.File]::ReadAllLines((Join-Path $PSScriptRoot 'Weave.tsv'))
if (![string]::Equals(($enabled -join "`n"), ($stock -join "`n"), [StringComparison]::Ordinal)) { throw 'Trace changed the public observations' }
[IO.File]::WriteAllLines((Join-Path $work 'disabled.tsv'),[string[]]$disabled)
$rows = @($disabled | ConvertFrom-Csv -Delimiter ([char]9))
$differences = @($rows | Where-Object { ![string]::Equals($_.A, $_.B, [StringComparison]::Ordinal) })
"Disabled: $($differences.Count) differences in $($rows.Count) pairs"
if ($rows.Count -ne 306 -or $differences.Count) {throw 'Unexpected counterfactual'}
# The reference expression must keep its result. Only the repeated plain query
# uses the tested optimization on both sides.
$before = @($stock | ConvertFrom-Csv -Delimiter ([char]9))
$controls = 0
for ($i=0; $i -lt $rows.Count; $i++) {
    if ($rows[$i].family -cne $before[$i].family -or $rows[$i].input -cne $before[$i].input) {
        throw "Changed counterfactual case $i"
    }
    if (![string]::Equals($rows[$i].B, $before[$i].B, [StringComparison]::Ordinal)) {
        if ($rows[$i].family -cne 'control') { throw "Reference changed at $i" }
        $controls++
    }
}
if ($controls -ne 16) {throw "Unexpected changes to repeated queries $controls"}
"All 257 reference outcomes unchanged. Both sides of $controls repeated queries changed."
