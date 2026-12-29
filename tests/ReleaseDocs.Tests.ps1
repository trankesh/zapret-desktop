param([Parameter(Mandatory=$true)][string]$Directory)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$version=[IO.File]::ReadAllText((Join-Path $root 'VERSION')).Trim()
$base=(Resolve-Path -LiteralPath $Directory).Path.TrimEnd('\','/')+'\'
$files=@(Get-ChildItem -LiteralPath $base -File -Recurse | ForEach-Object { $_.FullName.Substring($base.Length).Replace('\','/') })
$pages=@{}
foreach ($name in $files -clike '*.md') { $pages[$name]=[IO.File]::ReadAllText((Join-Path $base $name)) }
$pages['.github/RELEASE_NOTES.md']=[IO.File]::ReadAllText((Join-Path $root '.github\RELEASE_NOTES.md'))
$repo='https://github.com/trankesh/zapret-youtube-discord-gui'
$checks=0
foreach ($name in $pages.Keys) {
    $text=$pages[$name]
    # The archive also works offline. Verify exact case and relative paths as
    # GitHub renders them, not just existence on a case-insensitive machine.
    foreach ($match in [regex]::Matches($text,'(?:\]\(|src="|href=")([^")]+)')) {
        $value=$match.Groups[1].Value
        if ($value.StartsWith("$repo/blob/v$version/")) { $value='../'+$value.Substring("$repo/blob/v$version/".Length) }
        if ($value -match '^https?://') { continue }
        $parts=$value.Split('#',2)
        $target=$name
        if ($parts[0]) {
            $folder=Split-Path -Parent (Join-Path $base $name)
            $full=[IO.Path]::GetFullPath([IO.Path]::Combine($folder,$parts[0]))
            if (!$full.StartsWith($base,[StringComparison]::OrdinalIgnoreCase)) {throw ("Link outside package in $name - $value")}
            $target=$full.Substring($base.Length).Replace('\','/')
            if ($files -cnotcontains $target) {throw ("Missing local link in $name - $value")}
        }
        if ($parts.Length -gt 1) {
            $headings=@([regex]::Matches($pages[$target],'(?m)^#{1,6}\s+([^\r\n]+)') | ForEach-Object {
                ($_.Groups[1].Value.Trim().ToLowerInvariant() -replace '[^\p{L}\p{Nd}\s_-]','') -replace '\s','-'
            })
            if ($headings -cnotcontains $parts[1]) {throw ("Missing heading in $name - $value")}
        }
        $checks++
    }
}
if ($version -notmatch '-') {
    foreach ($name in @('README.md','.github/RELEASE_NOTES.md')) {
        $url="$repo/releases/download/v$version/"
        foreach ($asset in @("Zapret-Desktop-$version-win-x64.exe","Zapret-Desktop-$version-win-x64.zip",'SHA256SUMS.txt')) {
            if (!$pages[$name].Contains($url+$asset)) {throw ("Wrong or missing download in $name - $asset")}
        }
    }
    foreach ($name in @('README.md','.github/RELEASE_NOTES.md','INSTALL.md','RELEASE.md')) {
        if (!$pages[$name].Contains($version) -or $pages[$name].Contains("$version-preview.")) {throw ("Outdated release label in $name")}
    }
}
Write-Output ("PASS local documentation: $checks links, headings and images, version and release downloads for $version")
