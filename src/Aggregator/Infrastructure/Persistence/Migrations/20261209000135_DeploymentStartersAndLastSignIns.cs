using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ContainerForest.Aggregator.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DeploymentStartersAndLastSignIns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "LastSignInAt",
                table: "Users",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastSignInMethod",
                table: "Users",
                type: "TEXT",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RequestedByName",
                table: "Deployments",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            // Existing deployments get their user's current name; a removed user's deployments keep none.
            migrationBuilder.Sql(
                """
                UPDATE "Deployments"
                SET "RequestedByName" = (SELECT "UserName" FROM "Users" WHERE "Users"."Id" = "Deployments"."RequestedBy")
                WHERE "RequestedBy" IS NOT NULL;
                """);

            // The last sign-in the audit log still holds. Times are DateTimeOffset binary values in UTC, which sort as
            // time does; the method is the start of the entry's details ("Password", "Passkey", "Discord: …",
            // "Password and an authenticator app").
            migrationBuilder.Sql(
                """
                UPDATE "Users"
                SET "LastSignInAt" = (
                        SELECT MAX("OccurredAt") FROM "AuditEntries"
                        WHERE "Action" = 'SignedIn' AND "Outcome" = 'Succeeded' AND "ActorId" = "Users"."Id"),
                    "LastSignInMethod" = (
                        SELECT CASE
                            WHEN "Details" LIKE 'Passkey%' THEN 'Passkey'
                            WHEN "Details" LIKE 'Discord%' THEN 'Discord'
                            ELSE 'Password'
                        END
                        FROM "AuditEntries"
                        WHERE "Action" = 'SignedIn' AND "Outcome" = 'Succeeded' AND "ActorId" = "Users"."Id"
                        ORDER BY "OccurredAt" DESC
                        LIMIT 1);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LastSignInAt",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "LastSignInMethod",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "RequestedByName",
                table: "Deployments");
        }
    }
}
