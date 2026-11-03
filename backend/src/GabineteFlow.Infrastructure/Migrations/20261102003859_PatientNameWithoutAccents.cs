using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PatientNameWithoutAccents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                CREATE EXTENSION IF NOT EXISTS unaccent;
                CREATE OR REPLACE FUNCTION public.gf_unaccent(value text) RETURNS text
                LANGUAGE sql IMMUTABLE PARALLEL SAFE STRICT
                AS $$ SELECT public.unaccent('public.unaccent'::regdictionary, value) $$;
                CREATE INDEX IF NOT EXISTS "IX_Patients_Name_unaccent_trgm"
                ON "Patients" USING gin (public.gf_unaccent("Name") gin_trgm_ops);
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DROP INDEX IF EXISTS "IX_Patients_Name_unaccent_trgm";
                DROP FUNCTION IF EXISTS public.gf_unaccent(text);
                """
            );
        }
    }
}
