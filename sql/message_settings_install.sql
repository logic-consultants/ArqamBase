/* Message settings: the WhatsApp (Girls and Boys), email and SMS accounts, entered once by an Admin on the Message settings
   screen and used by every computer. One row; Data is encrypted by the app (AES), so it cannot be read in SQL Server or
   from a backup alone. Until the row is saved, each computer keeps using its own earlier settings. Safe to re-run. */
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID('dbo.tblMessageSettings') IS NULL
    CREATE TABLE dbo.tblMessageSettings (
        SettingsID int            NOT NULL CONSTRAINT PK_tblMessageSettings PRIMARY KEY
                                           CONSTRAINT CK_tblMessageSettings_OneRow CHECK (SettingsID = 1),
        Data       varbinary(max) NOT NULL,
        UpdatedBy  nvarchar(128)  NULL,
        UpdatedOn  datetime2(0)   NULL
    );
GO
