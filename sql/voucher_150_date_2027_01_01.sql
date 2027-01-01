/* Voucher 150 (folio 94) was typed in Access as 03/12/2026; its correct date is 30/12/2026, confirmed by the user on 01/01/2027.
   Changes only the date and the date in the narration. Safe to run again. */
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF EXISTS (SELECT 1 FROM dbo.acc_Vouchers WHERE VoucherID = 150 AND VoucherDate = '2026-12-30' AND Folio = 94)
    PRINT 'Voucher 150 is already dated 30/12/2026.';
ELSE
BEGIN
    BEGIN TRANSACTION;
    IF EXISTS (SELECT 1 FROM dbo.acc_Vouchers WHERE VoucherType = 'Daily' AND VoucherDate = '2026-12-30')
        THROW 50001, 'There is already a daily voucher for 30/12/2026. Nothing was changed.', 1;
    UPDATE dbo.acc_Vouchers SET VoucherDate = '2026-12-30', Narration = N'Daily cash sheet 30/12/2026'
    WHERE VoucherID = 150 AND VoucherNo = 150 AND VoucherType = 'Daily' AND VoucherDate = '2026-12-03' AND Folio = 94
      AND Narration = N'Daily cash sheet 03/12/2026' AND UpdatedBy IS NULL;
    IF @@ROWCOUNT <> 1 THROW 50002, 'Voucher 150 is not as expected. Nothing was changed.', 1;
    COMMIT;
    PRINT 'Voucher 150 moved from 03/12/2026 to 30/12/2026.';
END
