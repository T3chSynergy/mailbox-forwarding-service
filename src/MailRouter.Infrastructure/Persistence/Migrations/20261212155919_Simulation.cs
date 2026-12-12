using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MailRouter.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Simulation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Simulation",
                table: "Mailboxes",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "SimulationFolder",
                table: "Mailboxes",
                type: "TEXT",
                maxLength: 256,
                nullable: false,
                defaultValue: "Simulation");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Simulation",
                table: "Mailboxes");

            migrationBuilder.DropColumn(
                name: "SimulationFolder",
                table: "Mailboxes");
        }
    }
}
