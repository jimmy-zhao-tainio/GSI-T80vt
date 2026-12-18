#Requires -Version 5.1
param(
    [string] $Workspace = (Join-Path $PSScriptRoot '..\..\out\qualification.gsi'),
    [string] $Runtime = (Join-Path $PSScriptRoot '..\..\out\lisp\t80-lisp.exe')
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$Workspace = (Get-Item -LiteralPath $Workspace).FullName
$Runtime = (Get-Item -LiteralPath $Runtime).FullName
$sample = Join-Path $PSScriptRoot '..\..\samples\warning.lisp'
$lines = @(& $Runtime --run $sample up up home right 'click,steps,10,10' -- $Workspace)
if ($LASTEXITCODE) { throw "Lisp exited $LASTEXITCODE" }
function Assert-Record([string]$Event, [string]$Expected) {
    $any = $lines | Where-Object { $_.StartsWith($Event + [char]9) -and $_ -cmatch $Expected }
    if (!$any) { throw "Missing $Event $Expected" }
}
Assert-Record EVAL 'main@2\s+429 early\s+143 late\s+857 absent'
Assert-Record EVAL 'tight@2\s+715 early\s+0 late\s+714 absent'
Assert-Record EVAL 'Warning\s+23\s+onset\s+21\s+lead\s+-2 steps'
Assert-Record EVAL 'Warning\s+15\s+onset\s+21\s+lead\s+6 steps'
Assert-Record up 'main@2\s+0 early\s+572 late\s+857 absent'
Assert-Record up 'tight@2\s+0 early\s+715 late\s+714 absent'
Assert-Record home 'response\s+5 steps\s+q00056'
Assert-Record right 'main@2/slow/q00105\s+ABSENT'
Assert-Record right 'tight@2/slow/q00105\s+EARLY'
Assert-Record 'click,steps,10,10' 't\s+2\s+measured 83\s+ms\s+limit 106\.0\s+ms'
Assert-Record 'click,steps,10,10' 't\s+2\s+measured 83\s+ms\s+limit 98\.0\s+ms'
Write-Output 'Verified both policies, response intervals and the shared cursor.'
