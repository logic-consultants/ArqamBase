/* The Manager role, and the log of class promotions (used by Undo last on the Promotion screen). Safe to re-run.
   Run after sql/role_permissions_install.sql. */
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET XACT_ABORT ON;
GO

IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_AppUsers_Role' AND definition NOT LIKE '%Manager%')
BEGIN
    BEGIN TRANSACTION;
    ALTER TABLE dbo.AppUsers DROP CONSTRAINT CK_AppUsers_Role;
    ALTER TABLE dbo.AppUsers WITH CHECK ADD CONSTRAINT CK_AppUsers_Role
        CHECK (RoleName IN ('Admin','Manager','FeeClerk','Admissions','ReadOnly','Coordinator','TeacherInCharge','Accountant'));
    COMMIT;
END
GO

IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_AppRolePermissions_Role' AND definition NOT LIKE '%Manager%')
BEGIN
    BEGIN TRANSACTION;
    ALTER TABLE dbo.AppRolePermissions DROP CONSTRAINT CK_AppRolePermissions_Role;
    ALTER TABLE dbo.AppRolePermissions WITH CHECK ADD CONSTRAINT CK_AppRolePermissions_Role
        CHECK (RoleName IN ('Manager','FeeClerk','Admissions','ReadOnly','Coordinator','TeacherInCharge','Accountant'));
    COMMIT;
END
GO

-- One row for each student promoted, with what the student's record said before, so a promotion can be undone.
IF OBJECT_ID('dbo.tblClassPromotions') IS NULL
BEGIN
    CREATE TABLE dbo.tblClassPromotions (
        PromotionID      int              IDENTITY(1,1) NOT NULL CONSTRAINT PK_tblClassPromotions PRIMARY KEY,
        BatchID          uniqueidentifier NOT NULL,   -- the students promoted together
        PromotedOn       datetime2(0)     NOT NULL,
        PromotedBy       nvarchar(50)     NOT NULL,
        PromotionDate    date             NOT NULL,
        StudentID        int              NOT NULL,   -- Students.CC
        FromClassID      int              NOT NULL,
        FromSectionID    int              NULL,
        ToClassID        int              NULL,       -- NULL: passed out
        ToSectionID      int              NULL,
        OldPromotionDate nvarchar(255)    NULL,
        OldPreviousClass float            NULL,
        OldLeavingType   nvarchar(255)    NULL,
        OldLeavingDate   date             NULL,
        OldLeavingReason nvarchar(255)    NULL,
        OldFee           int              NULL,       -- monthly fee before and after; NULL when the fee was not changed
        NewFee           int              NULL,
        UndoneOn         datetime2(0)     NULL,
        UndoneBy         nvarchar(50)     NULL
    );
    CREATE INDEX IX_tblClassPromotions_Batch ON dbo.tblClassPromotions (BatchID);
    CREATE INDEX IX_tblClassPromotions_Student ON dbo.tblClassPromotions (StudentID, PromotionDate);
END
GO
