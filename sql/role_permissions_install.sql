/* Role permissions: which screens each role sees (CanView) and may change (CanChange), set by an Admin on the
   Permissions screen. A role/screen with no row keeps the app's built-in rights, so nothing changes until an Admin
   saves. The Admin role always has every right and is never stored. Safe to re-run. */
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID('dbo.AppRolePermissions') IS NULL
    CREATE TABLE dbo.AppRolePermissions (
        RoleName  varchar(20)   NOT NULL,
        ScreenKey varchar(40)   NOT NULL,
        CanView   bit           NOT NULL,
        CanChange bit           NOT NULL,
        ChangedBy nvarchar(50)  NULL,
        ChangedOn datetime2(0)  NULL,
        CONSTRAINT PK_AppRolePermissions PRIMARY KEY (RoleName, ScreenKey),
        CONSTRAINT CK_AppRolePermissions_Role CHECK (RoleName IN ('FeeClerk','Admissions','ReadOnly','Coordinator','TeacherInCharge','Accountant')),
        CONSTRAINT CK_AppRolePermissions_Change CHECK (CanChange = 0 OR CanView = 1)
    );
GO
