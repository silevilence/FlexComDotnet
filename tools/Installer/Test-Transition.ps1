param(
    [Parameter(Mandatory)][version]$Version,
    [Parameter(Mandatory)][string]$Package
)
$ErrorActionPreference = 'Stop'
if ($Version -le [version]'1.9.0') { throw 'Transition package must upgrade V1.9.0' }
$archive = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Package).Path)
try {
    $reader = [IO.StreamReader]::new($archive.GetEntry('AppxManifest.xml').Open())
    try { [xml]$manifest = $reader.ReadToEnd() } finally { $reader.Dispose() }
    $identity = $manifest.Package.Identity
    if ($identity.Name -cne 'FlexComDotnet' -or $identity.Publisher -cne 'CN=FlexComDotnet' -or
        $identity.ProcessorArchitecture -ne 'x64' -or $identity.Version -ne "$Version.0" -or
        $manifest.Package.Applications.Application.Id -cne 'FlexComDotnet') {
        throw "Incompatible MSIX identity or version: $Package"
    }
} finally { $archive.Dispose() }
