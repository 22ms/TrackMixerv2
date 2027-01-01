# Lists every file that differs between two builds of Track Mixer.
# Each side is a .msixupload, .msixbundle, .msix or a folder, such as the InstallLocation
# that Get-AppxPackage doppelzwei.TrackMixer shows for the installed app.
param(
    [Parameter(Mandatory)][string]$Left,
    [Parameter(Mandatory)][string]$Right
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression

# The signature and the hash lists; they cover the files that are compared here.
$ignored = 'AppxSignature.p7x', 'AppxBlockMap.xml', '[Content_Types].xml', 'AppxMetadata/CodeIntegrity.cat',
    'AppxMetadata/AppxBundleManifest.xml'

function Add-ArchiveHashes([IO.Stream]$stream, [string]$prefix, [hashtable]$hashes) {
    $archive = [IO.Compression.ZipArchive]::new($stream, 'Read')
    foreach ($entry in $archive.Entries) {
        $name = [Uri]::UnescapeDataString($entry.FullName).Replace('\', '/')
        if ($name.EndsWith('/') -or $name -in $ignored) { continue }
        $buffer = [IO.MemoryStream]::new()
        $content = $entry.Open()
        $content.CopyTo($buffer)
        $content.Dispose()
        $buffer.Position = 0
        if ($name -match '\.(msix|msixbundle)$') {
            $inner = if ($name -match '_([^_]+)\.msix$') { "$prefix$($Matches[1])/" } else { $prefix }
            Add-ArchiveHashes $buffer $inner $hashes
        } elseif ($name -notmatch '\.(msixsym|appxsym)$') {
            $hashes[$prefix + $name] = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($buffer))
        }
    }
}

function Get-PackageHashes([string]$path) {
    $hashes = @{}
    $item = Get-Item -LiteralPath $path
    if ($item.PSIsContainer) {
        foreach ($file in Get-ChildItem -LiteralPath $item.FullName -Recurse -File) {
            $name = [IO.Path]::GetRelativePath($item.FullName, $file.FullName).Replace('\', '/')
            if ($name -notin $ignored) { $hashes[$name] = (Get-FileHash -LiteralPath $file.FullName).Hash }
        }
    } else {
        $stream = $item.OpenRead()
        try { Add-ArchiveHashes $stream '' $hashes } finally { $stream.Dispose() }
    }
    if ($hashes.Count -eq 0) { throw "No files found in $path" }
    $hashes
}

$a = Get-PackageHashes $Left
$b = Get-PackageHashes $Right
$differences = foreach ($name in @($a.Keys) + @($b.Keys) | Sort-Object -Unique) {
    if (-not $b.ContainsKey($name)) { "only left:  $name" }
    elseif (-not $a.ContainsKey($name)) { "only right: $name" }
    elseif ($a[$name] -ne $b[$name]) { "different:  $name" }
}
$differences
"$($a.Count) files left, $($b.Count) files right, $(@($differences).Count) differences"
exit [int](@($differences).Count -gt 0)
