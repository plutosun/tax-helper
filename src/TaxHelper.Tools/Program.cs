using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaxHelper.Ai;
using TaxHelper.Data;
using TaxHelper.Tools;

var config = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: true)
    .AddUserSecrets("taxhelper-api")
    .AddEnvironmentVariables()
    .Build();

var command = args.FirstOrDefault()?.ToLowerInvariant();
var rest = args.Skip(1).ToArray();

return command switch
{
    "models" => await ModelsCommand.RunAsync(config, rest),
    "extract" => await ExtractCommand.RunAsync(config, rest),
    "bakeoff" => await BakeoffCommand.RunAsync(config, rest),
    "prompt" => await PromptCommand.RunAsync(config, rest),
    "export" => await ExportCommand.RunAsync(config, rest),
    "import-legacy" => await ImportLegacyCommand.RunAsync(config, rest),
    _ => PrintUsage(),
};

static int PrintUsage()
{
    Console.WriteLine("""
        tax-helper —— ES Software 记账系统 CLI

          models [关键词]
              列出账号可用的 OpenAI model id。定 model 前先跑这个，
              不要凭记忆写 id（ADR-019）。

          prompt
              打印当前生效的抽取 prompt（已注入真实类目列表）。
              用来确认 {{CATEGORIES}} 之类的占位符渲染对不对。

          extract <文件路径> [--note "备注"] [--model <id>]
              用配置的 model 抽取单个票据，打印结果。不写库。
              走哪条路（文本/vision）会一并报告。

          bakeoff --files <f1,f2,...> [--models <m1,m2,...>] [--note "备注"]
              同一批票据横向比对多个 model。默认比对配置里的 model。
              换 model 或改 prompt 后跑这个，看结果有没有变差 ——
              没有这一步，调 prompt 就是闭眼开车。

          export [--fy 2025-26] [--out exports]
              导出交给报税师的 Excel。**这是系统真正的交付物。**
              不给 --fy 就列出有哪些财年可导。

          import-legacy --file <记账本.docx> [--commit]
              导入旧的 Word 记账本。默认只解析不写库 —— 源数据很脏，
              先看解析成什么样再决定。

        配置：appsettings.json（链接自 TaxHelper.Api）+ dotnet user-secrets
        """);
    return 1;
}

namespace TaxHelper.Tools
{
    /// <summary>命令共用的组装逻辑。</summary>
    internal static class Shared
    {
        internal static OpenAiOptions LoadOpenAiOptions(IConfiguration config)
        {
            var o = new OpenAiOptions();
            config.GetSection(OpenAiOptions.SectionName).Bind(o);
            o.ApiKey = config["OpenAI:ApiKey"] ?? string.Empty;

            if (string.IsNullOrWhiteSpace(o.ApiKey))
            {
                throw new InvalidOperationException(
                    "未配置 OpenAI:ApiKey。运行：\n"
                    + "  dotnet user-secrets set \"OpenAI:ApiKey\" \"<key>\" "
                    + "--project src\\TaxHelper.Api");
            }

            return o;
        }

        internal static AppDbContext OpenDb(IConfiguration config)
        {
            var cs = config.GetConnectionString("Default")
                ?? throw new InvalidOperationException(
                    "未配置 ConnectionStrings:Default。见 README 的首次配置。");

            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(cs)
                .UseSnakeCaseNamingConvention()
                .Options;

            return new AppDbContext(options);
        }

        /// <summary>
        /// 取数据库里 active 的 prompt，注入真实类目 —— <b>与生产完全同一份</b>。
        /// <para>
        /// 这一点很重要：如果 CLI 用一份自己写的 prompt 去测，测出来的结论
        /// 对生产没有参考价值。bakeoff 的全部意义在于测的是真实那一份。
        /// </para>
        /// </summary>
        internal static async Task<string> RenderProductionPromptAsync(
            AppDbContext db, IConfiguration config, string? note)
        {
            var template = await db.PromptTemplates
                .Where(p => p.Key == "extraction" && p.IsActive)
                .Select(p => p.Body)
                .FirstOrDefaultAsync()
                ?? throw new InvalidOperationException(
                    "数据库里没有生效的 extraction prompt。先启动一次 API 完成播种。");

            var categories = await db.Categories
                .Where(c => c.IsActive)
                .OrderBy(c => c.SortOrder)
                .ToListAsync();

            var profile = BuildCompanyProfile(config);

            return PromptRenderer.Render(
                template, categories, profile, DateOnly.FromDateTime(DateTime.Now), note);
        }

        internal static string BuildCompanyProfile(IConfiguration config)
        {
            var c = config.GetSection("Company");
            var gst = c.GetValue<bool>("GstRegistered") ? "已注册 GST" : "未注册 GST";
            return $"{c["LegalName"]} —— 澳洲公司，业务是 {c["Industry"]}，{gst}，"
                 + $"记账币种 {c["Currency"]}，财年 7月1日–6月30日。";
        }

        internal static async Task<PreparedInput> PrepareFileAsync(
            OpenAiOptions options, string path)
        {
            if (!File.Exists(path))
            {
                throw new FileNotFoundException($"文件不存在：{path}", path);
            }

            var preparer = new DocumentPreparer(options);
            await using var fs = File.OpenRead(path);
            return await preparer.PrepareAsync(fs, GuessMime(path));
        }

        internal static string GuessMime(string path) =>
            Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".pdf" => "application/pdf",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".png" => "image/png",
                ".webp" => "image/webp",
                ".heic" => "image/heic",
                ".txt" => "text/plain",
                _ => "application/octet-stream",
            };

        internal static IExtractionService NewService(OpenAiOptions options) =>
            new OpenAiExtractionService(options, NullLogger<OpenAiExtractionService>.Instance);

        internal static string? Flag(string[] args, string name)
        {
            var i = Array.FindIndex(args, a =>
                string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
    }
}
