using System.Reflection;
using Microsoft.EntityFrameworkCore;
using TaxHelper.Ai;
using TaxHelper.Data;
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

app.MapGet("/health", async (AppDbContext db, CancellationToken ct) =>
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
        secretsConfigured = new
        {
            database = !string.IsNullOrWhiteSpace(connectionString),
            openAiKey = !string.IsNullOrWhiteSpace(app.Configuration["OpenAI:ApiKey"]),
            openAiModel = !string.IsNullOrWhiteSpace(app.Configuration["OpenAI:Model"]),
        },
    });
})
.WithName("Health");

await app.RunAsync().ConfigureAwait(false);
