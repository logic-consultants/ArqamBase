/* Paid leave for staff attendance (status V, shown as "Paid leave"). Run as a database owner after attendance_roles_install.sql.
   Safe to re-run. The salary sheet deducts only days marked A or L, so a paid leave is paid like a day present.
   A paid leave must have its reason in Remarks. */
SET NOCOUNT ON;
IF NOT EXISTS (SELECT 1 FROM dbo.tblAttendanceStatus WHERE StatusCode = 'V')
    INSERT dbo.tblAttendanceStatus (StatusCode, StatusName, CountsAsPresent, SortOrder) VALUES ('V', N'Paid leave', 0, 5);
GO
IF OBJECT_ID('dbo.CK_StaffAtt_PaidLeaveReason') IS NULL
    ALTER TABLE dbo.tblStaffAttendance WITH CHECK ADD CONSTRAINT CK_StaffAtt_PaidLeaveReason
        CHECK (StatusCode <> 'V' OR LEN(LTRIM(RTRIM(ISNULL(Remarks, N'')))) > 0);
GO
SELECT StatusCode, StatusName, CountsAsPresent, SortOrder FROM dbo.tblAttendanceStatus ORDER BY SortOrder;
