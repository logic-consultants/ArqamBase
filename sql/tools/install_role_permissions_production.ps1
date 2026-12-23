# Installs role permissions on production (ArqamBase_be): COPY_ONLY backup first, then sql/role_permissions_install.sql,
# then a verification. Everything goes into sql/logs/<date>_production_role_permissions.log. Stops at the first failure.
# Run with a Windows login that is db_owner on ArqamBase_be, or pass -Login <SQL login>: the password is asked for here
# (typed by the person running it, never stored) and only used for this run.
param([string]$Login)
$ErrorActionPreference = 'Stop'
$auth = @('-E')
$savedPassword = $env:SQLCMDPASSWORD
if ($Login) {
    $secure = Read-Host "Password for SQL login $Login" -AsSecureString
    $env:SQLCMDPASSWORD = [System.Net.NetworkCredential]::new('', $secure).Password
    $auth = @('-U', $Login)
}
$root = Split-Path (Split-Path $PSScriptRoot)
$stamp = Get-Date -Format 'yyyy-MM-dd'
$log = Join-Path $root "sql\logs\${stamp}_production_role_permissions.log"
$install = Join-Path $root 'sql\role_permissions_install.sql'
$backup = "ArqamBase_be_before_role_permissions_$stamp.bak"

function Write-Log([string]$text) { $text | Out-File -FilePath $log -Append -Encoding utf8; Write-Host $text }
function Invoke-Step([string]$title, [string[]]$sqlArgs) {
    Write-Log ""
    Write-Log "== $title"
    $out = & sqlcmd -S DAS-SVR -d ArqamBase_be @auth -I -b -W -s '|' @sqlArgs 2>&1 | Out-String
    Write-Log $out.TrimEnd()
    Write-Log "exit code: $LASTEXITCODE"
    if ($LASTEXITCODE -ne 0) { throw "$title failed; see $log" }
}

$who = if ($Login) { "SQL login $Login" } else { "Windows login $env:USERNAME" }
try {
Write-Log "== $(Get-Date -Format 'dd/MM/yyyy HH:mm:ss') ArqamBase_be: role_permissions_install.sql ($who)"
Invoke-Step 'Backup (COPY_ONLY)' @('-Q', "BACKUP DATABASE ArqamBase_be TO DISK = N'$backup' WITH COPY_ONLY, INIT, CHECKSUM, STATS = 25")
Invoke-Step 'Install' @('-i', $install)
Invoke-Step 'Verification, production' @('-Q', @"
SET NOCOUNT ON;
SELECT c.name, t.name type, c.max_length, c.is_nullable FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
WHERE c.object_id = OBJECT_ID('dbo.AppRolePermissions') ORDER BY c.column_id;
SELECT name FROM sys.objects WHERE parent_object_id = OBJECT_ID('dbo.AppRolePermissions') ORDER BY name;
SELECT (SELECT COUNT(*) FROM dbo.AppRolePermissions) permissionRows;
SELECT TOP 1 physical_device_name, backup_finish_date FROM msdb.dbo.backupset s JOIN msdb.dbo.backupmediafamily m ON m.media_set_id = s.media_set_id
WHERE s.database_name = 'ArqamBase_be' ORDER BY backup_finish_date DESC;
"@)
Write-Log ""
Write-Log "Done. Log: $log"
}
finally { $env:SQLCMDPASSWORD = $savedPassword }
