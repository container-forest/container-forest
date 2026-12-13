using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ContainerForest.Aggregator.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EnvironmentSlugsAndDeploymentNumbers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FormerSlugs",
                table: "Environments",
                type: "TEXT",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<string>(
                name: "Slug",
                table: "Environments",
                type: "TEXT",
                maxLength: 63,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Number",
                table: "Deployments",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            // Existing deployments are numbered in the order they were queued; new ones get theirs when saved.
            migrationBuilder.Sql(
                """
                UPDATE Deployments
                SET Number = (
                    SELECT n FROM (
                        SELECT Id, ROW_NUMBER() OVER (PARTITION BY StackId ORDER BY QueuedAt, Id) AS n FROM Deployments
                    ) AS numbered
                    WHERE numbered.Id = Deployments.Id);
                """);

            // Slugs are made from the names by DatabaseMigrator (EnvironmentSlugs): SQLite cannot transform them.
            migrationBuilder.CreateIndex(
                name: "IX_Environments_Slug",
                table: "Environments",
                column: "Slug",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Deployments_StackId_Number",
                table: "Deployments",
                columns: new[] { "StackId", "Number" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Environments_Slug",
                table: "Environments");

            migrationBuilder.DropIndex(
                name: "IX_Deployments_StackId_Number",
                table: "Deployments");

            migrationBuilder.DropColumn(
                name: "FormerSlugs",
                table: "Environments");

            migrationBuilder.DropColumn(
                name: "Slug",
                table: "Environments");

            migrationBuilder.DropColumn(
                name: "Number",
                table: "Deployments");
        }
    }
}
