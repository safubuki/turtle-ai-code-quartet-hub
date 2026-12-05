param(
    [string]$ProjectPath = ".\src\TurtleAIQuartetHub.Panel\TurtleAIQuartetHub.Panel.csproj",
    [string]$ArtifactsRoot = ".\.build-tmp\panel-dev",
    [string]$Configuration = "Debug",
    [switch]$Run
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path

function Resolve-RepoPath {
    param([string]$Path)

    if ([System.IO.Path]::IsPathRooted($Path)) {
        return $Path
    }

    return Join-Path $repoRoot $Path
}

function New-ArtifactPath {
    param([string]$RootPath)

    $timestamp = Get-Date -Format "yyyyMMdd-HHmmssfff"
    $path = Join-Path $RootPath $timestamp
    New-Item -ItemType Directory -Path $path -Force | Out-Null
    return $path
}

function Find-BuiltExecutable {
    param([string]$ArtifactsPath)

    $candidate = Get-ChildItem -Path $ArtifactsPath -Recurse -Filter "TurtleAIQuartetHub.exe" -File -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTimeUtc -Descending |
        Select-Object -First 1

    if ($null -eq $candidate) {
        throw "ビルド済みの TurtleAIQuartetHub.exe を見つけられませんでした: $ArtifactsPath"
    }

    return $candidate.FullName
}

$projectFullPath = Resolve-RepoPath $ProjectPath
$artifactsRootFullPath = Resolve-RepoPath $ArtifactsRoot

if (-not (Test-Path -LiteralPath $projectFullPath)) {
    throw "WPF プロジェクトが見つかりません: $projectFullPath"
}

New-Item -ItemType Directory -Path $artifactsRootFullPath -Force | Out-Null
$artifactsPath = New-ArtifactPath -RootPath $artifactsRootFullPath

Write-Host "ArtifactsPath: $artifactsPath"

& dotnet build $projectFullPath -c $Configuration --artifacts-path $artifactsPath
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

$exePath = Find-BuiltExecutable -ArtifactsPath $artifactsPath
Write-Host "BuiltExe: $exePath"

# Smart App Control など、この exe の起動を止める Windows の設定があれば、起動前に理由と対処を表示する。
$launchBlockerScript = Join-Path $PSScriptRoot "Test-LaunchBlockers.ps1"
try {
    & $launchBlockerScript -ExecutablePath $exePath -OnlyWhenBlocked
} catch {
    Write-Warning "起動を止める設定の確認に失敗しました: $($_.Exception.Message)"
}

if ($Run) {
    try {
        Start-Process -FilePath $exePath | Out-Null
    } catch {
        Write-Host "起動できませんでした: $($_.Exception.Message)" -ForegroundColor Red
        Write-Host "原因の確認: .\scripts\Test-LaunchBlockers.ps1 -ExecutablePath `"$exePath`""
        exit 1
    }
    Write-Host "Started: $exePath"
}