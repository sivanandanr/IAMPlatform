-- DL-116: the API's own Lifecycle login on PostgreSQL, read-only, narrower than the Lifecycle module login (which writes HR events and
-- joiner plans and appends audit). The API reads joiner plans for the SoD check and HR events and plans for the audit trace, nothing
-- more. Run as a superuser (the migrator owns the lifecycle schema and tables, so a database owner can't grant on them), connected to
-- the IAM database, after the Lifecycle migrations; the script checks its grants took effect and fails otherwise. Re-run after any later
-- Lifecycle migration that changes these tables. Idempotent. Runbook: docs/runbooks/LOCAL_ENVIRONMENT.md.
--
-- Inputs, passed as session settings bound as parameters by the caller (never concatenated), for example
--   SELECT set_config('iam_bootstrap.reader_login', $1, false), set_config('iam_bootstrap.reader_password', $2, false)
-- Use a fresh session and close it afterwards (the settings stay for the session), with statement, parameter and pgaudit role logging off.
--
-- Grants SELECT on hr_event, joiner_plan and joiner_plan_item only: no INSERT, UPDATE or DELETE anywhere, no audit role, nothing on
-- anonymised_employee.
DO $grant$
DECLARE
    v_login    text := current_setting('iam_bootstrap.reader_login');
    v_password text := current_setting('iam_bootstrap.reader_password');
BEGIN
    IF v_login IS NULL OR v_login !~ '^[a-z][a-z0-9_]{0,62}$' OR v_login ~ '^pg_' THEN
        RAISE EXCEPTION 'Invalid Lifecycle reader login name.';
    END IF;
    IF v_password IS NULL OR length(v_password) < 16 OR length(v_password) > 128 THEN
        RAISE EXCEPTION 'The Lifecycle reader login password must be 16 to 128 characters.';
    END IF;
    -- PostgreSQL stores a value shaped like an md5 or SCRAM hash as that hash, and nobody could then sign in with it.
    IF v_password ~ '^md5[0-9a-f]{32}$' OR v_password LIKE 'SCRAM-SHA-256$%' THEN
        RAISE EXCEPTION 'The Lifecycle reader login password must not look like a password hash.';
    END IF;
    IF to_regclass('lifecycle.joiner_plan_item') IS NULL THEN
        RAISE EXCEPTION 'The lifecycle schema is not migrated to DL-114 yet; run the Lifecycle migrations first.';
    END IF;
    -- Never a role that can do more than read (DL-116i), checked before anything changes: refused when it has any privileged
    -- attribute, belongs to any role, owns a schema, table, function or database, or holds any table privilege other than SELECT on the
    -- three tables, any schema privilege other than USAGE on lifecycle, or any database privilege other than CONNECT; and (DL-116k) any
    -- column privilege, any privilege with grant option, any EXECUTE granted on a function, or any default privilege naming it.
    IF EXISTS (SELECT FROM pg_roles r WHERE r.rolname = v_login AND (r.rolsuper OR r.rolcreaterole OR r.rolcreatedb OR r.rolreplication OR r.rolbypassrls))
        OR EXISTS (SELECT FROM pg_auth_members m JOIN pg_roles u ON u.oid = m.member WHERE u.rolname = v_login)
        OR EXISTS (SELECT FROM pg_namespace n JOIN pg_roles r ON r.oid = n.nspowner WHERE r.rolname = v_login)
        OR EXISTS (SELECT FROM pg_class c JOIN pg_roles r ON r.oid = c.relowner WHERE r.rolname = v_login)
        OR EXISTS (SELECT FROM pg_proc p JOIN pg_roles r ON r.oid = p.proowner WHERE r.rolname = v_login)
        OR EXISTS (SELECT FROM pg_database d JOIN pg_roles r ON r.oid = d.datdba WHERE r.rolname = v_login)
        OR EXISTS (SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a JOIN pg_roles r ON r.oid = a.grantee
                   WHERE r.rolname = v_login AND (a.is_grantable OR NOT (a.privilege_type = 'SELECT')
                       OR NOT (c.oid IN ('lifecycle.hr_event'::regclass, 'lifecycle.joiner_plan'::regclass, 'lifecycle.joiner_plan_item'::regclass))))
        OR EXISTS (SELECT FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a JOIN pg_roles r ON r.oid = a.grantee
                   WHERE r.rolname = v_login AND (a.is_grantable OR NOT (a.privilege_type = 'USAGE' AND n.nspname = 'lifecycle')))
        OR EXISTS (SELECT FROM pg_database d CROSS JOIN LATERAL aclexplode(d.datacl) a JOIN pg_roles r ON r.oid = a.grantee
                   WHERE r.rolname = v_login AND (a.is_grantable OR a.privilege_type <> 'CONNECT'))
        OR EXISTS (SELECT FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a JOIN pg_roles r ON r.oid = a.grantee
                   WHERE r.rolname = v_login)
        OR EXISTS (SELECT FROM pg_attribute at CROSS JOIN LATERAL aclexplode(at.attacl) a JOIN pg_roles r ON r.oid = a.grantee
                   WHERE r.rolname = v_login)
        OR EXISTS (SELECT FROM pg_default_acl d JOIN pg_roles r ON r.oid = d.defaclrole WHERE r.rolname = v_login)
        OR EXISTS (SELECT FROM pg_default_acl d CROSS JOIN LATERAL aclexplode(d.defaclacl) a JOIN pg_roles r ON r.oid = a.grantee
                   WHERE r.rolname = v_login) THEN
        RAISE EXCEPTION 'That login can do more than read; choose a dedicated reader login.';
    END IF;

    -- The statement carries the password: a failure is re-raised without it, so it never reaches the client or the server log as
    -- error context. The re-run sets only the password (the guard above already refused any privileged attribute), so a database
    -- owner with CREATEROLE can rotate it without being a superuser (DL-116k).
    BEGIN
        IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = v_login) THEN
            EXECUTE format('CREATE ROLE %I LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT PASSWORD %L', v_login, v_password);
        ELSE
            EXECUTE format('ALTER ROLE %I LOGIN PASSWORD %L', v_login, v_password);
        END IF;
    EXCEPTION WHEN OTHERS THEN
        RAISE EXCEPTION 'Could not create or update the Lifecycle reader login (SQLSTATE %).', SQLSTATE;
    END;

    EXECUTE format('GRANT CONNECT ON DATABASE %I TO %I', current_database(), v_login);
    EXECUTE format('GRANT USAGE ON SCHEMA lifecycle TO %I', v_login);
    EXECUTE format('GRANT SELECT ON lifecycle.hr_event, lifecycle.joiner_plan, lifecycle.joiner_plan_item TO %I', v_login);

    -- A GRANT by someone without the right only warns: check the reader can actually read, or fail (and roll everything back).
    IF NOT has_database_privilege(v_login, current_database(), 'CONNECT')
        OR NOT has_schema_privilege(v_login, 'lifecycle', 'USAGE')
        OR NOT has_table_privilege(v_login, 'lifecycle.hr_event', 'SELECT')
        OR NOT has_table_privilege(v_login, 'lifecycle.joiner_plan', 'SELECT')
        OR NOT has_table_privilege(v_login, 'lifecycle.joiner_plan_item', 'SELECT') THEN
        RAISE EXCEPTION 'The Lifecycle reader grants did not take effect; run this as a superuser.';
    END IF;
END
$grant$;
