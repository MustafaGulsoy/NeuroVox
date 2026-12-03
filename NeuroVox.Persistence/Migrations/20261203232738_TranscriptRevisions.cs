using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NeuroVox.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TranscriptRevisions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Target",
                schema: "neurovox",
                table: "TrainingRuns",
                type: "text",
                nullable: false,
                defaultValue: "conversion");

            migrationBuilder.CreateTable(
                name: "TranscriptRevisions",
                schema: "neurovox",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecordingId = table.Column<Guid>(type: "uuid", nullable: false),
                    Text = table.Column<string>(type: "text", nullable: true),
                    Source = table.Column<string>(type: "text", nullable: false),
                    Model = table.Column<string>(type: "text", nullable: true),
                    Author = table.Column<string>(type: "text", nullable: true),
                    Note = table.Column<string>(type: "text", nullable: true),
                    RowCreatedDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RowUpdatedDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RowIsActive = table.Column<bool>(type: "boolean", nullable: false),
                    RowIsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TranscriptRevisions", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TranscriptRevisions_RecordingId",
                schema: "neurovox",
                table: "TranscriptRevisions",
                column: "RecordingId");

            // Today's transcripts become the first revision. Recognizer texts are kept as "asr"; hand-corrected ones as "manual"
            // (their original recognizer text was overwritten before history existed and cannot be recovered).
            migrationBuilder.Sql(@"
                INSERT INTO neurovox.""TranscriptRevisions"" (""Id"",""CustomerId"",""RecordingId"",""Text"",""Source"",""Model"",""Author"",""Note"",""RowCreatedDate"",""RowIsActive"",""RowIsDeleted"")
                SELECT gen_random_uuid(), r.""CustomerId"", r.""Id"", r.""TranscriptText"",
                       CASE WHEN r.""TranscriptSource"" = 'manual' THEN 'manual' ELSE 'asr' END,
                       CASE WHEN r.""TranscriptSource"" = 'manual' THEN NULL ELSE r.""TranscriberVersion"" END,
                       NULL,
                       CASE WHEN r.""TranscriptSource"" = 'manual' THEN 'geçmiş başlamadan önceki elle düzeltilmiş metin (özgün tanıma metni kayıtlı değil)' ELSE 'geçmiş başlamadan önceki metin' END,
                       now(), true, false
                FROM neurovox.""SpeechRecordings"" r
                WHERE r.""TranscriptText"" IS NOT NULL AND r.""RowIsDeleted"" = false;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TranscriptRevisions",
                schema: "neurovox");

            migrationBuilder.DropColumn(
                name: "Target",
                schema: "neurovox",
                table: "TrainingRuns");
        }
    }
}
