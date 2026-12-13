[CmdletBinding()]
param(
    # Split = 分散构建（默认）：DNF110CNLauncherUI.exe 入口 + LauncherUI 目录
    # Single = 单一文件构建：一个 exe，界面资源嵌在程序里
    [ValidateSet('Split', 'Single')][string]$Mode = 'Split',
    [string]$Root = '',
    [string]$Output = '',
    [string]$Target = '',
    [string]$Version = '',
    [switch]$Force
)
$ErrorActionPreference = 'Stop'
if (!$Root) { $Root = Split-Path -Parent $PSScriptRoot }
$root = [IO.Path]::GetFullPath($Root)
$launcherProject = Join-Path $root 'ClientTools/LauncherUI/LauncherUI.csproj'
$entryProject = Join-Path $root 'ClientTools/LauncherEntry/LauncherEntry.csproj'
$rid = 'win-x64'
$dotnet = (Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source

if (!(Test-Path -LiteralPath $launcherProject)) { throw "找不到启动器工程：$launcherProject" }
if ($Mode -eq 'Split' -and !(Test-Path -LiteralPath $entryProject)) { throw "找不到入口工程：$entryProject" }

if (!$Output) { $Output = Join-Path $root ('dist/launcher-' + $Mode.ToLowerInvariant() + '-' + [DateTime]::Now.ToString('yyyyMMdd-HHmmss')) }
$out = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $out) {
    if (!$Force) { throw "输出目录已存在：$out（加 -Force 覆盖）" }
    Remove-Item -LiteralPath $out -Recurse -Force
}
New-Item -ItemType Directory -Path $out -Force | Out-Null

$versionArgs = @()
if ($Version) { $versionArgs = @('-p:Version=' + $Version) }

function Invoke-Publish([string[]]$Arguments) {
    & $dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw ('dotnet publish 失败（退出码 ' + $LASTEXITCODE + '）：' + ($Arguments -join ' ')) }
}

if ($Mode -eq 'Split') {
    $appDir = Join-Path $out 'LauncherUI/app'
    New-Item -ItemType Directory -Path $appDir -Force | Out-Null
    Invoke-Publish (@('publish', $launcherProject, '-c', 'Release', '-r', $rid, '--self-contained', 'true',
        '-p:PublishSingleFile=false', '-p:EmbedLauncherUi=false', '--nologo', '-o', $appDir) + $versionArgs)
    Write-Host '已发布启动器程序到 LauncherUI\app'

    $uiDir = Join-Path $out 'LauncherUI/ui'
    New-Item -ItemType Directory -Path $uiDir -Force | Out-Null
    Copy-Item -Path (Join-Path $root 'ClientTools/LauncherUI/wwwroot/*') -Destination $uiDir -Recurse -Force
    Write-Host '已复制界面文件到 LauncherUI\ui（启动时不再解包）'

    $entryTemp = Join-Path $out '.entry'
    Invoke-Publish (@('publish', $entryProject, '-c', 'Release', '-r', $rid, '--self-contained', 'true',
        '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:PublishTrimmed=true',
        '--nologo', '-o', $entryTemp) + $versionArgs)
    Copy-Item -LiteralPath (Join-Path $entryTemp 'DNF110CNLauncherUI.exe') -Destination (Join-Path $out 'DNF110CNLauncherUI.exe') -Force
    Remove-Item -LiteralPath $entryTemp -Recurse -Force
    Write-Host '已生成入口 DNF110CNLauncherUI.exe'
}
else {
    Invoke-Publish (@('publish', $launcherProject, '-c', 'Release', '-r', $rid, '--self-contained', 'true',
        '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true', '--nologo', '-o', $out) + $versionArgs)
    Write-Host '已生成单一文件启动器 DNF110CNLauncherUI.exe'
}

if ($Target) {
    $targetRoot = [IO.Path]::GetFullPath($Target)
    if (!(Test-Path -LiteralPath $targetRoot)) { throw "目标目录不存在：$targetRoot" }
    Copy-Item -LiteralPath (Join-Path $out 'DNF110CNLauncherUI.exe') -Destination (Join-Path $targetRoot 'DNF110CNLauncherUI.exe') -Force
    if ($Mode -eq 'Split') {
        $destRoot = Join-Path $targetRoot 'LauncherUI'
        New-Item -ItemType Directory -Path $destRoot -Force | Out-Null
        foreach ($name in @('app', 'ui')) {
            $destination = Join-Path $destRoot $name
            if (Test-Path -LiteralPath $destination) { Remove-Item -LiteralPath $destination -Recurse -Force }
            Copy-Item -LiteralPath (Join-Path $out ('LauncherUI/' + $name)) -Destination $destination -Recurse -Force
        }
    }
    Write-Host "已安装到 $targetRoot"
}

Write-Host ''
Write-Host "构建模式：$Mode"
Write-Host "输出目录：$out"
Get-ChildItem -LiteralPath $out | ForEach-Object {
    if ($_.PSIsContainer) { Write-Host ("  {0}\" -f $_.Name) } else { Write-Host ("  {0}" -f $_.Name) }
}
