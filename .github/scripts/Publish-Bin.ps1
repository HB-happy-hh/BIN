#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Tag,
    [Parameter(Mandatory)][string]$Commit,
    [Parameter(Mandatory)][string]$Directory,
    [switch]$ValidateOnly
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$repo = 'HB-happy-hh/BIN'
$api = "https://api.github.com/repos/$repo"
$web = "https://github.com/$repo"
if ($Tag -cnotmatch '\Av(0|[1-9][0-9]{0,4})(\.(0|[1-9][0-9]{0,4})){2}\z' -or
    $Commit -cnotmatch '\A[0-9a-f]{40}\z') { throw 'Invalid version tag or commit.' }

$version = $Tag.Substring(1)
$exe = Get-Item -LiteralPath (Join-Path $Directory 'BIN-win-x64.exe')
$manifest = Get-Item -LiteralPath (Join-Path $Directory 'BIN-update.json')
if ($exe.Length -lt 1 -or $exe.Length -gt 512MB) { throw 'Invalid program size.' }
if ($manifest.Length -gt 16KB) { throw 'Manifest exceeds the client limit.' }
$info = $exe.VersionInfo
if ($info.ProductName -cne 'BIN' -or $info.FileVersion -cne "$version.0" -or $info.ProductVersion -cne "$version+$Commit") {
    throw 'The EXE does not match the tagged source.'
}

$digests = @{}
foreach ($file in $exe, $manifest) {
    $digests[$file.Name] = 'sha256:' + (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
}
$data = Get-Content -LiteralPath $manifest.FullName -Raw -Encoding utf8 | ConvertFrom-Json
$item = $data.assets[0]
$download = "$web/releases/download/$Tag/$($exe.Name)"
if ($data.tag_name -cne $Tag -or $data.draft -ne $false -or $data.prerelease -ne $false -or
    $data.assets.Count -ne 1 -or $item.name -cne $exe.Name -or $item.state -cne 'uploaded' -or
    $item.browser_download_url -cne $download -or $item.size -ne $exe.Length -or $item.digest -cne $digests[$exe.Name]) {
    throw 'The update manifest does not match the tagged program.'
}
Write-Host "Verified $Tag at $Commit ($($digests[$exe.Name]))."
if ($ValidateOnly) { return }

if (!$env:GH_TOKEN -or $env:GITHUB_REPOSITORY -cne $repo -or $env:GITHUB_REF -cne "refs/tags/$Tag" -or
    $env:GITHUB_SHA -cne $Commit) { throw 'Expected the GitHub Actions release context.' }
$headers = @{ Authorization = "Bearer $env:GH_TOKEN"; Accept = 'application/vnd.github+json'; 'User-Agent' = 'BIN-release' }

function Invoke-ReleaseApi([string]$Path, [string]$Method = 'Get', [hashtable]$Payload) {
    $options = @{ Uri = "$api/$Path"; Method = $Method; Headers = $headers; TimeoutSec = 45 }
    if ($Payload) {
        $options.ContentType = 'application/json; charset=utf-8'
        $options.Body = [Text.Encoding]::UTF8.GetBytes(($Payload | ConvertTo-Json -Depth 5))
    }
    Invoke-RestMethod @options
}

function Assert-ReleaseTarget {
    if ((Invoke-ReleaseApi "commits/$Tag").sha -cne $Commit) { throw 'The tag moved during the run.' }
    $latest = (Invoke-ReleaseApi 'releases/latest').tag_name
    if ($latest -cnotmatch '^v[0-9]+\.[0-9]+\.[0-9]+$' -or [version]$latest.Substring(1) -ge [version]$version) {
        throw "Refusing to replace $latest with $Tag."
    }
}

function Assert-Asset($Remote, $File) {
    if ($Remote.state -cne 'uploaded' -or $Remote.size -ne $File.Length -or $Remote.digest -cne $digests[$File.Name]) {
        throw "Release asset does not match the build: $($File.Name). No existing file will be replaced."
    }
}

# Retry a partial upload only when all files already present are from this build.
$release = (Invoke-ReleaseApi 'releases?per_page=100') | Where-Object { $_.tag_name -ceq $Tag }
if ($release -and !$release.draft) {
    Write-Host "$Tag already published. Leaving the release and latest pointer untouched."
    return
}
Assert-ReleaseTarget
if (!$release) {
    $notes = "**[下载 BIN · Windows x64]($download)**  ·  [使用说明]($web/blob/$Tag/docs/使用说明.txt)"
    $changeFile = Join-Path $PSScriptRoot "../../docs/releases/$Tag.md"
    if (Test-Path -LiteralPath $changeFile -PathType Leaf) {
        $notes += "`n`n" + (Get-Content -LiteralPath $changeFile -Encoding utf8 -Raw).Trim()
    } else {
        $previous = (Invoke-ReleaseApi 'releases/latest').tag_name
        $notes += "`n`n[查看本版改动]($web/compare/$previous...$Tag)"
    }
    $release = Invoke-ReleaseApi 'releases' Post @{
        tag_name = $Tag; target_commitish = $Commit; name = "BIN $version"
        draft = $true; prerelease = $false; body = $notes
    }
}
if (!$release.draft -or $release.prerelease -or $release.target_commitish -cne $Commit -or $release.tag_name -cne $Tag) {
    throw 'Unexpected draft, check the tag and target commit.'
}
$id = [long]$release.id
foreach ($file in $exe, $manifest) {
    $remote = $release.assets | Where-Object { $_.name -ceq $file.Name }
    if (!$remote) {
        $url = "https://uploads.github.com/repos/$repo/releases/$id/assets?name=$($file.Name)"
        $type = if ($file.Name -eq $exe.Name) { 'application/octet-stream' } else { 'application/json' }
        $remote = Invoke-RestMethod -Uri $url -Method Post -Headers $headers -InFile $file.FullName -ContentType $type -TimeoutSec 300
    }
    Assert-Asset $remote $file
}
Assert-ReleaseTarget
$draft = Invoke-ReleaseApi "releases/$id"
if (!$draft.draft -or $draft.prerelease -or $draft.target_commitish -cne $Commit -or
    $draft.tag_name -cne $Tag -or $draft.assets.Count -ne 2) { throw 'Unexpected draft contents.' }
foreach ($file in $exe, $manifest) {
    Assert-Asset ($draft.assets | Where-Object { $_.name -ceq $file.Name }) $file
}
$published = Invoke-ReleaseApi "releases/$id" Patch @{ draft = $false; prerelease = $false; make_latest = 'true' }
if ($published.draft -or $published.prerelease) { throw 'The release is not public and stable.' }
for ($attempt = 0; $attempt -lt 6; $attempt++) {
    if ((Invoke-ReleaseApi 'releases/latest').id -eq $id) {
        Write-Host "Published $($published.html_url)"
        return
    }
    Start-Sleep -Seconds 3
}
throw 'Could not verify the latest stable release.'
