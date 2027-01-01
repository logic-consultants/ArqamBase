/* Ticks "Working currently" (Staff.Flag) for six staff the school confirmed on 28/12/2026 are working: Bakhtawar (30), Ayman Ghous,
   Hina Naz, Fatima Akhtar, Hammad Raza, Abdul Rehman. Only these rows, and only while they have no leaving date. Safe to re-run.
   Their attendance marks are not changed. */
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @who TABLE (id int PRIMARY KEY, name nvarchar(50));
INSERT @who VALUES (30, N'Bakhtawar'), (46, N'Ayman Ghous'), (47, N'Hina Naz'), (51, N'Fatima Akhtar'), (73, N'Hammad Raza'), (89, N'Abdul Rehman');
IF (SELECT COUNT(*) FROM dbo.Staff s JOIN @who w ON w.id = s.TeachersID AND LTRIM(RTRIM(s.FirstName)) = w.name WHERE s.SLDate IS NULL AND s.isDeleted = 0) <> 6
    THROW 50001, 'The six staff were not all found as expected; nothing changed.', 1;
UPDATE s SET Flag = 1 FROM dbo.Staff s JOIN @who w ON w.id = s.TeachersID WHERE ISNULL(CAST(s.Flag AS int), 0) = 0;
PRINT CONCAT(@@ROWCOUNT, ' staff updated');
SELECT s.TeachersID, s.FirstName, s.Flag FROM dbo.Staff s JOIN @who w ON w.id = s.TeachersID ORDER BY 1;
