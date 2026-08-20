using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxHelper.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "documents",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    sha256 = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    storage_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    original_file_name = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    mime_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    page_count = table.Column<int>(type: "integer", nullable: true),
                    source_kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ingested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_documents", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "exclude_reasons",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_exclude_reasons", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "prompt_templates",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    body = table.Column<string>(type: "text", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_prompt_templates", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "categories",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    name_en = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    keywords = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    scope = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    default_tax_treatment = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    default_exclude_reason_id = table.Column<Guid>(type: "uuid", nullable: true),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    parent_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_categories", x => x.id);
                    table.ForeignKey(
                        name: "fk_categories_categories_parent_id",
                        column: x => x.parent_id,
                        principalTable: "categories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_categories_exclude_reasons_default_exclude_reason_id",
                        column: x => x.default_exclude_reason_id,
                        principalTable: "exclude_reasons",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "extraction_results",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: true),
                    prompt_template_id = table.Column<Guid>(type: "uuid", nullable: true),
                    model = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    raw_json = table.Column<string>(type: "jsonb", nullable: false),
                    input_tokens = table.Column<int>(type: "integer", nullable: false),
                    output_tokens = table.Column<int>(type: "integer", nullable: false),
                    cost_usd = table.Column<decimal>(type: "numeric(12,6)", precision: 12, scale: 6, nullable: true),
                    latency_ms = table.Column<int>(type: "integer", nullable: false),
                    used_vision = table.Column<bool>(type: "boolean", nullable: false),
                    error = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_extraction_results", x => x.id);
                    table.ForeignKey(
                        name: "fk_extraction_results_documents_document_id",
                        column: x => x.document_id,
                        principalTable: "documents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_extraction_results_prompt_templates_prompt_template_id",
                        column: x => x.prompt_template_id,
                        principalTable: "prompt_templates",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    direction = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    tx_date = table.Column<DateOnly>(type: "date", nullable: true),
                    financial_year = table.Column<string>(type: "character varying(9)", maxLength: 9, nullable: true),
                    merchant = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    merchant_abn = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    purpose = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    gross_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    gst_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    net_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    business_use_percent = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    category_id = table.Column<Guid>(type: "uuid", nullable: true),
                    paid_by = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    tax_treatment = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    exclude_reason_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ai_confidence = table.Column<decimal>(type: "numeric(5,4)", precision: 5, scale: 4, nullable: true),
                    needs_info = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    reviewed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reviewed_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    notes = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_entries", x => x.id);
                    table.CheckConstraint("ck_entry_business_use_percent_range", "business_use_percent >= 0 AND business_use_percent <= 100");
                    table.CheckConstraint("ck_entry_exclude_requires_reason", "tax_treatment <> 'Exclude' OR exclude_reason_id IS NOT NULL");
                    table.ForeignKey(
                        name: "fk_entries_categories_category_id",
                        column: x => x.category_id,
                        principalTable: "categories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_entries_exclude_reasons_exclude_reason_id",
                        column: x => x.exclude_reason_id,
                        principalTable: "exclude_reasons",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "merchant_rules",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    merchant_pattern = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    merchant_abn = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    default_category_id = table.Column<Guid>(type: "uuid", nullable: true),
                    default_tax_treatment = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    default_exclude_reason_id = table.Column<Guid>(type: "uuid", nullable: true),
                    default_business_use_percent = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: true),
                    hit_count = table.Column<int>(type: "integer", nullable: false),
                    last_applied_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_merchant_rules", x => x.id);
                    table.CheckConstraint("ck_merchant_rule_has_matcher", "merchant_pattern IS NOT NULL OR merchant_abn IS NOT NULL");
                    table.ForeignKey(
                        name: "fk_merchant_rules_categories_default_category_id",
                        column: x => x.default_category_id,
                        principalTable: "categories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_merchant_rules_exclude_reasons_default_exclude_reason_id",
                        column: x => x.default_exclude_reason_id,
                        principalTable: "exclude_reasons",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "entry_documents",
                columns: table => new
                {
                    entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    linked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_entry_documents", x => new { x.entry_id, x.document_id });
                    table.ForeignKey(
                        name: "fk_entry_documents_documents_document_id",
                        column: x => x.document_id,
                        principalTable: "documents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_entry_documents_entries_entry_id",
                        column: x => x.entry_id,
                        principalTable: "entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "line_items",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    qty = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    unit_price = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    line_total = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    gst_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    is_gst_free = table.Column<bool>(type: "boolean", nullable: false),
                    tax_treatment = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    category_id = table.Column<Guid>(type: "uuid", nullable: true),
                    sort_order = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_line_items", x => x.id);
                    table.ForeignKey(
                        name: "fk_line_items_categories_category_id",
                        column: x => x.category_id,
                        principalTable: "categories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_line_items_entries_entry_id",
                        column: x => x.entry_id,
                        principalTable: "entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_categories_default_exclude_reason_id",
                table: "categories",
                column: "default_exclude_reason_id");

            migrationBuilder.CreateIndex(
                name: "ix_categories_is_active",
                table: "categories",
                column: "is_active");

            migrationBuilder.CreateIndex(
                name: "ix_categories_name",
                table: "categories",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_categories_parent_id",
                table: "categories",
                column: "parent_id");

            migrationBuilder.CreateIndex(
                name: "ix_documents_ingested_at",
                table: "documents",
                column: "ingested_at");

            migrationBuilder.CreateIndex(
                name: "ix_documents_sha256",
                table: "documents",
                column: "sha256",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_entries_category_id",
                table: "entries",
                column: "category_id");

            migrationBuilder.CreateIndex(
                name: "ix_entries_exclude_reason_id",
                table: "entries",
                column: "exclude_reason_id");

            migrationBuilder.CreateIndex(
                name: "ix_entries_financial_year_tax_treatment",
                table: "entries",
                columns: new[] { "financial_year", "tax_treatment" });

            migrationBuilder.CreateIndex(
                name: "ix_entries_status",
                table: "entries",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ix_entries_tx_date",
                table: "entries",
                column: "tx_date");

            migrationBuilder.CreateIndex(
                name: "ix_entry_duplicate_probe",
                table: "entries",
                columns: new[] { "merchant", "tx_date", "gross_amount" });

            migrationBuilder.CreateIndex(
                name: "ix_entry_documents_document_id",
                table: "entry_documents",
                column: "document_id");

            migrationBuilder.CreateIndex(
                name: "ix_exclude_reasons_name",
                table: "exclude_reasons",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_extraction_results_created_at",
                table: "extraction_results",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ix_extraction_results_document_id_prompt_template_id",
                table: "extraction_results",
                columns: new[] { "document_id", "prompt_template_id" });

            migrationBuilder.CreateIndex(
                name: "ix_extraction_results_prompt_template_id",
                table: "extraction_results",
                column: "prompt_template_id");

            migrationBuilder.CreateIndex(
                name: "ix_line_items_category_id",
                table: "line_items",
                column: "category_id");

            migrationBuilder.CreateIndex(
                name: "ix_line_items_entry_id",
                table: "line_items",
                column: "entry_id");

            migrationBuilder.CreateIndex(
                name: "ix_merchant_rules_default_category_id",
                table: "merchant_rules",
                column: "default_category_id");

            migrationBuilder.CreateIndex(
                name: "ix_merchant_rules_default_exclude_reason_id",
                table: "merchant_rules",
                column: "default_exclude_reason_id");

            migrationBuilder.CreateIndex(
                name: "ix_merchant_rules_is_active",
                table: "merchant_rules",
                column: "is_active");

            migrationBuilder.CreateIndex(
                name: "ix_merchant_rules_merchant_abn",
                table: "merchant_rules",
                column: "merchant_abn");

            migrationBuilder.CreateIndex(
                name: "ix_prompt_templates_key_version",
                table: "prompt_templates",
                columns: new[] { "key", "version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_prompt_template_one_active_per_key",
                table: "prompt_templates",
                column: "key",
                unique: true,
                filter: "is_active");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "entry_documents");

            migrationBuilder.DropTable(
                name: "extraction_results");

            migrationBuilder.DropTable(
                name: "line_items");

            migrationBuilder.DropTable(
                name: "merchant_rules");

            migrationBuilder.DropTable(
                name: "documents");

            migrationBuilder.DropTable(
                name: "prompt_templates");

            migrationBuilder.DropTable(
                name: "entries");

            migrationBuilder.DropTable(
                name: "categories");

            migrationBuilder.DropTable(
                name: "exclude_reasons");
        }
    }
}
