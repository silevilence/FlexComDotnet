param(
    [Parameter(Mandatory)][string]$Version,
    [string]$Directory = './publish',
    [switch]$Install
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $Directory).Path
$setup = Get-Item -LiteralPath "$root\FlexComDotnet_${Version}_Setup.exe"
if ($setup.VersionInfo.FileVersion -ne "$Version.0") { throw 'Setup version mismatch' }
$zip = [IO.Compression.ZipFile]::OpenRead("$root\FlexComDotnet_$Version.zip")
try {
    $files = Get-ChildItem -LiteralPath "$root\portable" -File -Recurse
    foreach ($file in $files) {
        $name = $file.FullName.Substring("$root\portable\".Length)
        $entry = $zip.GetEntry($name.Replace('\','/'))
        if (!$entry -or $entry.Length -ne $file.Length) { throw "ZIP mismatch: $name" }
    }
} finally { $zip.Dispose() }

if (!$Install) { return }
$target = "$env:LOCALAPPDATA\Programs\FlexComDotnet"
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\FlexComDotnet'
$link = "$([Environment]::GetFolderPath('Programs'))\FlexComDotnet.lnk"
if ((Test-Path $target) -or (Test-Path $key) -or (Test-Path $link)) { throw 'Use a clean test account' }
$process = Start-Process $setup.FullName -ArgumentList /S -WindowStyle Hidden -Wait -PassThru
if ($process.ExitCode -ne 0) { throw 'Silent installation failed' }
if ((Get-ItemProperty $key).DisplayVersion -ne $Version -or !(Test-Path $link)) { throw 'Installation registration failed' }
foreach ($file in $files) {
    $name = $file.FullName.Substring("$root\portable\".Length)
    if ((Get-FileHash $file.FullName).Hash -ne (Get-FileHash -LiteralPath "$target\$name").Hash) {
        throw "Installed file mismatch: $name"
    }
}
$process = Start-Process "$target\Uninstall.exe" -ArgumentList "/S _?=$target" -WindowStyle Hidden -Wait -PassThru
if ($process.ExitCode -ne 0 -or (Test-Path $key) -or (Test-Path $link) -or (Test-Path "$target\FlexComDotnet.exe")) {
    throw 'Uninstall failed'
}
