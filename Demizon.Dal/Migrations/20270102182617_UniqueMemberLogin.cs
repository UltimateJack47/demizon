using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Demizon.Dal.Migrations
{
    /// <inheritdoc />
    public partial class UniqueMemberLogin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Duplicates would fail the index and the app would not start. The login stays with a current member before
            // a deleted one, then with the oldest; the others get their id appended, and a few random characters when that is taken.
            migrationBuilder.Sql("""
                UPDATE Members SET Login = Login || '-' || Id || CASE
                    WHEN EXISTS (SELECT 1 FROM Members AS taken
                                 WHERE taken.Login = (Members.Login || '-' || Members.Id) COLLATE NOCASE)
                    THEN '-' || lower(hex(randomblob(3))) ELSE '' END
                WHERE EXISTS (
                    SELECT 1 FROM Members AS other
                    WHERE other.Login = Members.Login COLLATE NOCASE AND other.Id <> Members.Id
                      AND ((other.DeletedAt IS NULL AND Members.DeletedAt IS NOT NULL)
                        OR ((other.DeletedAt IS NULL) = (Members.DeletedAt IS NULL) AND other.Id < Members.Id)));
                """);

            migrationBuilder.AlterColumn<string>(
                name: "Login",
                table: "Members",
                type: "TEXT",
                maxLength: 100,
                nullable: false,
                collation: "NOCASE",
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldMaxLength: 100);

            migrationBuilder.CreateIndex(
                name: "IX_Members_Login",
                table: "Members",
                column: "Login",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Members_Login",
                table: "Members");

            migrationBuilder.AlterColumn<string>(
                name: "Login",
                table: "Members",
                type: "TEXT",
                maxLength: 100,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldMaxLength: 100,
                oldCollation: "NOCASE");
        }
    }
}
