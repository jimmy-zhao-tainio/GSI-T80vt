[CmdletBinding()]
param([switch]$Install)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$stage = Join-Path ([IO.Path]::GetTempPath()) ("t80-vsix-" + [guid]::NewGuid().ToString('N'))
$vsix = Join-Path $root 'out\gsi-t80vt.vsix'
New-Item -ItemType Directory -Force (Split-Path -Parent $vsix) | Out-Null
New-Item -ItemType Directory $stage | Out-Null
try {
    # Never package an existing out directory. It can contain operator data.
    foreach ($file in 'package.json','README.md','extension.js','transport.js','tab.js') {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $stage
    }
    dotnet publish (Join-Path $root 'src\T80\T80.csproj') -c Release -r win-x64 --self-contained false `
        -p:PublishSingleFile=true -p:DebugType=none -o (Join-Path $stage 'native')
    if ($LASTEXITCODE) { throw 'T80 publish failed.' }

    Push-Location $stage
    try {
        npm.cmd exec --yes --package=@vscode/vsce@4.1.1 -- vsce package --target win32-x64 --no-dependencies --skip-license --out $vsix
        if ($LASTEXITCODE) { throw 'VSIX packaging failed.' }
    } finally { Pop-Location }
} finally {
    $location = (Resolve-Path -LiteralPath $stage).Path
    if ([IO.Path]::GetFullPath($stage) -eq $location -and (Split-Path -Leaf $location) -match '^t80-vsix-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $location -Recurse -Force
    }
}
if ($Install) {
    code.cmd --install-extension $vsix
    if ($LASTEXITCODE) { throw 'VSIX installation failed.' }
}
