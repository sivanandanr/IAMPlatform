-- DL-116: the API's own Lifecycle login on SQL Server, read-only, narrower than the Lifecycle module login (which writes HR events and
-- joiner plans and appends audit). The API reads joiner plans for the SoD check and HR events and plans for the audit trace, nothing
-- more. Run as a server administrator, connected to the IAM database, after the Lifecycle migrations. Re-run after any later Lifecycle
-- migration that changes these tables. Idempotent. Runbook: docs/runbooks/LOCAL_ENVIRONMENT.md.
--
-- Inputs, bound as parameters by the caller and never concatenated into SQL text:
--   @ReaderLogin     the login name, lower-case letters, digits and _ (for example iam_app_lifecycle_reader)
--   @ReaderPassword  16 to 128 characters (QUOTENAME's limit); keep it in the API's secret configuration only
--
-- Grants SELECT on HrEvent, JoinerPlan and JoinerPlanItem only: no INSERT, UPDATE or DELETE anywhere, no audit role, nothing on
-- AnonymisedEmployee.
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF @ReaderLogin IS NULL OR LEN(@ReaderLogin) > 63 OR @ReaderLogin COLLATE Latin1_General_100_BIN2 NOT LIKE '[a-z]%' OR @ReaderLogin COLLATE Latin1_General_100_BIN2 LIKE '%[^a-z0-9_]%'
    THROW 50311, 'Invalid Lifecycle reader login name.', 1;
IF @ReaderPassword IS NULL OR LEN(@ReaderPassword) < 16 OR LEN(@ReaderPassword) > 128
    THROW 50312, 'The Lifecycle reader login password must be 16 to 128 characters.', 1;
IF OBJECT_ID(N'[lifecycle].[JoinerPlanItem]') IS NULL
    THROW 50313, 'The lifecycle schema is not migrated to DL-114 yet; run the Lifecycle migrations first.', 1;
-- Never a module or writer login: one that appends audit or owns a schema would keep its write rights here.
IF USER_ID(@ReaderLogin) IS NOT NULL AND (IS_ROLEMEMBER(N'iam_audit_writer', @ReaderLogin) = 1
    OR EXISTS (SELECT 1 FROM sys.schemas WHERE principal_id = USER_ID(@ReaderLogin)))
    THROW 50314, 'That login writes or owns a schema; choose a dedicated reader login.', 1;

DECLARE @sql nvarchar(max);

IF SUSER_ID(@ReaderLogin) IS NULL
BEGIN
    SET @sql = N'CREATE LOGIN ' + QUOTENAME(@ReaderLogin) + N' WITH PASSWORD = ' + QUOTENAME(@ReaderPassword, CHAR(39)) + N', CHECK_POLICY = ON;';
    EXEC sys.sp_executesql @sql;
END
ELSE
BEGIN
    SET @sql = N'ALTER LOGIN ' + QUOTENAME(@ReaderLogin) + N' WITH PASSWORD = ' + QUOTENAME(@ReaderPassword, CHAR(39)) + N';';
    EXEC sys.sp_executesql @sql;
END;
IF USER_ID(@ReaderLogin) IS NULL
BEGIN
    SET @sql = N'CREATE USER ' + QUOTENAME(@ReaderLogin) + N' FOR LOGIN ' + QUOTENAME(@ReaderLogin) + N' WITH DEFAULT_SCHEMA = [lifecycle];';
    EXEC sys.sp_executesql @sql;
END;

SET @sql = N'GRANT SELECT ON [lifecycle].[HrEvent] TO ' + QUOTENAME(@ReaderLogin) + N'; '
    + N'GRANT SELECT ON [lifecycle].[JoinerPlan] TO ' + QUOTENAME(@ReaderLogin) + N'; '
    + N'GRANT SELECT ON [lifecycle].[JoinerPlanItem] TO ' + QUOTENAME(@ReaderLogin) + N';';
EXEC sys.sp_executesql @sql;
