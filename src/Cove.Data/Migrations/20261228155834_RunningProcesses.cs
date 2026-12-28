using System;
using Cove.Data.Security;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cove.Data.Migrations
{
    /// <inheritdoc />
    public partial class RunningProcesses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RunningProcesses",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Machine = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "cove_ci"),
                    Role = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, collation: "cove_ci"),
                    Version = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false, collation: "cove_ci"),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RunningProcesses", x => x.Id);
                });

            migrationBuilder.Sql(InstanceSql.Hide("RunningProcesses"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RunningProcesses");
        }
    }
}
