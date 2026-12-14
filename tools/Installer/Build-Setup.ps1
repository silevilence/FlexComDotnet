param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [string]$Directory = './publish'
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $Directory).Path
$payload = "$root\portable"
$compiler = "${env:ProgramFiles(x86)}\NSIS\makensis.exe"
if (!(Test-Path $compiler)) { $compiler = (Get-Command makensis.exe).Source }
Copy-Item -LiteralPath "$PSScriptRoot\..\..\LICENSE" -Destination "$payload\LICENSE"
[IO.Compression.ZipFile]::CreateFromDirectory($payload, "$root\FlexComDotnet_$Version.zip")

# Generate only explicit file deletes. Never recursively delete a user's install directory.
$remove = foreach ($item in Get-ChildItem -LiteralPath $payload -Recurse | Sort-Object FullName -Descending) {
    $relative = $item.FullName.Substring($payload.Length + 1).Replace('$','$$')
    $action = if ($item.PSIsContainer) { 'RMDir' } else { 'Delete' }
    $action + ' "$INSTDIR\' + $relative + '"'
}
$remove | Set-Content -LiteralPath "$root\uninstall.nsh" -Encoding utf8BOM
& $compiler /V2 /WX /INPUTCHARSET UTF8 "/DVERSION=$Version" "/DROOT=$root" "$PSScriptRoot\FlexComDotnet.nsi"
if ($LASTEXITCODE -ne 0) { throw 'NSIS compilation failed' }
