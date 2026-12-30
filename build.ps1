param([ValidatePattern('\A[0-9]+\.[0-9]+\.[0-9]+\z')][string]$ReleaseVersion)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$sdk = Join-Path $root '.tools\dotnet\dotnet.exe'
if (Test-Path -LiteralPath $sdk) { $env:DOTNET_ROOT = Split-Path $sdk }
else { $sdk = (Get-Command dotnet.exe).Source }
$packages = $env:NUGET_PACKAGES
if (!$packages) { $packages = Join-Path $env:USERPROFILE '.nuget\packages' }
if (!$env:DOTNET_CLI_HOME) { $env:DOTNET_CLI_HOME = Join-Path $root '.tools' }

$work = Join-Path $root 'artifacts\local-release'
$stage = Join-Path $work 'publish'
$candidate = Join-Path $stage 'BIN.exe'
$target = Join-Path $root 'dist\BIN'
$exe = Join-Path $target 'BIN.exe'
function Publish-BinExecutable([string]$Source, [string]$Destination, [string]$Backup) {
    # The packaged self-test or an on-access scanner can briefly hold the new file.
    for ($attempt = 0; ; $attempt++) {
        try {
            [IO.File]::Replace($Source, $Destination, $Backup)
            return
        } catch [IO.IOException] {
            if (($_.Exception.HResult -band 0xffff) -notin 32, 33 -or $attempt -ge 20) { throw }
            Start-Sleep -Milliseconds 400
        }
    }
}
[IO.Directory]::CreateDirectory($stage) | Out-Null
try { $lock = [IO.File]::Open((Join-Path $work 'publish.lock'), 'OpenOrCreate', 'ReadWrite', 'None') }
catch [IO.IOException] { throw '另一次 BIN 发布正在进行，无法取得发布锁。' }

try {
    # Build and test away from both the running executable and ordinary test builds.
    [IO.File]::Delete($candidate)
    $publishArgs = @(
        'publish', (Join-Path $root 'src\QuickTranslate\QuickTranslate.csproj'),
        '-o', $stage, '--artifacts-path', (Join-Path $work 'build'),
        '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
        "-p:RestorePackagesPath=$packages", '-p:RestoreIgnoreFailedSources=true',
        '-p:UseSharedCompilation=false', '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:DebugType=None'
    )
    if ($ReleaseVersion) { $publishArgs += "-p:Version=$ReleaseVersion" }
    & $sdk @publishArgs
    if ($LASTEXITCODE -ne 0) { throw "发布失败 $LASTEXITCODE" }
    $output = Join-Path $work 'self-test.txt'
    $check = Start-Process -FilePath $candidate -ArgumentList '--self-test','--build-id' -WindowStyle Hidden -Wait -PassThru -RedirectStandardOutput $output
    $id = [IO.File]::ReadAllText($output)
    if ($check.ExitCode -ne 0 -or $id -notmatch '\A[0-9a-f]{32}(\r?\n)?\z') {
        throw "BIN 发布版自检失败或版本号无效，退出码 $($check.ExitCode)。"
    }
    $id = $id.TrimEnd()

    [IO.Directory]::CreateDirectory($target) | Out-Null
    Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination $target
    $source = Join-Path $root 'docs\licenses'
    if (Test-Path -LiteralPath $source) {
        $licenses = Join-Path $target 'licenses'
        [IO.Directory]::CreateDirectory($licenses) | Out-Null
        Get-ChildItem -LiteralPath $source -File -Filter 'dotnet*.txt' | ForEach-Object {
            Copy-Item -LiteralPath $_.FullName -Destination $licenses
        }
    }

    if (![IO.File]::Exists($exe)) {
        [IO.File]::Move($candidate, $exe)
    } elseif ((Get-FileHash -LiteralPath $candidate).Hash -ne (Get-FileHash -LiteralPath $exe).Hash) {
        # A previous backup can still be mapped while BIN waits for a translation to finish.
        $backup = Join-Path $work ("previous-" + [Guid]::NewGuid().ToString('N') + '.exe.bak')
        Publish-BinExecutable $candidate $exe $backup
        # Keep earlier rollback files. Publishing must never remove backups in bulk.
    } else {
        [IO.File]::Delete($candidate)
    }

    if (Test-Path -LiteralPath (Join-Path $root '.tools\bin-live.enabled') -PathType Leaf) {
        $signal = Join-Path $root '.tools\bin-live.release'
        # Re-publishing also retries a failed handoff. A running copy ignores its own ID.
        [IO.File]::WriteAllText("$signal.tmp", $id + [Environment]::NewLine, [Text.UTF8Encoding]::new($false))
        [IO.File]::Move("$signal.tmp", $signal, $true)
    }
    Get-Item -LiteralPath $exe | Select-Object FullName,Length,@{Name='BuildId'; Expression={ $id }}
}
finally { $lock.Dispose() }
