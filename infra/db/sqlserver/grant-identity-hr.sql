-- DL-113 (M4): the HR sync worker's own Identity login on SQL Server, narrower than the Identity module login. Run as a server
-- administrator, connected to the IAM database, after the Identity migrations (PersonHardening or later) and grant-audit-role.sql (so
-- iam_audit_writer exists). Re-run after any later Identity migration that changes the people tables. Idempotent.
-- Runbook: docs/runbooks/HR_SYNC_OPERATIONS.md.
--
-- Inputs, bound as parameters by the caller and never concatenated into SQL text:
--   @HrLogin     the login name, lower-case letters, digits and _ (for example iam_app_identity_hr)
--   @HrPassword  at least 16 characters; keep it in the worker's secret configuration only
--
-- Grants only what recording people from HR needs: read the published attribute catalog; read and write people, their current values
-- and Identity's answers; add (never change) history rows; append audit events. Nothing on the attribute catalog's writes, publish
-- requests or anonymisation requests, and no UPDATE or DELETE on history or answers.
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF @HrLogin IS NULL OR LEN(@HrLogin) > 63 OR @HrLogin COLLATE Latin1_General_100_BIN2 NOT LIKE '[a-z]%' OR @HrLogin COLLATE Latin1_General_100_BIN2 LIKE '%[^a-z0-9_]%'
    THROW 50301, 'Invalid HR login name.', 1;
IF @HrPassword IS NULL OR LEN(@HrPassword) < 16
    THROW 50302, 'The HR login password must be at least 16 characters.', 1;
IF OBJECT_ID(N'[identity].[PersonAnonymisationRequest]') IS NULL
    THROW 50303, 'The identity schema is not migrated to DL-113 yet; run the Identity migrations first.', 1;
IF DATABASE_PRINCIPAL_ID(N'iam_audit_writer') IS NULL
    THROW 50304, 'Role iam_audit_writer does not exist; run grant-audit-role.sql first.', 1;

DECLARE @sql nvarchar(max);

IF SUSER_ID(@HrLogin) IS NULL
BEGIN
    SET @sql = N'CREATE LOGIN ' + QUOTENAME(@HrLogin) + N' WITH PASSWORD = ' + QUOTENAME(@HrPassword, CHAR(39)) + N', CHECK_POLICY = ON;';
    EXEC sys.sp_executesql @sql;
END
ELSE
BEGIN
    SET @sql = N'ALTER LOGIN ' + QUOTENAME(@HrLogin) + N' WITH PASSWORD = ' + QUOTENAME(@HrPassword, CHAR(39)) + N';';
    EXEC sys.sp_executesql @sql;
END;
IF USER_ID(@HrLogin) IS NULL
BEGIN
    SET @sql = N'CREATE USER ' + QUOTENAME(@HrLogin) + N' FOR LOGIN ' + QUOTENAME(@HrLogin) + N' WITH DEFAULT_SCHEMA = [identity];';
    EXEC sys.sp_executesql @sql;
END;

SET @sql = N'GRANT SELECT ON [identity].[AttributeDefinition] TO ' + QUOTENAME(@HrLogin) + N'; '
    + N'GRANT SELECT ON [identity].[AttributeDefinitionVersion] TO ' + QUOTENAME(@HrLogin) + N'; '
    + N'GRANT SELECT ON [identity].[AttributeDefinitionVersionOperator] TO ' + QUOTENAME(@HrLogin) + N'; '
    + N'GRANT SELECT, INSERT, UPDATE ON [identity].[Person] TO ' + QUOTENAME(@HrLogin) + N'; '
    + N'GRANT SELECT, INSERT, UPDATE, DELETE ON [identity].[PersonAttributeValue] TO ' + QUOTENAME(@HrLogin) + N'; '
    + N'GRANT INSERT ON [identity].[PersonAttributeHistory] TO ' + QUOTENAME(@HrLogin) + N'; '
    + N'GRANT SELECT, INSERT ON [identity].[PersonEvent] TO ' + QUOTENAME(@HrLogin) + N';';
EXEC sys.sp_executesql @sql;

IF IS_ROLEMEMBER(N'iam_audit_writer', @HrLogin) = 0
BEGIN
    SET @sql = N'ALTER ROLE [iam_audit_writer] ADD MEMBER ' + QUOTENAME(@HrLogin) + N';';
    EXEC sys.sp_executesql @sql;
END;
