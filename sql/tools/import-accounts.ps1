<#
.SYNOPSIS
    Writes a SQL script that loads one year of the Access accounts database into the acc_ tables.

.DESCRIPTION
    Reads the Access back end read-only (DAO; Access or the Access Database Engine must be installed)
    and writes INSERT statements for acc_Accounts, acc_Vouchers and acc_VoucherLines. IDs are kept:
    AccountID, the voucher ID (Trans_head.ID) and, on each line, AccessID = table1.TransactionID.
    Run sql/accounts_install.sql first. The script it writes refuses to run if vouchers already exist.

    With -TopUp it writes a script for tables that already hold an earlier import: new accounts, vouchers and lines
    are added and the ones changed in Access since then are updated, matched on the Access IDs. Work typed in the app
    is left alone, and the script stops without saving if the two clash or the totals do not match Access.

.EXAMPLE
    .\import-accounts.ps1 -BackEnd 'Z:\Acc_Toba_2026-27\ACC_Toba_be_26-27.accdb' -Year '2026-27' -Out ..\accounts_import_2026_27.sql

.EXAMPLE
    .\import-accounts.ps1 -BackEnd '..\..\AccountingDB\ACC_Toba_be_26-27.accdb' -TopUp -Out ..\accounts_topup.sql
#>
param(
    [Parameter(Mandatory)] [string] $BackEnd,
    [string] $Year = '2026-27',
    [switch] $TopUp,
    [string] $Out = (Join-Path $PSScriptRoot "..\accounts_import_$($Year -replace '-', '_').sql")
)
$ErrorActionPreference = 'Stop'

function Q([object] $v) {
    if ($null -eq $v -or $v -is [DBNull]) { return 'NULL' }
    $s = "$v"
    if ($s.Trim().Length -eq 0) { return 'NULL' }
    return "N'" + $s.Replace("'", "''") + "'"
}
function Num([object] $v) { if ($null -eq $v -or $v -is [DBNull]) { '0' } else { ([decimal]$v).ToString([Globalization.CultureInfo]::InvariantCulture) } }
function Dt([object] $v) { if ($null -eq $v -or $v -is [DBNull]) { 'NULL' } else { "'" + ([datetime]$v).ToString('yyyy-MM-dd') + "'" } }
function Bit([object] $v) { if ($v -eq $true) { '1' } else { '0' } }

$dbe = New-Object -ComObject DAO.DBEngine.120
$db = $dbe.OpenDatabase((Resolve-Path $BackEnd).Path, $false, $true)
$sb = [System.Text.StringBuilder]::new()
function W([string] $line) { [void]$sb.AppendLine($line) }

function Rows([string] $sql) {
    $rs = $db.OpenRecordset($sql)
    $list = [System.Collections.Generic.List[object]]::new()
    while (-not $rs.EOF) {
        $row = @{}
        foreach ($f in $rs.Fields) { $row[$f.Name] = $f.Value }
        $list.Add($row)
        $rs.MoveNext()
    }
    $rs.Close()
    return , $list
}

function Batches([System.Collections.Generic.List[string]] $values, [string] $insert) {
    for ($i = 0; $i -lt $values.Count; $i += 500) {
        W $insert
        W ('    ' + (($values.GetRange($i, [Math]::Min(500, $values.Count - $i))) -join ",`r`n    ") + ';')
    }
}

$accounts = Rows 'SELECT AccountID, AccountNumber, AccountName, AccountTypeID, SubTypeCode, CareOf, Moble, Mobile2, PTCL, PTCL2, Address FROM Accounts ORDER BY AccountID'
$heads = Rows 'SELECT ID, TransactionDate, Type, Folio FROM Trans_head ORDER BY ID'
$lines = Rows 'SELECT TransactionID, Trans_Head, AccountID, TransactionDescription, DepositAmount, WithdrawalAmount, BillNo, DueDays, chqDate, OK, Chk FROM table1 ORDER BY Trans_Head, TransactionID'
# An account row left completely empty in Access (no name, no type) is not an account, unless a line uses it.
$used = @{}
foreach ($l in $lines) { $used["$($l.AccountID)"] = $true }
$kept = [System.Collections.Generic.List[object]]::new()
foreach ($a in $accounts) {
    if ("$($a.AccountName)".Trim() -or "$($a.AccountTypeID)" -or $used["$($a.AccountID)"]) { $kept.Add($a) } else { "Skipped empty account row $($a.AccountID)." }
}
$accounts = $kept
$headIds = @{}
foreach ($h in $heads) { $headIds[[int]$h.ID] = $true }

W "/* Accounts $Year imported from $([IO.Path]::GetFileName($BackEnd)) on $(Get-Date -Format 'dd/MM/yyyy HH:mm')."
W "   $($accounts.Count) accounts, $($heads.Count) vouchers, $($lines.Count) lines. Made by sql/tools/import-accounts.ps1; run accounts_install.sql first. */"
W 'SET NOCOUNT ON;'
W 'SET XACT_ABORT ON;'
if (-not $TopUp) {
    W "IF EXISTS (SELECT 1 FROM dbo.acc_Vouchers) OR EXISTS (SELECT 1 FROM dbo.acc_VoucherLines)"
    W "BEGIN RAISERROR('Vouchers already exist: the import runs only into empty accounts tables.', 16, 1); SET NOEXEC ON; END"
    W 'GO'
    W 'BEGIN TRANSACTION;'
}
W "DECLARE @year int = (SELECT YearID FROM dbo.acc_FinancialYears WHERE Name = '$Year');"
W "IF @year IS NULL BEGIN RAISERROR('Financial year $Year is missing.', 16, 1); IF @@TRANCOUNT > 0 ROLLBACK; RETURN; END"
if ($TopUp) {
    W 'SELECT AccountID, AccountNo, Name, AccountTypeID, SubTypeID, Kind, CareOf, Mobile, Mobile2, Phone, Phone2, Address, IsActive, CreatedBy, CreatedOn INTO #acc FROM dbo.acc_Accounts WHERE 1 = 0 UNION ALL SELECT TOP 0 AccountID, AccountNo, Name, AccountTypeID, SubTypeID, Kind, CareOf, Mobile, Mobile2, Phone, Phone2, Address, IsActive, CreatedBy, CreatedOn FROM dbo.acc_Accounts;'
    W 'SELECT VoucherID, YearID, VoucherNo, VoucherType, VoucherDate, Folio, Narration, CreatedBy, CreatedOn INTO #v FROM dbo.acc_Vouchers WHERE 1 = 0 UNION ALL SELECT TOP 0 VoucherID, YearID, VoucherNo, VoucherType, VoucherDate, Folio, Narration, CreatedBy, CreatedOn FROM dbo.acc_Vouchers;'
    W 'SELECT VoucherID, LineNumber, AccountID, Description, BillNo, ChequeNo, ChequeDate, Debit, Credit, IsOk, IsCleared, Source, AccessID INTO #l FROM dbo.acc_VoucherLines WHERE 1 = 0;'
}
$toAcc, $toV, $toL = if ($TopUp) { '#acc', '#v', '#l' } else { 'dbo.acc_Accounts', 'dbo.acc_Vouchers', 'dbo.acc_VoucherLines' }
W ''

# Accounts: kept by ID. Cash & banks become Cash (Cash in Hand) or Bank (the rest).
if (-not $TopUp) { W 'DELETE dbo.acc_Accounts;' }
if (-not $TopUp) { W 'SET IDENTITY_INSERT dbo.acc_Accounts ON;' }
$values = [System.Collections.Generic.List[string]]::new()
foreach ($a in $accounts) {
    $sub = if ($a.SubTypeCode -is [DBNull] -or $null -eq $a.SubTypeCode) { 'NULL' } else { "$($a.SubTypeCode)" }
    $kind = if ("$($a.SubTypeCode)" -eq '5') { if ("$($a.AccountName)" -match 'cash in hand') { 1 } else { 2 } } else { 0 }
    $values.Add("($($a.AccountID), $(Q $a.AccountNumber), $(Q $a.AccountName), $($a.AccountTypeID), $sub, $kind, $(Q $a.CareOf), $(Q $a.Moble), $(Q $a.Mobile2), $(Q $a.PTCL), $(Q $a.PTCL2), $(Q $a.Address), 1, N'Access import', SYSDATETIME())")
}
Batches $values "INSERT $toAcc (AccountID, AccountNo, Name, AccountTypeID, SubTypeID, Kind, CareOf, Mobile, Mobile2, Phone, Phone2, Address, IsActive, CreatedBy, CreatedOn) VALUES"
if (-not $TopUp) { W 'SET IDENTITY_INSERT dbo.acc_Accounts OFF;' }
W ''

# Vouchers: Access has one "Cash" voucher per day; the first one holds the opening balances.
$first = ($heads | Select-Object -First 1).ID
if (-not $TopUp) { W 'SET IDENTITY_INSERT dbo.acc_Vouchers ON;' }
$values = [System.Collections.Generic.List[string]]::new()
foreach ($h in $heads) {
    $opening = $h.ID -eq $first
    $type = if ($opening) { 'Opening' } else { 'Daily' }
    $date = [datetime]$h.TransactionDate
    $narr = if ($opening) { 'Opening balances' } else { "Daily cash sheet $($date.ToString('dd/MM/yyyy'))" }
    $folio = if ($h.Folio -is [DBNull] -or $null -eq $h.Folio) { 'NULL' } else { "$($h.Folio)" }
    $values.Add("($($h.ID), @year, $($h.ID), '$type', $(Dt $h.TransactionDate), $folio, N'$narr', N'Access import', SYSDATETIME())")
}
Batches $values "INSERT $toV (VoucherID, YearID, VoucherNo, VoucherType, VoucherDate, Folio, Narration, CreatedBy, CreatedOn) VALUES"
if (-not $TopUp) { W 'SET IDENTITY_INSERT dbo.acc_Vouchers OFF;' }
W ''

# Lines, numbered within each voucher. DueDays held the cheque number. A line whose voucher is missing keeps no voucher.
$values = [System.Collections.Generic.List[string]]::new()
$no = @{}
foreach ($l in $lines) {
    $head = if ($l.Trans_Head -is [DBNull] -or $null -eq $l.Trans_Head -or -not $headIds.ContainsKey([int]$l.Trans_Head)) { $null } else { [int]$l.Trans_Head }
    $key = if ($null -eq $head) { 0 } else { $head }
    $no[$key] = 1 + [int]$no[$key]
    $voucher = if ($null -eq $head) { 'NULL' } else { "$head" }
    $chq = if ($l.DueDays -is [DBNull] -or $null -eq $l.DueDays) { 'NULL' } else { "N'$($l.DueDays)'" }
    $values.Add("($voucher, $($no[$key]), $($l.AccountID), $(Q $l.TransactionDescription), $(Q $l.BillNo), $chq, $(Dt $l.chqDate), $(Num $l.DepositAmount), $(Num $l.WithdrawalAmount), $(Bit $l.OK), $(Bit $l.Chk), 'Import', $($l.TransactionID))")
}
Batches $values "INSERT $toL (VoucherID, LineNumber, AccountID, Description, BillNo, ChequeNo, ChequeDate, Debit, Credit, IsOk, IsCleared, Source, AccessID) VALUES"
W ''
if ($TopUp) {
    $debit = ($lines | ForEach-Object { [decimal](Num $_.DepositAmount) } | Measure-Object -Sum).Sum
    $credit = ($lines | ForEach-Object { [decimal](Num $_.WithdrawalAmount) } | Measure-Object -Sum).Sum
    W @'
BEGIN TRANSACTION;

-- Stop if something typed in the app would be overwritten.
IF EXISTS (SELECT 1 FROM #v n JOIN dbo.acc_Vouchers o ON o.VoucherID = n.VoucherID OR (o.YearID = n.YearID AND o.VoucherNo = n.VoucherNo)
           WHERE o.VoucherID <> n.VoucherID OR o.VoucherNo <> n.VoucherNo OR o.YearID <> n.YearID OR ISNULL(o.CreatedBy, '') <> 'Access import' OR o.UpdatedBy IS NOT NULL)
    THROW 50001, 'A voucher typed or changed in the app has the same number as one in Access. Nothing was saved.', 1;
IF EXISTS (SELECT 1 FROM #acc n JOIN dbo.acc_Accounts o ON o.AccountID = n.AccountID OR o.AccountNo = n.AccountNo
           WHERE o.AccountID <> n.AccountID OR ISNULL(o.CreatedBy, '') <> 'Access import' OR o.UpdatedBy IS NOT NULL)
    THROW 50002, 'An account added or changed in the app clashes with one in Access. Nothing was saved.', 1;
IF EXISTS (SELECT 1 FROM dbo.acc_VoucherLines o LEFT JOIN #l n ON n.AccessID = o.AccessID
           WHERE o.Source = 'Import' AND o.ChangedBy IS NOT NULL
             AND (n.AccessID IS NULL OR o.AccountID <> n.AccountID OR o.Debit <> n.Debit OR o.Credit <> n.Credit OR ISNULL(o.Description, '') <> ISNULL(n.Description, '')))
    THROW 50003, 'An imported line was changed in the app and differs from Access. Nothing was saved.', 1;
IF EXISTS (SELECT 1 FROM dbo.acc_FinancialYears WHERE YearID = @year AND IsClosed = 1)
    THROW 50004, 'The financial year is closed. Nothing was saved.', 1;

DECLARE @aNew int, @aUpd int, @vNew int, @vUpd int, @vDel int, @lNew int, @lUpd int, @lDel int;

UPDATE o SET AccountNo = n.AccountNo, Name = n.Name, AccountTypeID = n.AccountTypeID, SubTypeID = n.SubTypeID, Kind = n.Kind, CareOf = n.CareOf,
             Mobile = n.Mobile, Mobile2 = n.Mobile2, Phone = n.Phone, Phone2 = n.Phone2, Address = n.Address
FROM dbo.acc_Accounts o JOIN #acc n ON n.AccountID = o.AccountID
WHERE EXISTS (SELECT o.AccountNo, o.Name, o.AccountTypeID, o.SubTypeID, o.Kind, o.CareOf, o.Mobile, o.Mobile2, o.Phone, o.Phone2, o.Address
              EXCEPT SELECT n.AccountNo, n.Name, n.AccountTypeID, n.SubTypeID, n.Kind, n.CareOf, n.Mobile, n.Mobile2, n.Phone, n.Phone2, n.Address);
SET @aUpd = @@ROWCOUNT;
SET IDENTITY_INSERT dbo.acc_Accounts ON;
INSERT dbo.acc_Accounts (AccountID, AccountNo, Name, AccountTypeID, SubTypeID, Kind, CareOf, Mobile, Mobile2, Phone, Phone2, Address, IsActive, CreatedBy, CreatedOn)
SELECT AccountID, AccountNo, Name, AccountTypeID, SubTypeID, Kind, CareOf, Mobile, Mobile2, Phone, Phone2, Address, IsActive, CreatedBy, CreatedOn
FROM #acc n WHERE NOT EXISTS (SELECT 1 FROM dbo.acc_Accounts o WHERE o.AccountID = n.AccountID) ORDER BY AccountID;
SET @aNew = @@ROWCOUNT;
SET IDENTITY_INSERT dbo.acc_Accounts OFF;

UPDATE o SET VoucherType = n.VoucherType, VoucherDate = n.VoucherDate, Folio = n.Folio, Narration = n.Narration
FROM dbo.acc_Vouchers o JOIN #v n ON n.VoucherID = o.VoucherID
WHERE EXISTS (SELECT o.VoucherType, o.VoucherDate, o.Folio, o.Narration EXCEPT SELECT n.VoucherType, n.VoucherDate, n.Folio, n.Narration);
SET @vUpd = @@ROWCOUNT;
SET IDENTITY_INSERT dbo.acc_Vouchers ON;
INSERT dbo.acc_Vouchers (VoucherID, YearID, VoucherNo, VoucherType, VoucherDate, Folio, Narration, CreatedBy, CreatedOn)
SELECT VoucherID, YearID, VoucherNo, VoucherType, VoucherDate, Folio, Narration, CreatedBy, CreatedOn
FROM #v n WHERE NOT EXISTS (SELECT 1 FROM dbo.acc_Vouchers o WHERE o.VoucherID = n.VoucherID) ORDER BY VoucherID;
SET @vNew = @@ROWCOUNT;
SET IDENTITY_INSERT dbo.acc_Vouchers OFF;

UPDATE o SET VoucherID = n.VoucherID, LineNumber = n.LineNumber, AccountID = n.AccountID, Description = n.Description, BillNo = n.BillNo, ChequeNo = n.ChequeNo,
             ChequeDate = n.ChequeDate, Debit = n.Debit, Credit = n.Credit, IsOk = n.IsOk, IsCleared = n.IsCleared
FROM dbo.acc_VoucherLines o JOIN #l n ON n.AccessID = o.AccessID
WHERE o.Source = 'Import'
  AND EXISTS (SELECT o.VoucherID, o.LineNumber, o.AccountID, o.Description, o.BillNo, o.ChequeNo, o.ChequeDate, o.Debit, o.Credit, o.IsOk, o.IsCleared
              EXCEPT SELECT n.VoucherID, n.LineNumber, n.AccountID, n.Description, n.BillNo, n.ChequeNo, n.ChequeDate, n.Debit, n.Credit, n.IsOk, n.IsCleared);
SET @lUpd = @@ROWCOUNT;
INSERT dbo.acc_VoucherLines (VoucherID, LineNumber, AccountID, Description, BillNo, ChequeNo, ChequeDate, Debit, Credit, IsOk, IsCleared, Source, AccessID)
SELECT VoucherID, LineNumber, AccountID, Description, BillNo, ChequeNo, ChequeDate, Debit, Credit, IsOk, IsCleared, Source, AccessID
FROM #l n WHERE NOT EXISTS (SELECT 1 FROM dbo.acc_VoucherLines o WHERE o.Source = 'Import' AND o.AccessID = n.AccessID) ORDER BY VoucherID, LineNumber;
SET @lNew = @@ROWCOUNT;

-- Lines and vouchers deleted in Access since the last import.
DELETE o FROM dbo.acc_VoucherLines o WHERE o.Source = 'Import' AND NOT EXISTS (SELECT 1 FROM #l n WHERE n.AccessID = o.AccessID);
SET @lDel = @@ROWCOUNT;
DELETE o FROM dbo.acc_Vouchers o WHERE o.YearID = @year AND o.CreatedBy = 'Access import' AND NOT EXISTS (SELECT 1 FROM #v n WHERE n.VoucherID = o.VoucherID)
    AND NOT EXISTS (SELECT 1 FROM dbo.acc_VoucherLines l WHERE l.VoucherID = o.VoucherID);
SET @vDel = @@ROWCOUNT;
'@
    W "IF (SELECT COUNT(*) FROM dbo.acc_VoucherLines WHERE Source = 'Import') <> $($lines.Count)"
    W "   OR (SELECT COUNT(*) FROM dbo.acc_Vouchers WHERE CreatedBy = 'Access import') <> $($heads.Count)"
    W "   OR (SELECT SUM(Debit) FROM dbo.acc_VoucherLines WHERE Source = 'Import') <> $(Num $debit)"
    W "   OR (SELECT SUM(Credit) FROM dbo.acc_VoucherLines WHERE Source = 'Import') <> $(Num $credit)"
    W "    THROW 50005, 'The totals do not match Access. Nothing was saved.', 1;"
    W "PRINT CONCAT('Accounts: ', @aNew, ' new, ', @aUpd, ' updated. Vouchers: ', @vNew, ' new, ', @vUpd, ' updated, ', @vDel, ' deleted. Lines: ', @lNew, ' new, ', @lUpd, ' updated, ', @lDel, ' deleted.');"
    W ''
}
W 'COMMIT;'
W "DECLARE @a int = (SELECT COUNT(*) FROM dbo.acc_Accounts), @v int = (SELECT COUNT(*) FROM dbo.acc_Vouchers), @l int = (SELECT COUNT(*) FROM dbo.acc_VoucherLines);"
W "PRINT CONCAT('Imported: ', @a, ' accounts, ', @v, ' vouchers, ', @l, ' lines.');"
W 'GO'
W 'SET NOEXEC OFF;'
W 'GO'

$db.Close()
[IO.File]::WriteAllText([IO.Path]::GetFullPath($Out), $sb.ToString(), [Text.UTF8Encoding]::new($true))
"Wrote $Out : $($accounts.Count) accounts, $($heads.Count) vouchers, $($lines.Count) lines."
