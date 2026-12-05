param(
    # 署名状態も確かめる exe のパス。省略すると、この PC の設定だけを調べる。
    [string]$ExecutablePath,
    # 起動を止める設定が見つかったときだけ表示する（ビルドスクリプトから呼ぶとき用）。
    [switch]$OnlyWhenBlocked,
    # CodeIntegrity ログをさかのぼる日数。
    [int]$EventDays = 14
)

# 自分でビルドした TurtleAIQuartetHub.exe の起動を Windows が止める原因を調べ、対処を表示する。
# 調べるだけで、Windows の設定は変えない。
# 主な原因は Smart App Control。未署名で、Microsoft のクラウドでも安全と判断できない exe を止める。
# ビルドするたびに exe の中身（ハッシュ）が変わるので、自分でビルドした exe はほぼ必ず止められる。

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
trap {
    Write-Host "[WARN] 起動を止める設定の確認に失敗しました: $($_.Exception.Message)"
    exit 1
}

function Get-RegistryValue {
    param([string]$Path, [string]$Name)

    try {
        $item = Get-ItemProperty -LiteralPath $Path -Name $Name -ErrorAction Stop
        return $item.$Name
    } catch {
        return $null
    }
}

function Get-SmartAppControlState {
    # 0 = オフ、1 = オン、2 = 評価モード。Windows 10 などには値がない。
    $value = Get-RegistryValue -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\CI\Policy' -Name 'VerifiedAndReputablePolicyState'
    if ($null -ne $value) {
        switch ([int]$value) {
            0 { return 'Off' }
            1 { return 'On' }
            2 { return 'Evaluation' }
        }
    }

    try {
        $status = Get-MpComputerStatus -ErrorAction Stop
        $property = $status.PSObject.Properties['SmartAppControlState']
        if ($null -ne $property -and $null -ne $property.Value) {
            switch ([string]$property.Value) {
                'Off' { return 'Off' }
                'On' { return 'On' }
                'Eval' { return 'Evaluation' }
            }
        }
    } catch {
        # Microsoft Defender 以外のウイルス対策ソフトを使う PC では取得できない。
    }

    return 'Unknown'
}

function Get-AppInstallControl {
    # 「アプリの入手先の選択」。組織のポリシーで指定されていれば、そちらが優先される。
    $policyPath = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows Defender\SmartScreen'
    if ((Get-RegistryValue -Path $policyPath -Name 'ConfigureAppInstallControlEnabled') -eq 1) {
        $policyValue = Get-RegistryValue -Path $policyPath -Name 'ConfigureAppInstallControl'
        if ($policyValue) {
            return [pscustomobject]@{ Value = [string]$policyValue; ByPolicy = $true }
        }
    }

    $value = Get-RegistryValue -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer' -Name 'AicEnabled'
    if (-not $value) { $value = 'Anywhere' }
    return [pscustomobject]@{ Value = [string]$value; ByPolicy = $false }
}

function Get-SignatureState {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return 'Missing' }

    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    if ($signature.Status -eq 'NotSigned') { return 'NotSigned' }
    if ($signature.Status -ne 'Valid' -or -not $signature.SignerCertificate) { return 'Invalid' }
    if ($signature.SignerCertificate.Subject -eq $signature.SignerCertificate.Issuer) { return 'SelfSigned' }
    return 'Trusted'
}

function Get-RecentBlockEvents {
    param([int]$Days)

    # 3077 = 止めた、3076 = 評価モードで「止めるはずだった」、3033 = 署名の要件を満たさない。
    try {
        $events = Get-WinEvent -FilterHashtable @{
            LogName = 'Microsoft-Windows-CodeIntegrity/Operational'
            Id = 3033, 3076, 3077
            StartTime = (Get-Date).AddDays(-$Days)
        } -ErrorAction Stop
    } catch {
        # 該当なし、またはログを読む権限がない。
        return @()
    }

    return @($events | Where-Object { $_.Message -match 'TurtleAIQuartetHub' })
}

$sacLabels = @{
    'On' = 'オン（未署名のアプリを止める）'
    'Evaluation' = '評価モード（いまは止めない。Windows が自動でオンにすることがある）'
    'Off' = 'オフ'
    'Unknown' = 'この Windows にはない、または確認できない'
}
$aicLabels = @{
    'Anywhere' = '場所を選ばない'
    'Recommendations' = 'どこからでも（Store に同じようなアプリがあれば知らせる）'
    'PreferStore' = 'どこからでも（Store 以外のアプリは警告する）'
    'StoreOnly' = 'Microsoft Store のみ'
}
$signatureLabels = @{
    'Trusted' = '認証局の証明書で署名済み'
    'SelfSigned' = '自己署名（Smart App Control は信頼しない）'
    'Invalid' = '署名が無効'
    'NotSigned' = '未署名'
    'Missing' = 'exe が見つからない'
}

$sac = Get-SmartAppControlState
$aic = Get-AppInstallControl
$signature = $null
if ($ExecutablePath) {
    $signature = Get-SignatureState -Path $ExecutablePath
}

$isTrustedSigned = ($signature -eq 'Trusted')
$sacBlocks = ($sac -eq 'On') -and -not $isTrustedSigned
$sacMayBlock = ($sac -eq 'Evaluation') -and -not $isTrustedSigned
$storeOnlyBlocks = ($aic.Value -eq 'StoreOnly')

if ($OnlyWhenBlocked -and -not ($sacBlocks -or $sacMayBlock -or $storeOnlyBlocks)) {
    exit 0
}

$aicLabel = $aicLabels[$aic.Value]
if (-not $aicLabel) { $aicLabel = $aic.Value }
if ($aic.ByPolicy) { $aicLabel += '（組織のポリシーで指定）' }

Write-Host ""
Write-Host "=== 起動を止める Windows の設定の確認 ==="
Write-Host "  Smart App Control: $($sacLabels[$sac])"
Write-Host "  アプリの入手先の選択: $aicLabel"
if ($null -ne $signature) {
    Write-Host "  exe の署名: $($signatureLabels[$signature])"
}

if (-not $OnlyWhenBlocked) {
    $events = @(Get-RecentBlockEvents -Days $EventDays)
    if ($events.Count -gt 0) {
        $latest = $events | Sort-Object TimeCreated -Descending | Select-Object -First 1
        Write-Host "  ブロックの記録（直近 $EventDays 日）: $($events.Count) 件（最新 $($latest.TimeCreated.ToString('yyyy/MM/dd HH:mm'))、ID $($latest.Id)）"
    } else {
        Write-Host "  ブロックの記録（直近 $EventDays 日）: なし"
    }
}
Write-Host ""

if ($signature -eq 'Missing') {
    Write-Host "[WARN] exe が見つかりません: $ExecutablePath" -ForegroundColor Yellow
}

if ($sacBlocks) {
    Write-Host "[要対応] この PC は Smart App Control がオンです。" -ForegroundColor Yellow
    Write-Host "  自分でビルドした未署名の TurtleAIQuartetHub.exe は、起動しようとすると Windows に止められます。"
    Write-Host "  ビルドやコードの失敗ではありません。次のどちらかで起動できるようになります。"
    Write-Host "  1. この PC で使う場合: Smart App Control をオフにする"
    Write-Host "     Windows セキュリティ > アプリとブラウザーの制御 > スマート アプリ コントロールの設定 > オフ"
    Write-Host "     2026年4月以降の更新が入った Windows 11 なら、あとからオンに戻せます。"
    Write-Host "     それより前の Windows では、オンに戻すには PC の初期化が必要です。"
    Write-Host "  2. 信頼された認証局のコード署名証明書で署名する: publish.bat --sign"
    Write-Host ""
} elseif ($sacMayBlock) {
    Write-Host "[注意] この PC の Smart App Control は評価モードです。" -ForegroundColor Yellow
    Write-Host "  いまは止められませんが、Windows が自動でオンに切り替えると、未署名の exe は起動を止められます。"
    Write-Host "  この PC で使い続けるなら、いまのうちにオフにしておくと確実です。"
    Write-Host "  Windows セキュリティ > アプリとブラウザーの制御 > スマート アプリ コントロールの設定 > オフ"
    Write-Host ""
}

if ($storeOnlyBlocks) {
    Write-Host "[要対応] 「アプリの入手先の選択」が「Microsoft Store のみ」です。" -ForegroundColor Yellow
    Write-Host "  Store 以外のアプリは「Microsoft 検証済みアプリではありません」と表示されて止められることがあります。"
    if ($aic.ByPolicy) {
        Write-Host "  組織のポリシーで指定されているため、変更は PC の管理者に相談してください。"
    } else {
        Write-Host "  設定 > アプリ > アプリの詳細設定 > アプリの入手先の選択 を「場所を選ばない」にしてください。"
    }
    Write-Host ""
}

if (-not ($sacBlocks -or $sacMayBlock -or $storeOnlyBlocks)) {
    Write-Host "[OK] この PC には、この exe の起動を止める設定は見つかりませんでした。" -ForegroundColor Green
    if ($null -ne $signature -and $signature -ne 'Trusted' -and $signature -ne 'Missing') {
        Write-Host "  ただし exe は認証局の証明書で署名されていません。"
        Write-Host "  Smart App Control がオンの別の PC では、起動を止められます。"
    }
    Write-Host ""
}

exit 0
