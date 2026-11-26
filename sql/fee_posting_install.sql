/* Fee posting: daily fee receipts go into the daily cash voucher.
   - Back Receipt (BR) becomes Bank Receipt Girls (BRG), keeping its receipts and numbers; Bank Receipt Boys (BRB) is added.
   - acc_PostingAccounts: the account each receipt series' money goes into (debit) and each fee head's income account (credit).
   - acc_PostedReceipts: which fee receipts (Feerecipt rows) are already posted, and into which voucher.
     Deleting a voucher frees its receipts to be posted again.
   - acc_FinancialYears.FeePostingFrom: the first day whose fee receipts are posted (earlier days keep the fee lines typed in Access).
   Safe to re-run. */
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

-- Receipt series: BR -> BRG, and BRB.
UPDATE dbo.tblCollectionTypes SET CollectionType = 'Bank Receipt Girls', Rem = 'BRG'
WHERE LTRIM(RTRIM(Rem)) = 'BR';
IF NOT EXISTS (SELECT 1 FROM dbo.tblCollectionTypes WHERE LTRIM(RTRIM(Rem)) = 'BRB')
    INSERT dbo.tblCollectionTypes (CollectionType, Rem, Status, isDeleted, CreatedBy, CreatedOn)
    VALUES ('Bank Receipt Boys', 'BRB', 1, 0, NULL, SYSDATETIME());
GO

IF COL_LENGTH('dbo.acc_FinancialYears', 'FeePostingFrom') IS NULL
    ALTER TABLE dbo.acc_FinancialYears ADD FeePostingFrom date NULL;
GO

IF OBJECT_ID('dbo.acc_PostingAccounts') IS NULL
    CREATE TABLE dbo.acc_PostingAccounts (
        Kind      varchar(10)   NOT NULL CONSTRAINT CK_acc_PostingAccounts_Kind CHECK (Kind IN ('Series','Head')),
        Code      varchar(20)   NOT NULL,   -- series: CR, CRB, ODG, ODB, BRG, BRB; head: Tuition, Exams, Registration, Admission, Prospectus, Fine, Other
        Label     nvarchar(50)  NOT NULL,   -- in the line description, e.g. "Cash Girls R # 1168 - 1179"
        AccountID int           NOT NULL CONSTRAINT FK_acc_PostingAccounts_Account REFERENCES dbo.acc_Accounts (AccountID),
        SortOrder int           NOT NULL CONSTRAINT DF_acc_PostingAccounts_Sort DEFAULT 0,
        CONSTRAINT PK_acc_PostingAccounts PRIMARY KEY (Kind, Code)
    );
GO

-- Defaults (only where missing): cash series into Cash in Hand, online and bank series into their campus bank.
INSERT dbo.acc_PostingAccounts (Kind, Code, Label, AccountID, SortOrder)
SELECT d.Kind, d.Code, d.Label, a.AccountID, d.SortOrder
FROM (VALUES
        ('Series', 'CR',  N'Cash Girls',   '0029', 1),
        ('Series', 'CRB', N'Cash Boys',    '0029', 2),
        ('Series', 'ODG', N'Online Girls', '0033', 3),
        ('Series', 'ODB', N'Online Boys',  '0034', 4),
        ('Series', 'BRG', N'Bank Girls',   '0033', 5),
        ('Series', 'BRB', N'Bank Boys',    '0034', 6),
        ('Head', 'Tuition',      N'Tuition fee',               '0036', 1),
        ('Head', 'Exams',        N'Exams fee and annual fund', '0060', 2),
        ('Head', 'Registration', N'Registration fee',          '0063', 3),
        ('Head', 'Admission',    N'Admission fee',             '0059', 4),
        ('Head', 'Prospectus',   N'Prospectus fee',            '0068', 5),
        ('Head', 'Fine',         N'Fine',                      '0049', 6),
        ('Head', 'Other',        N'Other fee',                 '0065', 7)
     ) d (Kind, Code, Label, AccountNo, SortOrder)
JOIN dbo.acc_Accounts a ON a.AccountNo = d.AccountNo
WHERE NOT EXISTS (SELECT 1 FROM dbo.acc_PostingAccounts p WHERE p.Kind = d.Kind AND p.Code = d.Code);
GO

IF OBJECT_ID('dbo.acc_PostedReceipts') IS NULL
    CREATE TABLE dbo.acc_PostedReceipts (
        FeeReceiptID int           NOT NULL CONSTRAINT PK_acc_PostedReceipts PRIMARY KEY,   -- Feerecipt.[Sr#]
        VoucherID    int           NOT NULL CONSTRAINT FK_acc_PostedReceipts_Voucher REFERENCES dbo.acc_Vouchers (VoucherID) ON DELETE CASCADE,
        PostedBy     nvarchar(128) NULL,
        PostedOn     datetime2(0)  NULL
    );
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_acc_PostedReceipts_Voucher')
    CREATE INDEX IX_acc_PostedReceipts_Voucher ON dbo.acc_PostedReceipts (VoucherID);
GO

