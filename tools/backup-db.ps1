param(
    [string]$ServerInstance = "DESKTOP-DRNQBST",
    [string]$Database = "QuanLySanBai",
    [string]$OutputPath = ""
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $repoRoot = Split-Path -Parent $PSScriptRoot
    $stamp = Get-Date -Format "yyyyMMdd_HHmmss"
    $OutputPath = Join-Path $repoRoot ".artifacts\backup\${Database}_${stamp}.bak"
}

$fullOut = [System.IO.Path]::GetFullPath($OutputPath)
$outDir = Split-Path -Parent $fullOut
if (-not (Test-Path $outDir)) {
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null
}

$escapedDb = $Database.Replace("]", "]]")
$escapedPath = $fullOut.Replace("'", "''")
$query = "BACKUP DATABASE [$escapedDb] TO DISK = N'$escapedPath' WITH COPY_ONLY, INIT, CHECKSUM, NAME = N'$escapedDb Full Copy-Only Backup';"

Write-Host "Backing up [$Database] on [$ServerInstance] to $fullOut ..."
& sqlcmd -S $ServerInstance -d master -E -C -I -b -Q $query
if ($LASTEXITCODE -ne 0) {
    throw "Backup failed with exit code $LASTEXITCODE."
}

$verifyQuery = "RESTORE VERIFYONLY FROM DISK = N'$escapedPath' WITH CHECKSUM;"
& sqlcmd -S $ServerInstance -d master -E -C -I -b -Q $verifyQuery
if ($LASTEXITCODE -ne 0) {
    throw "Backup verification failed with exit code $LASTEXITCODE."
}

$info = Get-Item $fullOut
Write-Host ("Backup & VERIFYONLY succeeded: {0} ({1:N0} bytes)" -f $info.FullName, $info.Length)
