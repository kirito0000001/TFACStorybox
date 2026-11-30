$ErrorActionPreference = 'Stop'

# 导出包加密（2026-11-30）
#
# 钉住的是**安全性质**，不是实现细节：
#   · 容器魔数 / 版本 / 头部长度
#   · 每块 nonce = 4 字节前缀 + 8 字节块序号（GCM 要求永不重复）
#   · 头部必须作为 AAD（否则改 KdfIterations 就能降级）
#   · 明文绝不能落到工作目录
#   · 恢复码带校验位
#   · 老路径（明文 zip）必须原样保留

$root = Split-Path -Parent $PSScriptRoot
$issues = [System.Collections.Generic.List[string]]::new()

function Add-Issue([string]$message) {
    $issues.Add($message)
}

function Read-Source([string]$relativePath) {
    $path = Join-Path $root $relativePath
    if (-not (Test-Path -LiteralPath $path)) {
        Add-Issue "Missing file: $relativePath"
        return ''
    }

    return Get-Content -Raw -Encoding UTF8 -LiteralPath $path
}

$service = Read-Source 'Services\ExportEncryptionService.cs'
$models = Read-Source 'Models\ExportSecurityModels.cs'
$packaging = Read-Source 'Services\PackageSelectionService.cs'
$importing = Read-Source 'Services\ProjectPackageImportService.cs'
$workbench = Read-Source 'MainWindow.Workbench.cs'
$encUi = Read-Source 'MainWindow.ExportEncryption.cs'

# --- 1. 容器格式 ---
if ($service -notmatch '"TFACPKG1"') {
    Add-Issue 'The container magic must stay "TFACPKG1".'
}
if ($service -notmatch 'HeaderSize\s*=\s*92') {
    Add-Issue 'Header size must stay 92 bytes (field offsets are hard coded against it).'
}
if ($service -notmatch 'AesGcm') {
    Add-Issue 'The container must use AES-GCM (AEAD), not a bare block cipher.'
}

# --- 2. nonce 唯一性 ---
# GCM 的硬性要求：同一密钥下 nonce 绝不重复。
if ($service -notmatch 'WriteInt64BigEndian\(nonce\.AsSpan\(4\), chunkIndex\)') {
    Add-Issue 'Per-chunk nonce must carry the chunk index (repeaated nonces are catastrophic for GCM).'
}
if ($service -notmatch 'baseNonce') {
    Add-Issue 'Nonce must be built from a random prefix plus the chunk counter.'
}

# --- 3. 头部必须进 AAD ---
if ($service -notmatch 'header\);\s*$' -and $service -notmatch ',\s*header\);') {
    Add-Issue 'The header must be passed as GCM associated data.'
}
if ($service -notmatch 'aes\.Decrypt\(' -or $service -notmatch 'headerBuffer\);') {
    Add-Issue 'Decrypt must authenticate the header (AAD) as well.'
}

# --- 4. 口令派生 ---
if ($service -notmatch 'Pbkdf2Iterations\s*=\s*600_000') {
    Add-Issue 'PBKDF2 iterations must stay at 600,000 (OWASP baseline).'
}
if ($service -match 'Pkdf2|password\s*\r?\n?\s*\)\s*using') {
    Add-Issue 'Never use a passphrase directly as the AES key.'
}

# --- 5. 明文不落地 ---
if ($packaging -notmatch 'TryDeleteTempFile\(tempFullPath\)') {
    Add-Issue 'The plaintext zip must be deleted right after encryption.'
}
if ($encUi -notmatch 'TryDeletePlainTemp') {
    Add-Issue 'The decrypted temp package must be deleted after import.'
}
if ($workbench -notmatch 'finally[\s\S]{0,400}?TryDeletePlainTemp') {
    Add-Issue 'Import must delete the decrypted temp package in a finally block.'
}

# --- 6. 恢复码 ---
if ($models -notmatch 'Crockford|0123456789ABCDEFGHJKMNPQRSTVWXYZ') {
    Add-Issue 'Recovery code must use the Crockford Base32 alphabet (no I/L/O/U).'
}
if ($models -notmatch '校验位对不上') {
    Add-Issue 'Recovery codes must carry a checksum so a typo is caught before decryption.'
}

# --- 7. 向后兼容 ---
if ($importing -notmatch 'IsEncryptedPackage') {
    Add-Issue 'Import must detect the encrypted container before trying to open it as a zip.'
}
if ($packaging -notmatch 'shouldEncrypt') {
    Add-Issue 'Encryption must stay optional — the plaintext path has to keep working unchanged.'
}

# --- 8. 密钥不落盘到项目里 ---
foreach ($source in @(
        @{ Name = 'MainWindow.Workbench.cs'; Text = $workbench },
        @{ Name = 'MainWindow.ExportEncryption.cs'; Text = $encUi })) {
    if ($source.Text -match 'Passphrase\s*=\s*[^;]*;\s*\r?\n[^\n]*WriteProjectMeta') {
        Add-Issue "Passphrase must never be written into project metadata ($($source.Name))."
    }
}
if ($models -match 'ProjectMeta') {
    Add-Issue 'Key material must never be stored in ProjectMeta.'
}

if ($issues.Count -gt 0) {
    $issues | ForEach-Object { Write-Host "  · $_" -ForegroundColor Red }
    Write-Error "$($issues.Count) 个检查未通过（明细见上面列出的条目）。"
    exit 1
}

Write-Host 'Export encryption checks passed.'
