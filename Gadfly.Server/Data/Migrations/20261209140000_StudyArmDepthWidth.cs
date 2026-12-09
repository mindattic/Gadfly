using Gadfly.Server.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Gadfly.Server.Data.Migrations
{
    /// <summary>
    /// Depth-versus-width arms (GAD-T1105, ElenchusAtScale 7.2, H3): a study arm may set how many of the exam's objectives its
    /// students are examined on and the fewest questions each gets, at the exam's own time budget. Two nullable columns on
    /// StudyArms; null keeps the exam's own settings, so existing arms are unchanged. Written by hand with no target-model
    /// designer, so it carries no other change pending in the model.
    /// </summary>
    [DbContext(typeof(GadflyDbContext))]
    [Migration("20261209140000_StudyArmDepthWidth")]
    public partial class StudyArmDepthWidth : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ObjectiveCount",
                schema: "gadfly",
                table: "StudyArms",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MinimumDepth",
                schema: "gadfly",
                table: "StudyArms",
                type: "int",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "ObjectiveCount", schema: "gadfly", table: "StudyArms");
            migrationBuilder.DropColumn(name: "MinimumDepth", schema: "gadfly", table: "StudyArms");
        }
    }
}
