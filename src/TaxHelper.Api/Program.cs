using System.Reflection;
using Microsoft.EntityFrameworkCore;
using TaxHelper.Ai;
using TaxHelper.Data;
using TaxHelper.Domain;
using TaxHelper.Export;
using TaxHelper.Pipeline;
using TaxHelper.Storage;
using TaxHelper.Validation;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();

var connectionString = builder.Configuration.GetConnectionString("Default");
builder.Services.AddDbContext<AppDbContext>(o => o
    .UseNpgsql(connectionString)
    // snake_case 命名：这个库会被手写 SQL 查询（核对 GST 汇总、排查归类问题），
    // Postgres 下 PascalCase 标识符每次都要加双引号，snake_case 不用。
    .UseSnakeCaseNamingConvention());

// ---- 配置绑定 ----
builder.Services.Configure<OpenAiOptions>(
    builder.Configuration.GetSection(OpenAiOptions.SectionName));
builder.Services.Configure<ValidationOptions>(
    builder.Configuration.GetSection(ValidationOptions.SectionName));

// OpenAiOptions 需要把 user-secrets 里的 ApiKey 合进来，
// 所以不能直接用 IOptions —— 单独造一个带 key 的实例。
builder.Services.AddSingleton(sp =>
{
    var o = new OpenAiOptions();
    builder.Configuration.GetSection(OpenAiOptions.SectionName).Bind(o);
    o.ApiKey = builder.Configuration["OpenAI:ApiKey"] ?? string.Empty;
    return o;
});
builder.Services.AddSingleton(sp =>
{
    var o = new ValidationOptions();
    builder.Configuration.GetSection(ValidationOptions.SectionName).Bind(o);
    return o;
});

// ---- 领域服务 ----
// IFileStore 是 Azure 迁移唯一要换的注册点（ADR-006）：
// 换成 BlobFileStore 后，调用方与数据库里的 StorageKey 都不用改。
builder.Services.AddSingleton<IFileStore>(sp => new LocalFileStore(
    builder.Configuration["Storage:RootPath"] ?? "store"));
builder.Services.AddSingleton<DocumentPreparer>();
builder.Services.AddSingleton<IExtractionService, OpenAiExtractionService>();
builder.Services.AddSingleton<EntryValidator>();
builder.Services.AddSingleton<DuplicateProbe>();

// ---- 处理管线 ----
// IIngestQueue 是 Azure 迁移的第二个替换点（ADR-006）：
// 换成 Storage Queue + Event Grid 后，DocumentPipeline 一行不改。
builder.Services.AddSingleton<IIngestQueue, ChannelIngestQueue>();
builder.Services.AddScoped<DocumentIntake>();
builder.Services.AddScoped<DocumentPipeline>();
builder.Services.AddScoped<FinancialYearReport>();
builder.Services.AddScoped<LedgerWorkbook>();
builder.Services.AddHostedService<ProcessingWorker>();

// 前端 dev server 跨域。手机访问时把局域网 IP 加进 appsettings 的 Cors:AllowedOrigins
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(allowedOrigins)
    .AllowAnyHeader()
    .AllowAnyMethod()));

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseCors();

// 启动即报告配置缺口，而不是等第一次调用才炸。
// 缺口只警告不中断：OpenAI key 未配置时，记账查询等功能仍应可用。
var missing = new List<string>();
if (string.IsNullOrWhiteSpace(connectionString))
{
    missing.Add("ConnectionStrings:Default");
}

if (string.IsNullOrWhiteSpace(app.Configuration["OpenAI:ApiKey"]))
{
    missing.Add("OpenAI:ApiKey");
}

if (string.IsNullOrWhiteSpace(app.Configuration["OpenAI:Model"]))
{
    missing.Add("OpenAI:Model");
}

if (missing.Count > 0)
{
    app.Logger.LogWarning(
        "以下配置未设置，相关功能不可用：{Missing}。密钥用 dotnet user-secrets set 录入（见 README）。",
        string.Join(", ", missing));
}

// 初始数据播种。只在表为空时插入，之后这些行的主人是用户 —— 见 DatabaseSeeder 的说明。
if (!string.IsNullOrWhiteSpace(connectionString))
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    if ((await db.Database.GetPendingMigrationsAsync().ConfigureAwait(false)).Any())
    {
        app.Logger.LogWarning("存在未应用的 migration，请先运行 dotnet ef database update。跳过播种。");
    }
    else
    {
        await DatabaseSeeder.SeedAsync(db).ConfigureAwait(false);
    }
}

var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "unknown";

app.MapGet("/health", async (AppDbContext db, IIngestQueue queue, CancellationToken ct) =>
{
    var dbReachable = false;
    string? dbError = null;
    try
    {
        dbReachable = await db.Database.CanConnectAsync(ct).ConfigureAwait(false);
    }
    catch (InvalidOperationException ex)
    {
        dbError = ex.Message;
    }
    catch (Npgsql.NpgsqlException ex)
    {
        dbError = ex.Message;
    }

    return Results.Ok(new
    {
        status = dbReachable ? "ok" : "degraded",
        version,
        environment = app.Environment.EnvironmentName,
        database = new
        {
            reachable = dbReachable,
            error = dbError,
            pendingMigrations = dbReachable
                ? (await db.Database.GetPendingMigrationsAsync(ct).ConfigureAwait(false)).Count()
                : (int?)null,
            categories = dbReachable ? await db.Categories.CountAsync(ct).ConfigureAwait(false) : (int?)null,
            entries = dbReachable ? await db.Entries.CountAsync(ct).ConfigureAwait(false) : (int?)null,
        },
        queue = new { pending = queue.PendingCount },
        secretsConfigured = new
        {
            database = !string.IsNullOrWhiteSpace(connectionString),
            openAiKey = !string.IsNullOrWhiteSpace(app.Configuration["OpenAI:ApiKey"]),
            openAiModel = !string.IsNullOrWhiteSpace(app.Configuration["OpenAI:Model"]),
        },
    });
})
.WithName("Health");

// ---------------------------------------------------------------- 快速记账
// 主入口（Step 6 会补前端）。0..n 个文件 + 一个 note。
// note → Entry.Purpose：这是票面上查不到、AI 永远推不出来的信息。
app.MapPost("/api/entries/quick", async (
    HttpRequest request, DocumentIntake intake, CancellationToken ct) =>
{
    if (!request.HasFormContentType)
    {
        return Results.BadRequest(new { error = "需要 multipart/form-data" });
    }

    var form = await request.ReadFormAsync(ct).ConfigureAwait(false);
    var note = form["note"].ToString();
    var results = new List<object>();

    foreach (var file in form.Files)
    {
        await using var stream = file.OpenReadStream();
        var r = await intake.IngestAsync(
            stream, file.FileName, file.ContentType ?? "application/octet-stream",
            DocumentSourceKind.QuickEntry, note, ct).ConfigureAwait(false);

        results.Add(new
        {
            fileName = file.FileName,
            documentId = r.DocumentId,
            isDuplicate = r.IsDuplicate,
            enqueued = r.Enqueued,
            message = r.Message,
        });
    }

    if (form.Files.Count == 0 && string.IsNullOrWhiteSpace(note))
    {
        return Results.BadRequest(new { error = "至少要有一个文件或一句备注" });
    }

    return Results.Accepted(value: new
    {
        note,
        files = results,
        hint = "识别在后台进行，完成后条目会出现在待确认列表。",
    });
})
.WithName("QuickEntry")
.DisableAntiforgery();

// ---------------------------------------------------------------- 待确认列表
app.MapGet("/api/entries", async (
    AppDbContext db, string? status, string? financialYear,
    bool? needsInfo, CancellationToken ct) =>
{
    var q = db.Entries.AsNoTracking().AsQueryable();

    if (Enum.TryParse<EntryStatus>(status, ignoreCase: true, out var parsed))
    {
        q = q.Where(e => e.Status == parsed);
    }

    if (!string.IsNullOrWhiteSpace(financialYear))
    {
        q = q.Where(e => e.FinancialYear == financialYear);
    }

    if (needsInfo is true)
    {
        q = q.Where(e => e.NeedsInfo);
    }

    var items = await q
        .OrderByDescending(e => e.CreatedAt)
        .Take(200)
        .Select(e => new
        {
            e.Id,
            e.Direction,
            e.TxDate,
            e.FinancialYear,
            e.Merchant,
            e.Description,
            e.Purpose,
            e.GrossAmount,
            e.GstAmount,
            e.NetAmount,
            e.BusinessUsePercent,
            category = e.Category == null ? null : e.Category.Name,
            e.PaidBy,
            e.TaxTreatment,
            excludeReason = e.ExcludeReason == null ? null : e.ExcludeReason.Name,
            e.Status,
            e.AiConfidence,
            e.NeedsInfo,
            e.Notes,
            documentCount = e.Documents.Count,
            lineItemCount = e.LineItems.Count,
        })
        .ToListAsync(ct)
        .ConfigureAwait(false);

    return Results.Ok(items);
})
.WithName("ListEntries");

// ---------------------------------------------------------------- 财年报表
// 财年列表。未归属桶排最前 —— 它是待处理的异常，不该埋在末尾。
app.MapGet("/api/reports/financial-years", async (
    FinancialYearReport report, CancellationToken ct) =>
    Results.Ok(await report.ListYearsAsync(ct).ConfigureAwait(false)))
.WithName("ListFinancialYears");

// 单财年汇总。confirmedOnly=true 是交会计师的口径（只含已确认）；
// false 是自己看进度的口径（含待确认）。两个口径必须标清楚是哪个 ——
// 把待确认算进「可报总额」会给出一个偏高且随时变动的数字。
app.MapGet("/api/reports/financial-years/{fy}", async (
    string fy, FinancialYearReport report, bool? confirmedOnly, CancellationToken ct) =>
    Results.Ok(await report
        .SummariseAsync(fy, confirmedOnly ?? true, ct)
        .ConfigureAwait(false)))
.WithName("FinancialYearSummary");

// 下载财年 Excel。财年末交给报税师的那一份。
app.MapGet("/api/reports/financial-years/{fy}/export", async (
    string fy, LedgerWorkbook workbook, CancellationToken ct) =>
{
    using var wb = await workbook.BuildAsync(fy, ct).ConfigureAwait(false);
    var ms = new MemoryStream();
    wb.SaveAs(ms);
    ms.Position = 0;

    var safe = new string([.. fy.Where(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-')]);
    return Results.File(ms,
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        $"ES-Software-记账-{(safe.Length > 0 ? safe : "未归属")}.xlsx");
})
.WithName("ExportFinancialYear");

await app.RunAsync().ConfigureAwait(false);
