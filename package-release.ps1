#requires -Version 7.0
[CmdletBinding()]
param([switch]$SkipBuild, [string]$ReleaseTag)

$ErrorActionPreference = 'Stop'
$projectPath = Join-Path $PSScriptRoot 'src\QuickTranslate\QuickTranslate.csproj'
$project = [xml][IO.File]::ReadAllText($projectPath)
$versions = $project.SelectNodes('/Project/PropertyGroup/Version')
if ($versions.Count -ne 1) { throw 'QuickTranslate.csproj 必须包含唯一的 Version。' }
$version = $versions[0].InnerText.Trim()
if ($version -cnotmatch '\A(0|[1-9][0-9]*)(\.(0|[1-9][0-9]*)){2}\z') {
    throw "正式发布需要 X.Y.Z 格式的版本号，当前为 $version。"
}

if ($PSBoundParameters.ContainsKey('ReleaseTag')) {
    if ($ReleaseTag -cnotmatch '\Av(0|[1-9][0-9]{0,4})(\.(0|[1-9][0-9]{0,4})){2}\z') {
        throw '正式发布标签必须为 vX.Y.Z，数字不能有前导零。'
    }
    $tagVersion = [version]$ReleaseTag.Substring(1)
    if ($tagVersion -lt [version]$version -or $tagVersion.Major -gt 65534 -or
        $tagVersion.Minor -gt 65534 -or $tagVersion.Build -gt 65534) {
        throw "标签版本不能低于项目版本 $version，每段数字最大为 65534。"
    }
    $version = $tagVersion.ToString()
}
if (!$SkipBuild) { & (Join-Path $PSScriptRoot 'build.ps1') -ReleaseVersion $version }

$source = Join-Path $PSScriptRoot 'dist\BIN\BIN.exe'
$tag = "v$version"
$directory = Join-Path $PSScriptRoot "artifacts\releases\$tag"
$name = 'BIN-win-x64.exe'
$asset = Join-Path $directory $name
$manifest = Join-Path $directory 'BIN-update.json'

# Keep the tested file stable if another build tries to replace it during packaging.
$inputFile = [IO.File]::OpenRead($source)
try {
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($source)
    # A build from a Git checkout may include +<commit> in ProductVersion.
    if ($info.ProductName -cne 'BIN' -or $info.FileVersion -cne "$version.0" -or
        ($info.ProductVersion -split '\+', 2)[0] -cne $version) {
        throw "BIN.exe 版本与项目不符。项目版本 $version，文件版本 $($info.FileVersion)，产品版本 $($info.ProductVersion)。"
    }
    $check = Start-Process -FilePath $source -ArgumentList '--self-test' -WindowStyle Hidden -Wait -PassThru
    if ($check.ExitCode -ne 0) { throw "BIN 离线自检失败，退出码 $($check.ExitCode)。" }
    $sourceHash = (Get-FileHash -InputStream $inputFile -Algorithm SHA256).Hash
    [IO.Directory]::CreateDirectory($directory) | Out-Null
    [IO.File]::Copy($source, $asset, $true)
}
finally { $inputFile.Dispose() }

$hash = (Get-FileHash -LiteralPath $asset -Algorithm SHA256).Hash.ToLowerInvariant()
if ($hash -ne $sourceHash) { throw '发布文件与通过自检的 BIN.exe 不一致。' }
$release = [ordered]@{
    tag_name = $tag
    draft = $false
    prerelease = $false
    assets = @([ordered]@{
        name = $name
        state = 'uploaded'
        size = (Get-Item -LiteralPath $asset).Length
        digest = "sha256:$hash"
        browser_download_url = "https://github.com/HB-happy-hh/BIN/releases/download/$tag/$name"
    })
}
$json = ConvertTo-Json -InputObject $release -Depth 4 -Compress
[IO.File]::WriteAllText($manifest, $json, [Text.UTF8Encoding]::new($false))
Get-Item -LiteralPath $asset, $manifest | Select-Object FullName, Length
