param(
    [string]$ServerInstance = "DESKTOP-DRNQBST",
    [Parameter(Mandatory = $true)]
    [string]$BackupPath,
    [string]$TargetDatabase = "QuanLySanBai_RestoreDrill",
    [switch]$Replace
)

$ErrorActionPreference = "Stop"

$fullBak = [System.IO.Path]::GetFullPath($BackupPath)
if (-not (Test-Path $fullBak)) {
    throw "Backup file not found: $fullBak"
}

$escapedBak = $fullBak.Replace("'", "''")
$escapedTarget = $TargetDatabase.Replace("]", "]]")
$escapedTargetLiteral = $TargetDatabase.Replace("'", "''")

# Read default instance data & log paths
$pathRows = & sqlcmd -S $ServerInstance -d master -E -C -I -b -h -1 -W -s "|" -Q "SET NOCOUNT ON; SELECT CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(512)), CAST(SERVERPROPERTY('InstanceDefaultLogPath') AS nvarchar(512));"
if ($LASTEXITCODE -ne 0) {
    throw "Failed to query SQL Server default paths."
}
$pathLine = ($pathRows | Where-Object { $_ -match "\|" } | Select-Object -First 1)
$parts = $pathLine.Split("|")
$dataDir = $parts[0].Trim()
$logDir = $parts[1].Trim()
if ([string]::IsNullOrWhiteSpace($dataDir)) { $dataDir = Split-Path -Parent $fullBak }
if ([string]::IsNullOrWhiteSpace($logDir)) { $logDir = $dataDir }

# Read logical file names from backup
$fileRows = & sqlcmd -S $ServerInstance -d master -E -C -I -b -h -1 -W -s "|" -Q "SET NOCOUNT ON; EXEC(N'RESTORE FILELISTONLY FROM DISK = N''$($escapedBak.Replace("'", "''"))''');"
if ($LASTEXITCODE -ne 0) {
    throw "Failed to inspect RESTORE FILELISTONLY."
}

$moves = @()
$dataIdx = 0
foreach ($line in $fileRows) {
    if ($line -notmatch "\|") { continue }
    $cols = $line.Split("|")
    if ($cols.Length -lt 3) { continue }
    $logical = $cols[0].Trim()
    $type = $cols[2].Trim().ToUpperInvariant()
    if ([string]::IsNullOrWhiteSpace($logical)) { continue }
    if ($type -eq "L") {
        $phys = Join-Path $logDir "${TargetDatabase}_log.ldf"
    } else {
        $suffix = if ($dataIdx -eq 0) { "" } else { "_$dataIdx" }
        $phys = Join-Path $dataDir "${TargetDatabase}${suffix}.mdf"
        $dataIdx++
    }
    $moves += "MOVE N'$($logical.Replace("'", "''"))' TO N'$($phys.Replace("'", "''"))'"
}

if ($moves.Count -eq 0) {
    throw "Could not extract logical file names from backup."
}

$prep = ""
if ($Replace) {
    $prep = "IF DB_ID(N'$escapedTargetLiteral') IS NOT NULL ALTER DATABASE [$escapedTarget] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; "
}

$replaceOpt = if ($Replace) { ", REPLACE" } else { "" }
$restoreSql = "${prep}RESTORE DATABASE [$escapedTarget] FROM DISK = N'$escapedBak' WITH $($moves -join ', ')$replaceOpt, STATS = 25; ALTER DATABASE [$escapedTarget] SET MULTI_USER;"

Write-Host "Restoring [$fullBak] to [$TargetDatabase] on [$ServerInstance]..."
& sqlcmd -S $ServerInstance -d master -E -C -I -b -Q $restoreSql
if ($LASTEXITCODE -ne 0) {
    throw "Restore failed with exit code $LASTEXITCODE."
}

Write-Host "Restore succeeded into [$TargetDatabase]."
