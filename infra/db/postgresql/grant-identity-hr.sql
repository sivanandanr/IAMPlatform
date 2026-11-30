-- DL-113 (M4): the HR sync worker's own Identity login on PostgreSQL, narrower than the Identity module login. Run as a superuser or the
-- database owner, connected to the IAM database, after the Identity migrations (PersonHardening or later) and grant-audit-role.sql (so
-- iam_audit_writer exists). Re-run after any later Identity migration that changes the people tables. Idempotent.
-- Runbook: docs/runbooks/HR_SYNC_OPERATIONS.md.
--
-- Inputs, passed as session settings bound as parameters by the caller (never concatenated), for example
--   SELECT set_config('iam_bootstrap.hr_login', $1, false), set_config('iam_bootstrap.hr_password', $2, false)
--
-- Grants only what recording people from HR needs: read the published attribute catalog; read and write people, their current values
-- and Identity's answers; add (never change) history rows; append audit events.
DO $grant$
DECLARE
    v_login    text := current_setting('iam_bootstrap.hr_login');
    v_password text := current_setting('iam_bootstrap.hr_password');
BEGIN
    IF v_login !~ '^[a-z][a-z0-9_]{0,62}$' THEN
        RAISE EXCEPTION 'Invalid HR login name.';
    END IF;
    IF v_password IS NULL OR length(v_password) < 16 THEN
        RAISE EXCEPTION 'The HR login password must be at least 16 characters.';
    END IF;
    IF to_regclass('identity.person_anonymisation_request') IS NULL THEN
        RAISE EXCEPTION 'The identity schema is not migrated to DL-113 yet; run the Identity migrations first.';
    END IF;
    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'iam_audit_writer') THEN
        RAISE EXCEPTION 'Role iam_audit_writer does not exist; run grant-audit-role.sql first.';
    END IF;

    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = v_login) THEN
        EXECUTE format('CREATE ROLE %I LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT PASSWORD %L', v_login, v_password);
    ELSE
        EXECUTE format('ALTER ROLE %I LOGIN PASSWORD %L', v_login, v_password);
    END IF;

    EXECUTE format('GRANT CONNECT ON DATABASE %I TO %I', current_database(), v_login);
    EXECUTE format('GRANT USAGE ON SCHEMA identity TO %I', v_login);
    EXECUTE format('GRANT SELECT ON identity.attribute_definition, identity.attribute_definition_version, identity.attribute_definition_version_operator TO %I', v_login);
    EXECUTE format('GRANT SELECT, INSERT, UPDATE ON identity.person TO %I', v_login);
    EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON identity.person_attribute_value TO %I', v_login);
    EXECUTE format('GRANT INSERT ON identity.person_attribute_history TO %I', v_login);
    EXECUTE format('GRANT SELECT, INSERT ON identity.person_event TO %I', v_login);
    EXECUTE format('GRANT iam_audit_writer TO %I WITH INHERIT TRUE, SET FALSE', v_login);
END
$grant$;
