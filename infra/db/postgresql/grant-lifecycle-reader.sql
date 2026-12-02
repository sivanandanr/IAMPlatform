-- DL-116: the API's own Lifecycle login on PostgreSQL, read-only, narrower than the Lifecycle module login (which writes HR events and
-- joiner plans and appends audit). The API reads joiner plans for the SoD check and HR events and plans for the audit trace, nothing
-- more. Run as a superuser or the database owner, connected to the IAM database, after the Lifecycle migrations. Re-run after any later
-- Lifecycle migration that changes these tables. Idempotent. Runbook: docs/runbooks/LOCAL_ENVIRONMENT.md.
--
-- Inputs, passed as session settings bound as parameters by the caller (never concatenated), for example
--   SELECT set_config('iam_bootstrap.reader_login', $1, false), set_config('iam_bootstrap.reader_password', $2, false)
--
-- Grants SELECT on hr_event, joiner_plan and joiner_plan_item only: no INSERT, UPDATE or DELETE anywhere, no audit role, nothing on
-- anonymised_employee.
DO $grant$
DECLARE
    v_login    text := current_setting('iam_bootstrap.reader_login');
    v_password text := current_setting('iam_bootstrap.reader_password');
BEGIN
    IF v_login !~ '^[a-z][a-z0-9_]{0,62}$' THEN
        RAISE EXCEPTION 'Invalid Lifecycle reader login name.';
    END IF;
    IF v_password IS NULL OR length(v_password) < 16 OR length(v_password) > 128 THEN
        RAISE EXCEPTION 'The Lifecycle reader login password must be 16 to 128 characters.';
    END IF;
    IF to_regclass('lifecycle.joiner_plan_item') IS NULL THEN
        RAISE EXCEPTION 'The lifecycle schema is not migrated to DL-114 yet; run the Lifecycle migrations first.';
    END IF;
    -- Never a module or writer login: one that is a member of any role or owns a schema would keep its write rights here.
    IF EXISTS (SELECT FROM pg_auth_members m JOIN pg_roles u ON u.oid = m.member WHERE u.rolname = v_login)
        OR EXISTS (SELECT FROM pg_namespace n JOIN pg_roles r ON r.oid = n.nspowner WHERE r.rolname = v_login) THEN
        RAISE EXCEPTION 'That login writes or owns a schema; choose a dedicated reader login.';
    END IF;

    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = v_login) THEN
        EXECUTE format('CREATE ROLE %I LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT PASSWORD %L', v_login, v_password);
    ELSE
        EXECUTE format('ALTER ROLE %I LOGIN PASSWORD %L', v_login, v_password);
    END IF;

    EXECUTE format('GRANT CONNECT ON DATABASE %I TO %I', current_database(), v_login);
    EXECUTE format('GRANT USAGE ON SCHEMA lifecycle TO %I', v_login);
    EXECUTE format('GRANT SELECT ON lifecycle.hr_event, lifecycle.joiner_plan, lifecycle.joiner_plan_item TO %I', v_login);
END
$grant$;
