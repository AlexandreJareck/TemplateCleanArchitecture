using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Template.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AttachmentFiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "FileId",
                table: "SourcingQuoteAttachments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "FileId",
                table: "ReceivingReceiptAttachments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "FileId",
                table: "PurchaseRequisitionAttachments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "AttachedAtUtc",
                table: "FilesStoredFiles",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_SourcingQuoteAttachments_FileId",
                table: "SourcingQuoteAttachments",
                column: "FileId");

            migrationBuilder.CreateIndex(
                name: "IX_ReceivingReceiptAttachments_FileId",
                table: "ReceivingReceiptAttachments",
                column: "FileId");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseRequisitionAttachments_FileId",
                table: "PurchaseRequisitionAttachments",
                column: "FileId");

            migrationBuilder.CreateIndex(
                name: "IX_FilesStoredFiles_CreatedBy",
                table: "FilesStoredFiles",
                column: "CreatedBy");

            migrationBuilder.AddForeignKey(
                name: "FK_PurchaseRequisitionAttachments_FilesStoredFiles_FileId",
                table: "PurchaseRequisitionAttachments",
                column: "FileId",
                principalTable: "FilesStoredFiles",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ReceivingReceiptAttachments_FilesStoredFiles_FileId",
                table: "ReceivingReceiptAttachments",
                column: "FileId",
                principalTable: "FilesStoredFiles",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SourcingQuoteAttachments_FilesStoredFiles_FileId",
                table: "SourcingQuoteAttachments",
                column: "FileId",
                principalTable: "FilesStoredFiles",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PurchaseRequisitionAttachments_FilesStoredFiles_FileId",
                table: "PurchaseRequisitionAttachments");

            migrationBuilder.DropForeignKey(
                name: "FK_ReceivingReceiptAttachments_FilesStoredFiles_FileId",
                table: "ReceivingReceiptAttachments");

            migrationBuilder.DropForeignKey(
                name: "FK_SourcingQuoteAttachments_FilesStoredFiles_FileId",
                table: "SourcingQuoteAttachments");

            migrationBuilder.DropIndex(
                name: "IX_SourcingQuoteAttachments_FileId",
                table: "SourcingQuoteAttachments");

            migrationBuilder.DropIndex(
                name: "IX_ReceivingReceiptAttachments_FileId",
                table: "ReceivingReceiptAttachments");

            migrationBuilder.DropIndex(
                name: "IX_PurchaseRequisitionAttachments_FileId",
                table: "PurchaseRequisitionAttachments");

            migrationBuilder.DropIndex(
                name: "IX_FilesStoredFiles_CreatedBy",
                table: "FilesStoredFiles");

            migrationBuilder.DropColumn(
                name: "FileId",
                table: "SourcingQuoteAttachments");

            migrationBuilder.DropColumn(
                name: "FileId",
                table: "ReceivingReceiptAttachments");

            migrationBuilder.DropColumn(
                name: "FileId",
                table: "PurchaseRequisitionAttachments");

            migrationBuilder.DropColumn(
                name: "AttachedAtUtc",
                table: "FilesStoredFiles");
        }
    }
}
