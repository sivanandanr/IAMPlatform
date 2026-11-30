using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IAM.Persistence.PostgreSql.Migrations.Policy
{
    /// <inheritdoc />
    public partial class BirthrightAndSod : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "birthright_policy",
                schema: "policy",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    modified_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    modified_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_birthright_policy", x => x.id);
                    table.CheckConstraint("ck_birthright_policy_key_code", "\"key\" <> '' AND \"key\" = btrim(\"key\")");
                });

            migrationBuilder.CreateTable(
                name: "sod_change_request",
                schema: "policy",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "C"),
                    rule_id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    first_entitlement_id = table.Column<Guid>(type: "uuid", nullable: false),
                    second_entitlement_id = table.Column<Guid>(type: "uuid", nullable: false),
                    content_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "C"),
                    maker = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "C"),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    proposed_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "C"),
                    checker = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true, collation: "C"),
                    decision_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    decided_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    modified_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    modified_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sod_change_request", x => x.id);
                    table.CheckConstraint("ck_sod_change_request_checker_code", "\"checker\" <> '' AND \"checker\" = btrim(\"checker\")");
                    table.CheckConstraint("ck_sod_change_request_content_hash_code", "\"content_hash\" <> '' AND \"content_hash\" = btrim(\"content_hash\")");
                    table.CheckConstraint("ck_sod_change_request_key_code", "\"key\" <> '' AND \"key\" = btrim(\"key\")");
                    table.CheckConstraint("ck_sod_change_request_kind_code", "\"kind\" <> '' AND \"kind\" = btrim(\"kind\")");
                    table.CheckConstraint("ck_sod_change_request_maker_code", "\"maker\" <> '' AND \"maker\" = btrim(\"maker\")");
                    table.CheckConstraint("ck_sod_change_request_state_code", "\"state\" <> '' AND \"state\" = btrim(\"state\")");
                });

            migrationBuilder.CreateTable(
                name: "sod_rule",
                schema: "policy",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    first_entitlement_id = table.Column<Guid>(type: "uuid", nullable: false),
                    second_entitlement_id = table.Column<Guid>(type: "uuid", nullable: false),
                    content_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "C"),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "C"),
                    activated_by_request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    retired_by_request_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    modified_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    modified_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sod_rule", x => x.id);
                    table.CheckConstraint("ck_sod_rule_content_hash_code", "\"content_hash\" <> '' AND \"content_hash\" = btrim(\"content_hash\")");
                    table.CheckConstraint("ck_sod_rule_key_code", "\"key\" <> '' AND \"key\" = btrim(\"key\")");
                    table.CheckConstraint("ck_sod_rule_state_code", "\"state\" <> '' AND \"state\" = btrim(\"state\")");
                    table.ForeignKey(
                        name: "fk_sod_rule_sod_change_request_activated_by_request_id",
                        column: x => x.activated_by_request_id,
                        principalSchema: "policy",
                        principalTable: "sod_change_request",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_sod_rule_sod_change_request_retired_by_request_id",
                        column: x => x.retired_by_request_id,
                        principalSchema: "policy",
                        principalTable: "sod_change_request",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "birthright_change_request",
                schema: "policy",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    policy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "C"),
                    version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version_number = table.Column<int>(type: "integer", nullable: false),
                    content_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "C"),
                    compiled_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "C"),
                    maker = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "C"),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    proposed_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "C"),
                    checker = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true, collation: "C"),
                    decision_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    decided_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    modified_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    modified_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_birthright_change_request", x => x.id);
                    table.CheckConstraint("ck_birthright_change_request_checker_code", "\"checker\" <> '' AND \"checker\" = btrim(\"checker\")");
                    table.CheckConstraint("ck_birthright_change_request_compiled_hash_code", "\"compiled_hash\" <> '' AND \"compiled_hash\" = btrim(\"compiled_hash\")");
                    table.CheckConstraint("ck_birthright_change_request_content_hash_code", "\"content_hash\" <> '' AND \"content_hash\" = btrim(\"content_hash\")");
                    table.CheckConstraint("ck_birthright_change_request_kind_code", "\"kind\" <> '' AND \"kind\" = btrim(\"kind\")");
                    table.CheckConstraint("ck_birthright_change_request_maker_code", "\"maker\" <> '' AND \"maker\" = btrim(\"maker\")");
                    table.CheckConstraint("ck_birthright_change_request_state_code", "\"state\" <> '' AND \"state\" = btrim(\"state\")");
                    table.ForeignKey(
                        name: "fk_birthright_change_request_birthright_policy_policy_id",
                        column: x => x.policy_id,
                        principalSchema: "policy",
                        principalTable: "birthright_policy",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "birthright_policy_version",
                schema: "policy",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    policy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version_number = table.Column<int>(type: "integer", nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "C"),
                    document = table.Column<string>(type: "text", nullable: false),
                    content_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "C"),
                    compiled_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false, collation: "C"),
                    edited_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "C"),
                    editors = table.Column<string>(type: "character varying(4100)", maxLength: 4100, nullable: false),
                    activated_by_request_id = table.Column<Guid>(type: "uuid", nullable: true),
                    retired_by_request_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    modified_at_utc = table.Column<DateTimeOffset>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    modified_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_birthright_policy_version", x => x.id);
                    table.CheckConstraint("ck_birthright_policy_version_compiled_hash_code", "\"compiled_hash\" <> '' AND \"compiled_hash\" = btrim(\"compiled_hash\")");
                    table.CheckConstraint("ck_birthright_policy_version_content_hash_code", "\"content_hash\" <> '' AND \"content_hash\" = btrim(\"content_hash\")");
                    table.CheckConstraint("ck_birthright_policy_version_edited_by_code", "\"edited_by\" <> '' AND \"edited_by\" = btrim(\"edited_by\")");
                    table.CheckConstraint("ck_birthright_policy_version_state_code", "\"state\" <> '' AND \"state\" = btrim(\"state\")");
                    table.ForeignKey(
                        name: "fk_birthright_policy_version_birthright_change_request_activated~",
                        column: x => x.activated_by_request_id,
                        principalSchema: "policy",
                        principalTable: "birthright_change_request",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_birthright_policy_version_birthright_change_request_retired_b~",
                        column: x => x.retired_by_request_id,
                        principalSchema: "policy",
                        principalTable: "birthright_change_request",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_birthright_policy_version_birthright_policy_policy_id",
                        column: x => x.policy_id,
                        principalSchema: "policy",
                        principalTable: "birthright_policy",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_birthright_change_request_policy_id",
                schema: "policy",
                table: "birthright_change_request",
                column: "policy_id");

            migrationBuilder.CreateIndex(
                name: "ix_birthright_change_request_state_proposed_at_utc",
                schema: "policy",
                table: "birthright_change_request",
                columns: new[] { "state", "proposed_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_birthright_change_request_version_id",
                schema: "policy",
                table: "birthright_change_request",
                column: "version_id");

            migrationBuilder.CreateIndex(
                name: "ix_birthright_policy_key",
                schema: "policy",
                table: "birthright_policy",
                column: "key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_birthright_policy_version_activated_by_request_id",
                schema: "policy",
                table: "birthright_policy_version",
                column: "activated_by_request_id");

            migrationBuilder.CreateIndex(
                name: "ix_birthright_policy_version_policy_id_version_number",
                schema: "policy",
                table: "birthright_policy_version",
                columns: new[] { "policy_id", "version_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_birthright_policy_version_retired_by_request_id",
                schema: "policy",
                table: "birthright_policy_version",
                column: "retired_by_request_id");

            migrationBuilder.CreateIndex(
                name: "ix_sod_change_request_rule_id",
                schema: "policy",
                table: "sod_change_request",
                column: "rule_id");

            migrationBuilder.CreateIndex(
                name: "ix_sod_change_request_state_proposed_at_utc",
                schema: "policy",
                table: "sod_change_request",
                columns: new[] { "state", "proposed_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_sod_rule_activated_by_request_id",
                schema: "policy",
                table: "sod_rule",
                column: "activated_by_request_id");

            migrationBuilder.CreateIndex(
                name: "ix_sod_rule_first_entitlement_id_second_entitlement_id",
                schema: "policy",
                table: "sod_rule",
                columns: new[] { "first_entitlement_id", "second_entitlement_id" });

            migrationBuilder.CreateIndex(
                name: "ix_sod_rule_key",
                schema: "policy",
                table: "sod_rule",
                column: "key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_sod_rule_retired_by_request_id",
                schema: "policy",
                table: "sod_rule",
                column: "retired_by_request_id");

            migrationBuilder.CreateIndex(
                name: "ix_sod_rule_second_entitlement_id",
                schema: "policy",
                table: "sod_rule",
                column: "second_entitlement_id");

            migrationBuilder.AddForeignKey(
                name: "fk_birthright_change_request_birthright_policy_version_version~",
                schema: "policy",
                table: "birthright_change_request",
                column: "version_id",
                principalSchema: "policy",
                principalTable: "birthright_policy_version",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // Hand-written guards (DL-112): published versions and rules never change, and only an approved request publishes or retires them.
            migrationBuilder.Sql(@"ALTER TABLE policy.birthright_policy ADD CONSTRAINT ck_birthright_policy_key CHECK (key ~ '^[a-z][a-z0-9_]{1,63}$');");
            migrationBuilder.Sql(@"ALTER TABLE policy.birthright_policy_version ADD CONSTRAINT ck_birthright_policy_version_state CHECK (
    (state = 'Draft' AND activated_by_request_id IS NULL AND retired_by_request_id IS NULL)
    OR (state IN ('Active', 'Superseded') AND activated_by_request_id IS NOT NULL AND retired_by_request_id IS NULL)
    OR (state = 'Retired' AND activated_by_request_id IS NOT NULL AND retired_by_request_id IS NOT NULL));");
            migrationBuilder.Sql(@"ALTER TABLE policy.birthright_policy_version ADD CONSTRAINT ck_birthright_policy_version_shape CHECK (content_hash ~ '^[0-9a-f]{64}$' AND compiled_hash ~ '^[0-9a-f]{64}$' AND version_number >= 1 AND octet_length(document) <= 1048576);");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX ux_birthright_policy_version_one_draft ON policy.birthright_policy_version (policy_id) WHERE state = 'Draft';");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX ux_birthright_policy_version_one_active ON policy.birthright_policy_version (policy_id) WHERE state = 'Active';");
            migrationBuilder.Sql(@"ALTER TABLE policy.birthright_change_request ADD CONSTRAINT ck_birthright_change_request_state CHECK (
    kind IN ('Publish', 'Retire') AND (
    (state = 'Proposed' AND checker IS NULL AND decision_reason IS NULL AND decided_at_utc IS NULL)
    OR (state = 'Withdrawn' AND checker IS NOT NULL AND checker = maker AND decided_at_utc IS NOT NULL)
    OR (state = 'Rejected' AND checker IS NOT NULL AND checker <> maker AND decision_reason IS NOT NULL AND decided_at_utc IS NOT NULL)
    OR (state = 'Approved' AND checker IS NOT NULL AND checker <> maker AND decided_at_utc IS NOT NULL)));");
            migrationBuilder.Sql(@"ALTER TABLE policy.birthright_change_request ADD CONSTRAINT ck_birthright_change_request_hashes CHECK (content_hash ~ '^[0-9a-f]{64}$' AND compiled_hash ~ '^[0-9a-f]{64}$' AND version_number >= 1);");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX ux_birthright_change_request_one_pending ON policy.birthright_change_request (policy_id) WHERE state = 'Proposed';");
            migrationBuilder.Sql(@"ALTER TABLE policy.birthright_change_request ADD CONSTRAINT ak_birthright_change_request_id_version_id UNIQUE (id, version_id);");
            migrationBuilder.Sql(@"ALTER TABLE policy.birthright_policy_version ADD CONSTRAINT fk_birthright_policy_version_activation_names FOREIGN KEY (activated_by_request_id, id) REFERENCES policy.birthright_change_request (id, version_id);");
            migrationBuilder.Sql(@"ALTER TABLE policy.birthright_policy_version ADD CONSTRAINT fk_birthright_policy_version_retirement_names FOREIGN KEY (retired_by_request_id, id) REFERENCES policy.birthright_change_request (id, version_id);");
            migrationBuilder.Sql(@"ALTER TABLE policy.sod_rule ADD CONSTRAINT ck_sod_rule_shape CHECK (
    key ~ '^[a-z][a-z0-9_]{1,63}$' AND length(btrim(name)) > 0
    AND first_entitlement_id::text COLLATE ""C"" < second_entitlement_id::text COLLATE ""C""
    AND content_hash ~ '^[0-9a-f]{64}$'
    AND ((state = 'Active' AND retired_by_request_id IS NULL) OR (state = 'Retired' AND retired_by_request_id IS NOT NULL)));");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX ux_sod_rule_one_active_pair ON policy.sod_rule (first_entitlement_id, second_entitlement_id) WHERE state = 'Active';");
            migrationBuilder.Sql(@"ALTER TABLE policy.sod_change_request ADD CONSTRAINT ck_sod_change_request_state CHECK (
    kind IN ('Publish', 'Retire') AND key ~ '^[a-z][a-z0-9_]{1,63}$'
    AND first_entitlement_id::text COLLATE ""C"" < second_entitlement_id::text COLLATE ""C""
    AND content_hash ~ '^[0-9a-f]{64}$' AND (
    (state = 'Proposed' AND checker IS NULL AND decision_reason IS NULL AND decided_at_utc IS NULL)
    OR (state = 'Withdrawn' AND checker IS NOT NULL AND checker = maker AND decided_at_utc IS NOT NULL)
    OR (state = 'Rejected' AND checker IS NOT NULL AND checker <> maker AND decision_reason IS NOT NULL AND decided_at_utc IS NOT NULL)
    OR (state = 'Approved' AND checker IS NOT NULL AND checker <> maker AND decided_at_utc IS NOT NULL)));");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX ux_sod_change_request_one_pending_per_rule ON policy.sod_change_request (rule_id) WHERE state = 'Proposed';");
            migrationBuilder.Sql(@"CREATE UNIQUE INDEX ux_sod_change_request_one_pending_per_key ON policy.sod_change_request (key) WHERE state = 'Proposed';");
            migrationBuilder.Sql(@"ALTER TABLE policy.sod_change_request ADD CONSTRAINT ak_sod_change_request_id_rule_id UNIQUE (id, rule_id);");
            migrationBuilder.Sql(@"ALTER TABLE policy.sod_rule ADD CONSTRAINT fk_sod_rule_activation_names FOREIGN KEY (activated_by_request_id, id) REFERENCES policy.sod_change_request (id, rule_id);");
            migrationBuilder.Sql(@"ALTER TABLE policy.sod_rule ADD CONSTRAINT fk_sod_rule_retirement_names FOREIGN KEY (retired_by_request_id, id) REFERENCES policy.sod_change_request (id, rule_id);");
            migrationBuilder.Sql(@"CREATE FUNCTION policy.guard_birthright_policy() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    IF TG_OP <> 'UPDATE' THEN
        RAISE EXCEPTION 'policy.birthright_policy rows cannot be deleted or truncated (DL-112)';
    END IF;
    IF (NEW.id, NEW.key) IS DISTINCT FROM (OLD.id, OLD.key) THEN
        RAISE EXCEPTION 'A birthright policy id and key are immutable (DL-112)';
    END IF;
    RETURN NEW;
END
$$;");
            migrationBuilder.Sql(@"CREATE FUNCTION policy.guard_birthright_policy_version() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    IF TG_OP = 'TRUNCATE' THEN
        RAISE EXCEPTION 'policy.birthright_policy_version rows cannot be truncated (DL-112)';
    END IF;
    IF TG_OP = 'UPDATE' AND (NEW.id, NEW.policy_id, NEW.version_number) IS DISTINCT FROM (OLD.id, OLD.policy_id, OLD.version_number) THEN
        RAISE EXCEPTION 'Birthright policy version id, policy and number are immutable (DL-112)';
    END IF;
    IF TG_OP = 'DELETE' THEN
        IF OLD.state <> 'Draft' THEN
            RAISE EXCEPTION 'Published birthright policy versions are immutable (DL-112)';
        END IF;
        RETURN OLD;
    END IF;
    IF TG_OP = 'UPDATE' AND OLD.state <> 'Draft' THEN
        IF NOT (OLD.state = 'Active' AND NEW.state IN ('Superseded', 'Retired')
            AND (NEW.document, NEW.content_hash, NEW.compiled_hash, NEW.edited_by, NEW.editors, NEW.activated_by_request_id)
                IS NOT DISTINCT FROM (OLD.document, OLD.content_hash, OLD.compiled_hash, OLD.edited_by, OLD.editors, OLD.activated_by_request_id)) THEN
            RAISE EXCEPTION 'Published birthright policy versions are immutable; an active version can only be superseded or retired (DL-112)';
        END IF;
        IF NEW.state = 'Retired' AND NOT EXISTS (
            SELECT 1 FROM policy.birthright_change_request r
            WHERE r.id = NEW.retired_by_request_id AND r.version_id = NEW.id AND r.kind = 'Retire' AND r.state = 'Approved'
              AND r.policy_id = NEW.policy_id AND r.content_hash = NEW.content_hash
            FOR SHARE) THEN
            RAISE EXCEPTION 'A birthright policy version is retired only by an approved request naming it (DL-112)';
        END IF;
        RETURN NEW;
    END IF;
    IF NEW.state = 'Draft' THEN
        RETURN NEW;
    END IF;
    IF NEW.state <> 'Active' OR NOT EXISTS (
        SELECT 1 FROM policy.birthright_change_request r
        WHERE r.id = NEW.activated_by_request_id AND r.version_id = NEW.id AND r.kind = 'Publish' AND r.state = 'Approved'
          AND r.policy_id = NEW.policy_id AND r.version_number = NEW.version_number AND r.content_hash = NEW.content_hash
          AND r.compiled_hash = NEW.compiled_hash AND r.checker <> NEW.edited_by
        FOR SHARE) THEN
        RAISE EXCEPTION 'A birthright policy version is published only by an approved request naming it, decided by someone who did not write it (DL-112)';
    END IF;
    RETURN NEW;
END
$$;");
            migrationBuilder.Sql(@"CREATE FUNCTION policy.guard_birthright_change_request() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    IF TG_OP <> 'UPDATE' THEN
        RAISE EXCEPTION 'policy.birthright_change_request rows are immutable and cannot be deleted (DL-112)';
    END IF;
    IF (NEW.id, NEW.policy_id, NEW.kind, NEW.version_id, NEW.version_number, NEW.content_hash, NEW.compiled_hash, NEW.maker, NEW.reason, NEW.proposed_at_utc)
        IS DISTINCT FROM (OLD.id, OLD.policy_id, OLD.kind, OLD.version_id, OLD.version_number, OLD.content_hash, OLD.compiled_hash, OLD.maker, OLD.reason, OLD.proposed_at_utc) THEN
        RAISE EXCEPTION 'policy.birthright_change_request proposal fields are immutable (DL-112)';
    END IF;
    IF OLD.state <> 'Proposed' THEN
        RAISE EXCEPTION 'Decided policy.birthright_change_request rows are immutable (DL-112)';
    END IF;
    RETURN NEW;
END
$$;");
            migrationBuilder.Sql(@"CREATE FUNCTION policy.guard_sod_rule() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    IF TG_OP IN ('DELETE', 'TRUNCATE') THEN
        RAISE EXCEPTION 'policy.sod_rule rows cannot be deleted (DL-112)';
    END IF;
    IF TG_OP = 'INSERT' THEN
        IF NEW.state <> 'Active' OR NOT EXISTS (
            SELECT 1 FROM policy.sod_change_request r
            WHERE r.id = NEW.activated_by_request_id AND r.rule_id = NEW.id AND r.kind = 'Publish' AND r.state = 'Approved'
              AND r.key = NEW.key AND r.name = NEW.name AND r.first_entitlement_id = NEW.first_entitlement_id
              AND r.second_entitlement_id = NEW.second_entitlement_id AND r.content_hash = NEW.content_hash
            FOR SHARE) THEN
            RAISE EXCEPTION 'An SoD rule is written only by an approved request that carries it (DL-112)';
        END IF;
        RETURN NEW;
    END IF;
    IF (NEW.id, NEW.key, NEW.name, NEW.first_entitlement_id, NEW.second_entitlement_id, NEW.content_hash, NEW.activated_by_request_id)
        IS DISTINCT FROM (OLD.id, OLD.key, OLD.name, OLD.first_entitlement_id, OLD.second_entitlement_id, OLD.content_hash, OLD.activated_by_request_id) THEN
        RAISE EXCEPTION 'An SoD rule never changes; it can only be retired (DL-112)';
    END IF;
    IF OLD.state <> 'Active' OR NEW.state <> 'Retired' OR NOT EXISTS (
        SELECT 1 FROM policy.sod_change_request r
        WHERE r.id = NEW.retired_by_request_id AND r.rule_id = NEW.id AND r.kind = 'Retire' AND r.state = 'Approved' AND r.content_hash = NEW.content_hash
        FOR SHARE) THEN
        RAISE EXCEPTION 'An active SoD rule is retired only by an approved request naming it, and a retired rule never changes (DL-112)';
    END IF;
    RETURN NEW;
END
$$;");
            migrationBuilder.Sql(@"CREATE FUNCTION policy.guard_sod_change_request() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog
AS $$
BEGIN
    IF TG_OP <> 'UPDATE' THEN
        RAISE EXCEPTION 'policy.sod_change_request rows are immutable and cannot be deleted (DL-112)';
    END IF;
    IF (NEW.id, NEW.kind, NEW.rule_id, NEW.key, NEW.name, NEW.first_entitlement_id, NEW.second_entitlement_id, NEW.content_hash, NEW.maker, NEW.reason, NEW.proposed_at_utc)
        IS DISTINCT FROM (OLD.id, OLD.kind, OLD.rule_id, OLD.key, OLD.name, OLD.first_entitlement_id, OLD.second_entitlement_id, OLD.content_hash, OLD.maker, OLD.reason, OLD.proposed_at_utc) THEN
        RAISE EXCEPTION 'policy.sod_change_request proposal fields are immutable (DL-112)';
    END IF;
    IF OLD.state <> 'Proposed' THEN
        RAISE EXCEPTION 'Decided policy.sod_change_request rows are immutable (DL-112)';
    END IF;
    RETURN NEW;
END
$$;");
            migrationBuilder.Sql(@"REVOKE ALL ON FUNCTION policy.guard_birthright_policy(), policy.guard_birthright_policy_version(), policy.guard_birthright_change_request(), policy.guard_sod_rule(), policy.guard_sod_change_request() FROM PUBLIC;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_birthright_policy_immutable BEFORE UPDATE OR DELETE ON policy.birthright_policy FOR EACH ROW EXECUTE FUNCTION policy.guard_birthright_policy();");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_birthright_policy_no_truncate BEFORE TRUNCATE ON policy.birthright_policy FOR EACH STATEMENT EXECUTE FUNCTION policy.guard_birthright_policy();");
            migrationBuilder.Sql(@"ALTER TABLE policy.birthright_policy ENABLE ALWAYS TRIGGER tr_birthright_policy_immutable;");
            migrationBuilder.Sql(@"ALTER TABLE policy.birthright_policy ENABLE ALWAYS TRIGGER tr_birthright_policy_no_truncate;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_birthright_policy_version_immutable BEFORE INSERT OR UPDATE OR DELETE ON policy.birthright_policy_version FOR EACH ROW EXECUTE FUNCTION policy.guard_birthright_policy_version();");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_birthright_policy_version_no_truncate BEFORE TRUNCATE ON policy.birthright_policy_version FOR EACH STATEMENT EXECUTE FUNCTION policy.guard_birthright_policy_version();");
            migrationBuilder.Sql(@"ALTER TABLE policy.birthright_policy_version ENABLE ALWAYS TRIGGER tr_birthright_policy_version_immutable;");
            migrationBuilder.Sql(@"ALTER TABLE policy.birthright_policy_version ENABLE ALWAYS TRIGGER tr_birthright_policy_version_no_truncate;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_birthright_change_request_decided_immutable BEFORE UPDATE OR DELETE ON policy.birthright_change_request FOR EACH ROW EXECUTE FUNCTION policy.guard_birthright_change_request();");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_birthright_change_request_no_truncate BEFORE TRUNCATE ON policy.birthright_change_request FOR EACH STATEMENT EXECUTE FUNCTION policy.guard_birthright_change_request();");
            migrationBuilder.Sql(@"ALTER TABLE policy.birthright_change_request ENABLE ALWAYS TRIGGER tr_birthright_change_request_decided_immutable;");
            migrationBuilder.Sql(@"ALTER TABLE policy.birthright_change_request ENABLE ALWAYS TRIGGER tr_birthright_change_request_no_truncate;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_sod_rule_immutable BEFORE INSERT OR UPDATE OR DELETE ON policy.sod_rule FOR EACH ROW EXECUTE FUNCTION policy.guard_sod_rule();");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_sod_rule_no_truncate BEFORE TRUNCATE ON policy.sod_rule FOR EACH STATEMENT EXECUTE FUNCTION policy.guard_sod_rule();");
            migrationBuilder.Sql(@"ALTER TABLE policy.sod_rule ENABLE ALWAYS TRIGGER tr_sod_rule_immutable;");
            migrationBuilder.Sql(@"ALTER TABLE policy.sod_rule ENABLE ALWAYS TRIGGER tr_sod_rule_no_truncate;");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_sod_change_request_decided_immutable BEFORE UPDATE OR DELETE ON policy.sod_change_request FOR EACH ROW EXECUTE FUNCTION policy.guard_sod_change_request();");
            migrationBuilder.Sql(@"CREATE TRIGGER tr_sod_change_request_no_truncate BEFORE TRUNCATE ON policy.sod_change_request FOR EACH STATEMENT EXECUTE FUNCTION policy.guard_sod_change_request();");
            migrationBuilder.Sql(@"ALTER TABLE policy.sod_change_request ENABLE ALWAYS TRIGGER tr_sod_change_request_decided_immutable;");
            migrationBuilder.Sql(@"ALTER TABLE policy.sod_change_request ENABLE ALWAYS TRIGGER tr_sod_change_request_no_truncate;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Drops the guards; only valid on a database that holds no birthright policy or SoD rule worth keeping (DL-020).
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_birthright_policy_no_truncate ON policy.birthright_policy;");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_birthright_policy_immutable ON policy.birthright_policy;");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_birthright_policy_version_no_truncate ON policy.birthright_policy_version;");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_birthright_policy_version_immutable ON policy.birthright_policy_version;");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_birthright_change_request_no_truncate ON policy.birthright_change_request;");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_birthright_change_request_decided_immutable ON policy.birthright_change_request;");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_sod_rule_no_truncate ON policy.sod_rule;");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_sod_rule_immutable ON policy.sod_rule;");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_sod_change_request_no_truncate ON policy.sod_change_request;");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS tr_sod_change_request_decided_immutable ON policy.sod_change_request;");
            migrationBuilder.Sql(@"DROP FUNCTION IF EXISTS policy.guard_birthright_policy(), policy.guard_birthright_policy_version(), policy.guard_birthright_change_request(), policy.guard_sod_rule(), policy.guard_sod_change_request();");
            migrationBuilder.Sql(@"ALTER TABLE policy.sod_rule DROP CONSTRAINT fk_sod_rule_retirement_names;");
            migrationBuilder.Sql(@"ALTER TABLE policy.sod_rule DROP CONSTRAINT fk_sod_rule_activation_names;");
            migrationBuilder.Sql(@"ALTER TABLE policy.birthright_policy_version DROP CONSTRAINT fk_birthright_policy_version_retirement_names;");
            migrationBuilder.Sql(@"ALTER TABLE policy.birthright_policy_version DROP CONSTRAINT fk_birthright_policy_version_activation_names;");
            migrationBuilder.DropForeignKey(
                name: "fk_birthright_change_request_birthright_policy_policy_id",
                schema: "policy",
                table: "birthright_change_request");

            migrationBuilder.DropForeignKey(
                name: "fk_birthright_policy_version_birthright_policy_policy_id",
                schema: "policy",
                table: "birthright_policy_version");

            migrationBuilder.DropForeignKey(
                name: "fk_birthright_change_request_birthright_policy_version_version~",
                schema: "policy",
                table: "birthright_change_request");

            migrationBuilder.DropTable(
                name: "sod_rule",
                schema: "policy");

            migrationBuilder.DropTable(
                name: "sod_change_request",
                schema: "policy");

            migrationBuilder.DropTable(
                name: "birthright_policy",
                schema: "policy");

            migrationBuilder.DropTable(
                name: "birthright_policy_version",
                schema: "policy");

            migrationBuilder.DropTable(
                name: "birthright_change_request",
                schema: "policy");
        }
    }
}
