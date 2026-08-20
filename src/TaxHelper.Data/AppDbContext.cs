using Microsoft.EntityFrameworkCore;
using TaxHelper.Domain;

namespace TaxHelper.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Entry> Entries => Set<Entry>();
    public DbSet<LineItem> LineItems => Set<LineItem>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<ExcludeReason> ExcludeReasons => Set<ExcludeReason>();
    public DbSet<PromptTemplate> PromptTemplates => Set<PromptTemplate>();
    public DbSet<Document> Documents => Set<Document>();
    public DbSet<EntryDocument> EntryDocuments => Set<EntryDocument>();
    public DbSet<ExtractionResult> ExtractionResults => Set<ExtractionResult>();
    public DbSet<MerchantRule> MerchantRules => Set<MerchantRule>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        base.OnModelCreating(modelBuilder);

        var b = modelBuilder;

        // 所有枚举以字符串存储，而非 int。
        // 理由：(1) 直接查库时可读，这个库会被手写 SQL 查询；
        //      (2) 对枚举成员重排序免疫——int 存储下重排会静默改变历史数据的含义。
        foreach (var entity in b.Model.GetEntityTypes())
        {
            foreach (var prop in entity.GetProperties())
            {
                var type = Nullable.GetUnderlyingType(prop.ClrType) ?? prop.ClrType;
                if (type.IsEnum)
                {
                    prop.SetProviderClrType(typeof(string));
                    prop.SetMaxLength(32);
                }
            }
        }

        ConfigureEntry(b);
        ConfigureLineItem(b);
        ConfigureCategory(b);
        ConfigureExcludeReason(b);
        ConfigurePromptTemplate(b);
        ConfigureDocument(b);
        ConfigureEntryDocument(b);
        ConfigureExtractionResult(b);
        ConfigureMerchantRule(b);
    }

    private static void ConfigureEntry(ModelBuilder b) => b.Entity<Entry>(e =>
    {
        e.Property(x => x.Merchant).HasMaxLength(200).IsRequired();
        e.Property(x => x.MerchantAbn).HasMaxLength(20);
        e.Property(x => x.Description).HasMaxLength(1000).IsRequired();
        e.Property(x => x.Purpose).HasMaxLength(1000);
        e.Property(x => x.FinancialYear).HasMaxLength(9);
        e.Property(x => x.Currency).HasMaxLength(3).IsRequired().HasDefaultValue("AUD");
        e.Property(x => x.ReviewedBy).HasMaxLength(100);

        e.Property(x => x.GrossAmount).HasPrecision(18, 2);
        e.Property(x => x.GstAmount).HasPrecision(18, 2);
        e.Property(x => x.NetAmount).HasPrecision(18, 2);
        e.Property(x => x.BusinessUsePercent).HasPrecision(5, 2);
        e.Property(x => x.AiConfidence).HasPrecision(5, 4);

        // 计算属性不落库，避免与源字段漂移
        e.Ignore(x => x.DeductibleAmount);
        e.Ignore(x => x.ClaimableGst);

        // 报表主路径：按财年 + 报税口径分组
        e.HasIndex(x => new { x.FinancialYear, x.TaxTreatment });
        e.HasIndex(x => x.Status);
        e.HasIndex(x => x.TxDate);
        e.HasIndex(x => x.CategoryId);

        // BR-09 疑似重复检测：金额 + 日期 + 商家三同
        e.HasIndex(x => new { x.Merchant, x.TxDate, x.GrossAmount })
            .HasDatabaseName("ix_entry_duplicate_probe");

        e.HasOne(x => x.Category).WithMany()
            .HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);

        e.HasOne(x => x.ExcludeReason).WithMany()
            .HasForeignKey(x => x.ExcludeReasonId).OnDelete(DeleteBehavior.Restrict);

        // BR-07 在存储层强制执行。
        // 校验器会先给出友好提示，但这条约束是真正的保证——绕不过去。
        // 理由：导出的「02-已排除」sheet 每行都必须能告诉会计师为什么排除。
        e.ToTable(t => t.HasCheckConstraint(
            "ck_entry_exclude_requires_reason",
            "tax_treatment <> 'Exclude' OR exclude_reason_id IS NOT NULL"));

        // 商用比例只能是 0–100
        e.ToTable(t => t.HasCheckConstraint(
            "ck_entry_business_use_percent_range",
            "business_use_percent >= 0 AND business_use_percent <= 100"));
    });

    private static void ConfigureLineItem(ModelBuilder b) => b.Entity<LineItem>(e =>
    {
        e.Property(x => x.Description).HasMaxLength(500).IsRequired();
        e.Property(x => x.Qty).HasPrecision(18, 4);
        e.Property(x => x.UnitPrice).HasPrecision(18, 4);
        e.Property(x => x.LineTotal).HasPrecision(18, 2);
        e.Property(x => x.GstAmount).HasPrecision(18, 2);

        e.HasOne(x => x.Entry).WithMany(x => x.LineItems)
            .HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Cascade);

        e.HasOne(x => x.Category).WithMany()
            .HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
    });

    private static void ConfigureCategory(ModelBuilder b) => b.Entity<Category>(e =>
    {
        e.Property(x => x.Name).HasMaxLength(100).IsRequired();
        e.Property(x => x.NameEn).HasMaxLength(100).IsRequired();
        // Description 是喂给模型的归类依据，不设上限过小
        e.Property(x => x.Description).HasMaxLength(2000).IsRequired();
        e.Property(x => x.Keywords).HasMaxLength(1000);

        e.HasIndex(x => x.Name).IsUnique();
        e.HasIndex(x => x.IsActive);

        e.HasOne(x => x.Parent).WithMany()
            .HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Restrict);

        e.HasOne(x => x.DefaultExcludeReason).WithMany()
            .HasForeignKey(x => x.DefaultExcludeReasonId).OnDelete(DeleteBehavior.Restrict);
    });

    private static void ConfigureExcludeReason(ModelBuilder b) => b.Entity<ExcludeReason>(e =>
    {
        e.Property(x => x.Name).HasMaxLength(100).IsRequired();
        e.Property(x => x.Description).HasMaxLength(500);
        e.HasIndex(x => x.Name).IsUnique();
    });

    private static void ConfigurePromptTemplate(ModelBuilder b) => b.Entity<PromptTemplate>(e =>
    {
        e.Property(x => x.Key).HasMaxLength(50).IsRequired();
        e.Property(x => x.Body).IsRequired();
        e.Property(x => x.Note).HasMaxLength(500);

        // 版本永不覆盖 → (Key, Version) 唯一
        e.HasIndex(x => new { x.Key, x.Version }).IsUnique();

        // 同一 Key 下只能有一条生效版本。部分唯一索引在存储层保证这点，
        // 避免"激活新版本时忘记停用旧版本"这类竞态。
        e.HasIndex(x => x.Key)
            .IsUnique()
            .HasFilter("is_active")
            .HasDatabaseName("ux_prompt_template_one_active_per_key");
    });

    private static void ConfigureDocument(ModelBuilder b) => b.Entity<Document>(e =>
    {
        e.Property(x => x.Sha256).HasMaxLength(64).IsRequired().IsFixedLength();
        e.Property(x => x.StorageKey).HasMaxLength(200).IsRequired();
        e.Property(x => x.OriginalFileName).HasMaxLength(500).IsRequired();
        e.Property(x => x.MimeType).HasMaxLength(100).IsRequired();

        // BR-08 去重的存储层保证：同一内容只可能有一行
        e.HasIndex(x => x.Sha256).IsUnique();
        e.HasIndex(x => x.IngestedAt);
    });

    private static void ConfigureEntryDocument(ModelBuilder b) => b.Entity<EntryDocument>(e =>
    {
        e.HasKey(x => new { x.EntryId, x.DocumentId });
        e.Property(x => x.Role).HasMaxLength(50);

        e.HasOne(x => x.Entry).WithMany(x => x.Documents)
            .HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Cascade);

        e.HasOne(x => x.Document).WithMany(x => x.Entries)
            .HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
    });

    private static void ConfigureExtractionResult(ModelBuilder b) => b.Entity<ExtractionResult>(e =>
    {
        e.Property(x => x.Model).HasMaxLength(100).IsRequired();

        // jsonb 而非 text：可以直接用 SQL 查历史抽取结果的某个字段，
        // 做「试跑 diff」时不必反序列化几百条记录。选 Postgres 的主要动机之一。
        e.Property(x => x.RawJson).HasColumnType("jsonb").IsRequired();

        e.Property(x => x.CostUsd).HasPrecision(12, 6);
        e.Property(x => x.Error).HasMaxLength(2000);

        e.HasIndex(x => x.CreatedAt);
        e.HasIndex(x => new { x.DocumentId, x.PromptTemplateId });

        e.HasOne(x => x.Document).WithMany(x => x.ExtractionResults)
            .HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);

        e.HasOne(x => x.PromptTemplate).WithMany()
            .HasForeignKey(x => x.PromptTemplateId).OnDelete(DeleteBehavior.Restrict);
    });

    private static void ConfigureMerchantRule(ModelBuilder b) => b.Entity<MerchantRule>(e =>
    {
        e.Property(x => x.MerchantPattern).HasMaxLength(200);
        e.Property(x => x.MerchantAbn).HasMaxLength(20);
        e.Property(x => x.DefaultBusinessUsePercent).HasPrecision(5, 2);

        e.HasIndex(x => x.MerchantAbn);
        e.HasIndex(x => x.IsActive);

        e.HasOne(x => x.DefaultCategory).WithMany()
            .HasForeignKey(x => x.DefaultCategoryId).OnDelete(DeleteBehavior.Restrict);

        e.HasOne(x => x.DefaultExcludeReason).WithMany()
            .HasForeignKey(x => x.DefaultExcludeReasonId).OnDelete(DeleteBehavior.Restrict);

        // 名称模式和 ABN 至少要有一个，否则规则无法匹配任何东西
        e.ToTable(t => t.HasCheckConstraint(
            "ck_merchant_rule_has_matcher",
            "merchant_pattern IS NOT NULL OR merchant_abn IS NOT NULL"));
    });

    public override int SaveChanges()
    {
        BackfillFinancialYear();
        return base.SaveChanges();
    }

    public override Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        BackfillFinancialYear();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>
    /// BR-05：财年由 <see cref="Entry.TxDate"/> 单向推导，在此统一回填。
    /// <para>放在 SaveChanges 而不是让调用方设置，是为了消除漂移的可能——
    /// 任何路径写入的条目，财年都由同一个函数算出。</para>
    /// </summary>
    private void BackfillFinancialYear()
    {
        foreach (var tracked in ChangeTracker.Entries<Entry>())
        {
            if (tracked.State is not (EntityState.Added or EntityState.Modified))
            {
                continue;
            }

            tracked.Entity.FinancialYear = tracked.Entity.TxDate is { } d
                ? AustralianFinancialYear.For(d)
                : null;
        }
    }
}
