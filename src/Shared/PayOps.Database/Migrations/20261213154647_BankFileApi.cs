using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PayOps.Database.Migrations
{
    /// <inheritdoc />
    public partial class BankFileApi : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PaymentBatch_ApprovalStatusId",
                table: "PaymentBatch");

            migrationBuilder.AddColumn<int>(
                name: "RejectedByUserId",
                table: "PaymentBatch",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RejectedDate",
                table: "PaymentBatch",
                type: "datetime2(3)",
                precision: 3,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RejectedReason",
                table: "PaymentBatch",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "PaymentBatch",
                type: "rowversion",
                rowVersion: true,
                nullable: false,
                defaultValue: new byte[0]);

            migrationBuilder.AddColumn<string>(
                name: "ChargesAccountNumber",
                table: "BankClientProfile",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EnvironmentPrefix",
                table: "BankClientProfile",
                type: "nvarchar(5)",
                maxLength: 5,
                nullable: false,
                defaultValue: "T");

            migrationBuilder.AddColumn<string>(
                name: "NominatedAccountNumber",
                table: "BankClientProfile",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "BankClientProfile",
                type: "rowversion",
                rowVersion: true,
                nullable: false,
                defaultValue: new byte[0]);

            migrationBuilder.CreateTable(
                name: "BankFile",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    PaymentBatchId = table.Column<int>(type: "int", nullable: true),
                    Direction = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    FileType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    FileName = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false),
                    Sha256Hash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Content = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ErrorMessage = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    ProcessedDate = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: true),
                    CreatedDate = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BankFile", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BankFile_PaymentBatch_PaymentBatchId",
                        column: x => x.PaymentBatchId,
                        principalTable: "PaymentBatch",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentBatch_ApprovalStatusId_BatchStatusId",
                table: "PaymentBatch",
                columns: new[] { "ApprovalStatusId", "BatchStatusId" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentBatch_RejectedByUserId",
                table: "PaymentBatch",
                column: "RejectedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_BankFile_Direction_FileType_CreatedDate",
                table: "BankFile",
                columns: new[] { "Direction", "FileType", "CreatedDate" });

            migrationBuilder.CreateIndex(
                name: "IX_BankFile_PaymentBatchId",
                table: "BankFile",
                column: "PaymentBatchId");

            migrationBuilder.CreateIndex(
                name: "IX_BankFile_Sha256Hash",
                table: "BankFile",
                column: "Sha256Hash",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_PaymentBatch_AppUser_RejectedByUserId",
                table: "PaymentBatch",
                column: "RejectedByUserId",
                principalTable: "AppUser",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PaymentBatch_AppUser_RejectedByUserId",
                table: "PaymentBatch");

            migrationBuilder.DropTable(
                name: "BankFile");

            migrationBuilder.DropIndex(
                name: "IX_PaymentBatch_ApprovalStatusId_BatchStatusId",
                table: "PaymentBatch");

            migrationBuilder.DropIndex(
                name: "IX_PaymentBatch_RejectedByUserId",
                table: "PaymentBatch");

            migrationBuilder.DropColumn(
                name: "RejectedByUserId",
                table: "PaymentBatch");

            migrationBuilder.DropColumn(
                name: "RejectedDate",
                table: "PaymentBatch");

            migrationBuilder.DropColumn(
                name: "RejectedReason",
                table: "PaymentBatch");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "PaymentBatch");

            migrationBuilder.DropColumn(
                name: "ChargesAccountNumber",
                table: "BankClientProfile");

            migrationBuilder.DropColumn(
                name: "EnvironmentPrefix",
                table: "BankClientProfile");

            migrationBuilder.DropColumn(
                name: "NominatedAccountNumber",
                table: "BankClientProfile");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "BankClientProfile");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentBatch_ApprovalStatusId",
                table: "PaymentBatch",
                column: "ApprovalStatusId");
        }
    }
}
