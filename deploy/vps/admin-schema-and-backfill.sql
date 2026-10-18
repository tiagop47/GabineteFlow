-- =============================================================================
-- GabineteFlow: Schema 'admin' e Migração / Backfill da Instalação Existente
-- Idempotente: seguro para executar repetidamente sem destruição de dados.
-- =============================================================================

CREATE SCHEMA IF NOT EXISTS admin;

-- 1. Tabelas Comerciais no Schema 'admin'
CREATE TABLE IF NOT EXISTS admin.organizations (
    "Id" uuid NOT NULL PRIMARY KEY,
    "LegalName" character varying(150) NOT NULL,
    "TradeName" character varying(150),
    "VatNumber" character varying(30),
    "Status" character varying(20) NOT NULL DEFAULT 'Active',
    "CreatedAt" timestamp with time zone NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS "IX_organizations_VatNumber" ON admin.organizations ("VatNumber");

CREATE TABLE IF NOT EXISTS admin.establishments (
    "Id" uuid NOT NULL PRIMARY KEY,
    "OrganizationId" uuid NOT NULL REFERENCES admin.organizations("Id") ON DELETE RESTRICT,
    "Name" character varying(100) NOT NULL,
    "TimeZone" character varying(80) NOT NULL DEFAULT 'Europe/Lisbon',
    "Active" boolean NOT NULL DEFAULT true,
    "CreatedAt" timestamp with time zone NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS "IX_establishments_OrganizationId" ON admin.establishments ("OrganizationId");

CREATE TABLE IF NOT EXISTS admin.organization_leaders (
    "OrganizationId" uuid NOT NULL REFERENCES admin.organizations("Id") ON DELETE RESTRICT,
    "UserId" character varying(100) NOT NULL,
    "Active" boolean NOT NULL DEFAULT true,
    "Version" integer NOT NULL DEFAULT 1,
    PRIMARY KEY ("OrganizationId", "UserId")
);
CREATE INDEX IF NOT EXISTS "IX_organization_leaders_UserId_Active" ON admin.organization_leaders ("UserId", "Active");

CREATE TABLE IF NOT EXISTS admin.subscriptions (
    "Id" uuid NOT NULL PRIMARY KEY,
    "OrganizationId" uuid NOT NULL UNIQUE REFERENCES admin.organizations("Id") ON DELETE RESTRICT,
    "Status" character varying(20) NOT NULL DEFAULT 'Active',
    "StartsAt" timestamp with time zone NOT NULL DEFAULT now(),
    "CurrentPeriodEnd" timestamp with time zone NOT NULL,
    "MaxActiveUsers" integer NOT NULL DEFAULT 3,
    "GracePeriodDays" integer NOT NULL DEFAULT 5,
    "SuspendedAt" timestamp with time zone,
    "SuspensionReason" character varying(250),
    "CancelledAt" timestamp with time zone
);

CREATE TABLE IF NOT EXISTS admin.subscription_modules (
    "Id" uuid NOT NULL PRIMARY KEY,
    "SubscriptionId" uuid NOT NULL REFERENCES admin.subscriptions("Id") ON DELETE CASCADE,
    "ModuleCode" character varying(50) NOT NULL,
    "Scope" character varying(20) NOT NULL DEFAULT 'Organization',
    "EstablishmentId" uuid,
    "Active" boolean NOT NULL DEFAULT true,
    "EnabledAt" timestamp with time zone NOT NULL DEFAULT now(),
    CONSTRAINT "UQ_subscription_modules" UNIQUE ("SubscriptionId", "ModuleCode", "EstablishmentId")
);

CREATE TABLE IF NOT EXISTS admin.establishment_accesses (
    "Id" uuid NOT NULL PRIMARY KEY,
    "OrganizationId" uuid NOT NULL,
    "EstablishmentId" uuid NOT NULL REFERENCES admin.establishments("Id") ON DELETE RESTRICT,
    "UserId" character varying(100) NOT NULL,
    "Role" character varying(20) NOT NULL DEFAULT 'Admin',
    "Active" boolean NOT NULL DEFAULT true,
    "GrantedAt" timestamp with time zone NOT NULL DEFAULT now(),
    CONSTRAINT "UQ_establishment_accesses" UNIQUE ("EstablishmentId", "UserId")
);

CREATE INDEX IF NOT EXISTS "IX_establishment_accesses_OrgUser" ON admin.establishment_accesses ("OrganizationId", "UserId", "Active");
ALTER TABLE admin.establishment_accesses ADD COLUMN IF NOT EXISTS "Version" integer NOT NULL DEFAULT 1;

CREATE TABLE IF NOT EXISTS admin.commercial_audit_entries (
    "Id" uuid NOT NULL PRIMARY KEY,
    "ActorId" character varying(100) NOT NULL,
    "Action" character varying(100) NOT NULL,
    "TargetType" character varying(50) NOT NULL,
    "TargetId" uuid NOT NULL,
    "Details" character varying(2000),
    "CreatedAt" timestamp with time zone NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS "IX_commercial_audit_entries_CreatedAt" ON admin.commercial_audit_entries ("CreatedAt");
CREATE INDEX IF NOT EXISTS "IX_commercial_audit_entries_TargetId" ON admin.commercial_audit_entries ("TargetId");

CREATE TABLE IF NOT EXISTS admin.integration_connections (
    "Id" uuid NOT NULL PRIMARY KEY,
    "OrganizationId" uuid NOT NULL,
    "Name" character varying(100) NOT NULL,
    "Provider" character varying(20) NOT NULL,
    "EncryptedConfiguration" character varying(4000) NOT NULL,
    "Status" character varying(30) NOT NULL DEFAULT 'Configured',
    "LastTestedAt" timestamp with time zone,
    "LastError" character varying(1000),
    "CreatedAt" timestamp with time zone NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS "IX_integration_connections_OrganizationId" ON admin.integration_connections ("OrganizationId");

CREATE TABLE IF NOT EXISTS admin.establishment_integrations (
    "EstablishmentId" uuid NOT NULL,
    "IntegrationConnectionId" uuid NOT NULL,
    PRIMARY KEY ("EstablishmentId", "IntegrationConnectionId")
);

-- =============================================================================
-- 2. Backfill Automático e Idempotente da Instalação Existente (public -> admin)
-- =============================================================================
DO $$
DECLARE
    v_clinic RECORD;
    v_org_id uuid;
    v_sub_id uuid;
    v_user RECORD;
    v_user_role text;
    v_migrated_count integer := 0;
BEGIN
    -- Verifica se existem clínicas na tabela operacional
    IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'Clinics') THEN
        FOR v_clinic IN SELECT "Id", "Name", "TimeZone" FROM public."Clinics" LOOP
            -- Verifica se o estabelecimento já foi registado
            IF NOT EXISTS (SELECT 1 FROM admin.establishments WHERE "Id" = v_clinic."Id") THEN
                -- Cria Organização para esta Clínica
                v_org_id := gen_random_uuid();
                INSERT INTO admin.organizations ("Id", "LegalName", "TradeName", "VatNumber", "Status", "CreatedAt")
                VALUES (v_org_id, v_clinic."Name", v_clinic."Name", NULL, 'Active', now());

                -- Regista o Estabelecimento com o MESMO ID da clínica existente
                INSERT INTO admin.establishments ("Id", "OrganizationId", "Name", "TimeZone", "Active", "CreatedAt")
                VALUES (v_clinic."Id", v_org_id, v_clinic."Name", COALESCE(v_clinic."TimeZone", 'Europe/Lisbon'), true, now());

                -- Provisiona Subscrição Ativa com Core
                v_sub_id := gen_random_uuid();
                INSERT INTO admin.subscriptions ("Id", "OrganizationId", "Status", "StartsAt", "CurrentPeriodEnd", "MaxActiveUsers", "GracePeriodDays")
                VALUES (v_sub_id, v_org_id, 'Active', now(), now() + interval '1 year', 10, 5);

                INSERT INTO admin.subscription_modules ("Id", "SubscriptionId", "ModuleCode", "Scope", "EstablishmentId", "Active", "EnabledAt")
                VALUES (gen_random_uuid(), v_sub_id, 'Core', 'Organization', NULL, true, now());

                -- Associa os utilizadores existentes de AspNetUsers a este estabelecimento
                IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'AspNetUsers') THEN
                    FOR v_user IN SELECT "Id", "UserName" FROM public."AspNetUsers"
                        WHERE "ClinicId" = v_clinic."Id" LOOP
                        -- Conserva apenas papéis operacionais existentes; nunca promove por omissão.
                        v_user_role := NULL;
                        IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'AspNetUserRoles') THEN
                            SELECT r."Name" INTO v_user_role
                            FROM public."AspNetUserRoles" ur
                            JOIN public."AspNetRoles" r ON r."Id" = ur."RoleId"
                            WHERE ur."UserId" = v_user."Id"
                              AND r."Name" IN ('Admin', 'Reception', 'Practitioner')
                            ORDER BY CASE r."Name" WHEN 'Admin' THEN 0 WHEN 'Reception' THEN 1 ELSE 2 END
                            LIMIT 1;
                        END IF;
                        IF v_user_role IS NULL THEN
                            CONTINUE;
                        END IF;

                        INSERT INTO admin.establishment_accesses ("Id", "OrganizationId", "EstablishmentId", "UserId", "Role", "Active", "GrantedAt")
                        VALUES (gen_random_uuid(), v_org_id, v_clinic."Id", v_user."Id", v_user_role, true, now())
                        ON CONFLICT ("EstablishmentId", "UserId") DO NOTHING;
                    END LOOP;
                END IF;

                -- Regista auditoria da migração
                INSERT INTO admin.commercial_audit_entries ("Id", "ActorId", "Action", "TargetType", "TargetId", "Details", "CreatedAt")
                VALUES (gen_random_uuid(), 'system-migration', 'Establishment.Backfilled', 'Establishment', v_clinic."Id", 'Imported from existing public.Clinics', now());

                v_migrated_count := v_migrated_count + 1;
            END IF;
        END LOOP;
        RAISE NOTICE 'Backfill concluído: % clínica(s) migrada(s) para o modelo multi-tenant.', v_migrated_count;
    ELSE
        RAISE NOTICE 'Nenhuma tabela public.Clinics encontrada. Schema admin preparado.';
    END IF;
END $$;
