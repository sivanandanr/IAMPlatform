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

IF @ReaderLogin IS NULL OR LEN(@ReaderLogin + N'x') - 1 <> LEN(@ReaderLogin) OR LEN(@ReaderLogin) > 63 OR @ReaderLogin COLLATE Latin1_General_100_BIN2 NOT LIKE '[a-z]%' OR @ReaderLogin COLLATE Latin1_General_100_BIN2 LIKE '%[^a-z0-9_]%'
    THROW 50311, 'Invalid Lifecycle reader login name.', 1;
-- LEN ignores trailing spaces, so count them too: QUOTENAME returns NULL beyond 128 characters.
IF @ReaderPassword IS NULL OR LEN(@ReaderPassword + N'x') - 1 < 16 OR LEN(@ReaderPassword + N'x') - 1 > 128
    THROW 50312, 'The Lifecycle reader login password must be 16 to 128 characters.', 1;
IF OBJECT_ID(N'[lifecycle].[JoinerPlanItem]') IS NULL
    THROW 50313, 'The lifecycle schema is not migrated to DL-114 yet; run the Lifecycle migrations first.', 1;
-- Never a login that can do more than read (DL-116i): checked by the login's SID before anything changes, so no other login's
-- password is reset. Refused: any server role or server permission beyond CONNECT SQL; a database user under another name (such as
-- dbo); any database role; any database permission other than CONNECT and SELECT on the three tables; owning a schema, object,
-- role, key, certificate, assembly, type, XML schema collection, database or server principal (DL-116k). And the name itself:
-- a database principal already called that must be this login's own SQL user, never an orphaned or other login's user, a role,
-- guest, dbo or a user without a login, which would otherwise receive the grants unchecked.
DECLARE @sid varbinary(85) = SUSER_SID(@ReaderLogin);
DECLARE @user int = (SELECT principal_id FROM sys.database_principals WHERE sid = @sid AND @sid IS NOT NULL);
DECLARE @named int = DATABASE_PRINCIPAL_ID(@ReaderLogin);
IF @named IS NOT NULL AND NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE principal_id = @named AND type = 'S' AND sid = @sid)
    THROW 50314, 'That login can do more than read; choose a dedicated reader login.', 1;
IF @sid IS NOT NULL AND (
       IS_SRVROLEMEMBER(N'sysadmin', @ReaderLogin) = 1
    OR EXISTS (SELECT 1 FROM sys.server_role_members m JOIN sys.server_principals p ON p.principal_id = m.member_principal_id WHERE p.sid = @sid)
    OR EXISTS (SELECT 1 FROM sys.server_permissions sp JOIN sys.server_principals p ON p.principal_id = sp.grantee_principal_id
               WHERE p.sid = @sid AND NOT (sp.permission_name = N'CONNECT SQL' AND sp.state = 'G'))
    OR EXISTS (SELECT 1 FROM sys.database_principals WHERE sid = @sid AND name <> @ReaderLogin)
    OR EXISTS (SELECT 1 FROM sys.databases WHERE owner_sid = @sid)
    OR EXISTS (SELECT 1 FROM sys.server_principals o JOIN sys.server_principals p ON p.principal_id = o.owning_principal_id WHERE p.sid = @sid))
    THROW 50314, 'That login can do more than read; choose a dedicated reader login.', 1;
IF @user IS NOT NULL AND (
       EXISTS (SELECT 1 FROM sys.database_role_members WHERE member_principal_id = @user)
    OR EXISTS (SELECT 1 FROM sys.schemas WHERE principal_id = @user)
    OR EXISTS (SELECT 1 FROM sys.objects WHERE principal_id = @user)
    OR EXISTS (SELECT 1 FROM sys.database_principals WHERE owning_principal_id = @user)
    OR EXISTS (SELECT 1 FROM sys.certificates WHERE principal_id = @user)
    OR EXISTS (SELECT 1 FROM sys.asymmetric_keys WHERE principal_id = @user)
    OR EXISTS (SELECT 1 FROM sys.symmetric_keys WHERE principal_id = @user)
    OR EXISTS (SELECT 1 FROM sys.assemblies WHERE principal_id = @user)
    OR EXISTS (SELECT 1 FROM sys.types WHERE principal_id = @user)
    OR EXISTS (SELECT 1 FROM sys.xml_schema_collections WHERE principal_id = @user)
    OR EXISTS (SELECT 1 FROM sys.database_permissions dp WHERE dp.grantee_principal_id = @user
               AND NOT (dp.class = 0 AND dp.permission_name = N'CONNECT' AND dp.state = 'G')
               AND NOT (dp.class = 1 AND dp.permission_name = N'SELECT' AND dp.state = 'G' AND dp.minor_id = 0
                        AND dp.major_id IN (OBJECT_ID(N'[lifecycle].[HrEvent]'), OBJECT_ID(N'[lifecycle].[JoinerPlan]'), OBJECT_ID(N'[lifecycle].[JoinerPlanItem]')))))
    THROW 50314, 'That login can do more than read; choose a dedicated reader login.', 1;

DECLARE @sql nvarchar(max);

IF SUSER_ID(@ReaderLogin) IS NULL
BEGIN
    SET @sql = N'CREATE LOGIN ' + QUOTENAME(@ReaderLogin) + N' WITH PASSWORD = ' + QUOTENAME(@ReaderPassword, CHAR(39)) + N', CHECK_POLICY = ON;';
    IF @sql IS NULL THROW 50315, 'A statement could not be built; check the inputs.', 1;
    EXEC sys.sp_executesql @sql;
END
ELSE
BEGIN
    SET @sql = N'ALTER LOGIN ' + QUOTENAME(@ReaderLogin) + N' WITH PASSWORD = ' + QUOTENAME(@ReaderPassword, CHAR(39)) + N';';
    IF @sql IS NULL THROW 50315, 'A statement could not be built; check the inputs.', 1;
    EXEC sys.sp_executesql @sql;
END;
IF USER_ID(@ReaderLogin) IS NULL
BEGIN
    SET @sql = N'CREATE USER ' + QUOTENAME(@ReaderLogin) + N' FOR LOGIN ' + QUOTENAME(@ReaderLogin) + N' WITH DEFAULT_SCHEMA = [lifecycle];';
    IF @sql IS NULL THROW 50315, 'A statement could not be built; check the inputs.', 1;
    EXEC sys.sp_executesql @sql;
END;

SET @sql = N'GRANT SELECT ON [lifecycle].[HrEvent] TO ' + QUOTENAME(@ReaderLogin) + N'; '
    + N'GRANT SELECT ON [lifecycle].[JoinerPlan] TO ' + QUOTENAME(@ReaderLogin) + N'; '
    + N'GRANT SELECT ON [lifecycle].[JoinerPlanItem] TO ' + QUOTENAME(@ReaderLogin) + N';';
IF @sql IS NULL THROW 50315, 'A statement could not be built; check the inputs.', 1;
EXEC sys.sp_executesql @sql;
