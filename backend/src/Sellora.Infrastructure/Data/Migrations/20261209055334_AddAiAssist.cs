using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Sellora.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddAiAssist : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AiProviderConnections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ProviderType = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Capability = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    EndpointUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ModelName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ApiKeyProtected = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: true),
                    ApiKeyHint = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    TimeoutSeconds = table.Column<int>(type: "integer", nullable: false, defaultValue: 15),
                    MaxConcurrentRequests = table.Column<int>(type: "integer", nullable: false, defaultValue: 4),
                    IsEnabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    IsDefault = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    LastTestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastTestResult = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    LastLatencyMs = table.Column<int>(type: "integer", nullable: true),
                    LastError = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    LastErrorAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiProviderConnections", x => x.Id);
                    table.CheckConstraint("CK_AiProviderConnections_Capability", "\"Capability\" IN ('Text', 'Speech')");
                    table.CheckConstraint("CK_AiProviderConnections_Default_Enabled", "NOT \"IsDefault\" OR \"IsEnabled\"");
                    table.CheckConstraint("CK_AiProviderConnections_EndpointUrl", "\"ProviderType\" NOT IN ('AzureOpenAi', 'OpenAiCompatible') OR (\"EndpointUrl\" IS NOT NULL AND btrim(\"EndpointUrl\") <> '')");
                    table.CheckConstraint("CK_AiProviderConnections_Id_NotEmpty", "\"Id\" <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("CK_AiProviderConnections_LastTestResult", "\"LastTestResult\" IS NULL OR \"LastTestResult\" IN ('Success', 'Failed')");
                    table.CheckConstraint("CK_AiProviderConnections_MaxConcurrentRequests", "\"MaxConcurrentRequests\" BETWEEN 1 AND 50");
                    table.CheckConstraint("CK_AiProviderConnections_Name_NotEmpty", "btrim(\"Name\") <> ''");
                    table.CheckConstraint("CK_AiProviderConnections_ProviderType", "\"ProviderType\" IN ('OpenAi', 'Anthropic', 'Gemini', 'AzureOpenAi', 'OpenAiCompatible')");
                    table.CheckConstraint("CK_AiProviderConnections_TimeoutSeconds", "\"TimeoutSeconds\" BETWEEN 5 AND 60");
                });

            migrationBuilder.CreateTable(
                name: "AiUsageCounters",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    PeriodMonth = table.Column<DateOnly>(type: "date", nullable: false),
                    Requests = table.Column<int>(type: "integer", nullable: false),
                    FailedRequests = table.Column<int>(type: "integer", nullable: false),
                    InputTokens = table.Column<long>(type: "bigint", nullable: false),
                    OutputTokens = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiUsageCounters", x => new { x.CompanyId, x.PeriodMonth });
                    table.CheckConstraint("CK_AiUsageCounters_Counts_NonNegative", "\"Requests\" >= 0 AND \"FailedRequests\" >= 0 AND \"InputTokens\" >= 0 AND \"OutputTokens\" >= 0");
                    table.CheckConstraint("CK_AiUsageCounters_Failed_LE_Requests", "\"FailedRequests\" <= \"Requests\"");
                    table.CheckConstraint("CK_AiUsageCounters_PeriodMonth_FirstDay", "EXTRACT(DAY FROM \"PeriodMonth\") = 1");
                    table.ForeignKey(
                        name: "FK_AiUsageCounters_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CompanyAiSettings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    IsEnabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    VoiceMode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "Off"),
                    MonthlyRequestCap = table.Column<int>(type: "integer", nullable: true),
                    MonthlyTokenCap = table.Column<long>(type: "bigint", nullable: true),
                    ConsentNoticeVersion = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    EnabledAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    EnabledByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CompanyAiSettings", x => x.Id);
                    table.CheckConstraint("CK_CompanyAiSettings_Enabled_Stamp", "NOT \"IsEnabled\" OR (\"EnabledAt\" IS NOT NULL AND \"EnabledByUserId\" IS NOT NULL)");
                    table.CheckConstraint("CK_CompanyAiSettings_MonthlyRequestCap", "\"MonthlyRequestCap\" IS NULL OR \"MonthlyRequestCap\" > 0");
                    table.CheckConstraint("CK_CompanyAiSettings_MonthlyTokenCap", "\"MonthlyTokenCap\" IS NULL OR \"MonthlyTokenCap\" > 0");
                    table.CheckConstraint("CK_CompanyAiSettings_VoiceMode", "\"VoiceMode\" IN ('Off', 'Browser', 'Provider')");
                    table.ForeignKey(
                        name: "FK_CompanyAiSettings_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DataProtectionKeys",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    FriendlyName = table.Column<string>(type: "text", nullable: true),
                    Xml = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DataProtectionKeys", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AuditEvents_Company_Action_OccurredAt",
                table: "AuditEvents",
                columns: new[] { "CompanyId", "Action", "OccurredAt" },
                descending: new[] { false, false, true });

            migrationBuilder.CreateIndex(
                name: "IX_AiProviderConnections_Capability_IsEnabled",
                table: "AiProviderConnections",
                columns: new[] { "Capability", "IsEnabled" });

            migrationBuilder.CreateIndex(
                name: "IX_AiProviderConnections_Default_Capability",
                table: "AiProviderConnections",
                column: "Capability",
                unique: true,
                filter: "\"IsDefault\" AND \"IsEnabled\"");

            migrationBuilder.CreateIndex(
                name: "IX_AiProviderConnections_Name",
                table: "AiProviderConnections",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CompanyAiSettings_CompanyId",
                table: "CompanyAiSettings",
                column: "CompanyId",
                unique: true);

            // AI assist D9: catalogue code, granted per role (no RolePermissions grant; Administrator holds it implicitly).
            // The seeder adds the same row on startup; ON CONFLICT keeps this deterministic id (AddAnnouncements scheme).
            migrationBuilder.Sql("""
                INSERT INTO "Permissions" ("Id", "Code", "Module", "Action", "Description") VALUES
                  (md5('perm:Ai.Assist')::uuid, 'Ai.Assist', 'Administration', 'Use AI assist',
                   'Improve and translate reasons and notes with AI (the company must also switch AI on).')
                ON CONFLICT ("Code") DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Dev/local only. Loses AI connections, company AI settings, usage counters and the Data Protection
            // key ring (stored provider keys must be re-entered); no business data is affected.
            migrationBuilder.Sql("""
                DELETE FROM "RolePermissions" WHERE "PermissionId" IN (SELECT "Id" FROM "Permissions" WHERE "Code" = 'Ai.Assist');
                DELETE FROM "Permissions" WHERE "Code" = 'Ai.Assist';
                """);

            migrationBuilder.DropTable(
                name: "AiProviderConnections");

            migrationBuilder.DropTable(
                name: "AiUsageCounters");

            migrationBuilder.DropTable(
                name: "CompanyAiSettings");

            migrationBuilder.DropTable(
                name: "DataProtectionKeys");

            migrationBuilder.DropIndex(
                name: "IX_AuditEvents_Company_Action_OccurredAt",
                table: "AuditEvents");
        }
    }
}
