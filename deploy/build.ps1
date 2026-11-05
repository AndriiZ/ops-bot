#Requires -Version 7.4
# Build the release artifact of ops-bot (the standard of services, README.md §3). PowerShell version of build.sh.
# Run it on the owner machine (PowerShell 7.4+, Git for Windows, .NET SDK) from any directory of the repository:
#   deploy/build.ps1 [-Rid linux-x64|linux-arm64] [-SkipTests] [-AllowDirty] [-Upload HOST]
# The result: build/artifacts/ops-bot-<VERSION>.tar.gz and .sha256. VERSION is <Version of OpsBot.csproj>.<number of commits>.
# -Upload copies both files to HOST:/opt/ops-bot/artifacts/ with the ssh access of the owner.
# Then deploy from the bot, or on the host: sudo /opt/ops-bot/bin/deploy.sh /opt/ops-bot/artifacts/ops-bot-<VERSION>.tar.gz
[CmdletBinding()]
param(
    [ValidateSet('linux-x64', 'linux-arm64')]
    [string]$Rid = 'linux-x64',
    [switch]$SkipTests,
    [switch]$AllowDirty,
    [string]$Upload
)

$ErrorActionPreference = 'Stop'
# A native command with a non-zero exit code stops the script, as "set -e" does in build.sh.
$PSNativeCommandUseErrorActionPreference = $true
# The native tools write UTF-8: the texts of CHANGES.json and the messages of the tools are in Ukrainian.
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)

$Id = 'ops-bot'
$Project = 'src/OpsBot/OpsBot.csproj'
$Entry = 'OpsBot'
# The files of the release: CHANGES.json has only the commits that change them.
$Paths = @('src', 'deploy', 'template', 'Directory.Build.props', 'Directory.Packages.props', 'global.json')

# Return the bash of Git for Windows. The bash.exe in System32 starts WSL, which does not see the paths of Windows.
function Get-GitBash {
    if (-not $IsWindows) { return 'bash' }
    $execPath = (git --exec-path).Trim()
    $gitRoot = Resolve-Path (Join-Path $execPath '../../..')
    $bash = Join-Path $gitRoot 'bin/bash.exe'
    if (-not (Test-Path $bash)) { throw "build.ps1: немає $bash (потрібен Git for Windows)" }
    return $bash
}

# Write a text file with the line ending LF and without BOM: the host reads these files.
function Write-LfFile([string]$Path, [string]$Text) {
    [System.IO.File]::WriteAllText($Path, $Text, [System.Text.UTF8Encoding]::new($false))
}

$root = (git -C $PSScriptRoot rev-parse --show-toplevel).Trim()
Set-Location $root

# A version is one commit: a build with changes that are not committed would get the version of another build.
if ((git status --porcelain -- $Paths) -and -not $AllowDirty) {
    throw 'build.ps1: є незакомічені зміни; закомітьте їх або додайте -AllowDirty (лише для перевірки)'
}

$base = (dotnet msbuild $Project -getProperty:Version).Trim()
$version = "$base.$(git rev-list --count HEAD)"
$commit = (git rev-parse HEAD).Trim()
Write-Host "Версія $version ($Rid)"

if (-not $SkipTests) {
    dotnet test
}

$stage = "build/stage/$Id"
if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
dotnet publish $Project --configuration Release --runtime $Rid --self-contained --output $stage `
    "-p:Version=$version" "-p:SourceRevisionId=$commit"
$built = [DateTime]::UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'")
Write-LfFile "$stage/VERSION" "$version`n$commit`n$built`n"
& (Get-GitBash) template/changes.sh $version "$stage/CHANGES.json" @Paths
New-Item -ItemType Directory -Force "$stage/deploy/bin", "$stage/deploy/systemd" | Out-Null
Copy-Item template/deploy.sh, deploy/bin/ops-runner.sh "$stage/deploy/bin/"
Copy-Item deploy/systemd/* "$stage/deploy/systemd/"
if (-not (Test-Path "$stage/$Entry")) { throw "build.ps1: немає $stage/$Entry" }

# A script with CR in a line does not run on the host. .gitattributes keeps LF, this check finds a wrong checkout.
foreach ($script in Get-ChildItem "$stage/deploy/bin" -Filter *.sh) {
    if ([System.IO.File]::ReadAllText($script.FullName).Contains("`r")) {
        throw "build.ps1: $($script.Name) має CRLF; потрібен LF (git add --renormalize . і новий checkout)"
    }
}

# VERSION and CHANGES.json go first: ops-bot reads them without the full archive.
$out = 'build/artifacts'
$file = "$Id-$version.tar.gz"
New-Item -ItemType Directory -Force $out | Out-Null
$first = @('VERSION', 'CHANGES.json')
$others = Get-ChildItem $stage -Force | Where-Object { $_.Name -notin $first } | ForEach-Object Name
tar -czf (Join-Path (Resolve-Path $out) $file) -C $stage @first @others
# The format of sha256sum: "<hash>  <file>". The host checks it with "sha256sum -c".
$hash = (Get-FileHash -Algorithm SHA256 (Join-Path $out $file)).Hash.ToLowerInvariant()
Write-LfFile "$out/$file.sha256" "$hash  $file`n"
Write-Host "Артефакт: $out/$file"

if ($Upload) {
    $servicesRoot = if ($env:OPS_SERVICES_ROOT) { $env:OPS_SERVICES_ROOT } else { '/opt' }
    $remote = "$servicesRoot/$Id/artifacts"
    # The scp reads "D:" in a path of Windows as a host name: copy from the directory of the files, with relative names.
    Push-Location $out
    try {
        # The .sha256 file goes last: the bot shows an artifact only when the file .sha256 exists.
        scp -q $file "${Upload}:$remote/"
        scp -q "$file.sha256" "${Upload}:$remote/"
    }
    finally {
        Pop-Location
    }
    Write-Host "Завантажено на ${Upload}:$remote/. Розгорніть з бота або: sudo $servicesRoot/$Id/bin/deploy.sh $remote/$file"
}
