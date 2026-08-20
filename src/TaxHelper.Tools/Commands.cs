using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using TaxHelper.Ai;
using TaxHelper.Export;
using TaxHelper.Storage;

namespace TaxHelper.Tools;

/// <summary>
/// 列出账号可用的 model id。
/// <para>
/// 存在理由：model id 不该凭记忆写死（ADR-019）。发布节奏快、命名不规律，
/// 记错一个字符就是 404，而记成一个"看起来对但实际是别的档位"的 id 更糟。
/// </para>
/// </summary>
internal static class ModelsCommand
{
    internal static async Task<int> RunAsync(IConfiguration config, string[] args)
    {
        var options = Shared.LoadOpenAiOptions(config);
        var filter = args.FirstOrDefault();

        using var http = new HttpClient();
        http.DefaultRequestHeaders.Authorization =
            new("Bearer", options.ApiKey);

        using var resp = await http.GetAsync(new Uri("https://api.openai.com/v1/models"));
        var body = await resp.Content.ReadAsStringAsync();

        if (!resp.IsSuccessStatusCode)
        {
            Console.Error.WriteLine($"请求失败 HTTP {(int)resp.StatusCode}：{body}");
            return 1;
        }

        using var doc = JsonDocument.Parse(body);
        var models = doc.RootElement.GetProperty("data").EnumerateArray()
            .Select(m => (
                Id: m.GetProperty("id").GetString() ?? "",
                Created: m.TryGetProperty("created", out var c) ? c.GetInt64() : 0))
            .Where(m => filter is null
                || m.Id.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(m => m.Created)
            .ToList();

        Console.WriteLine($"共 {models.Count} 个"
            + (filter is null ? "" : $"（关键词 '{filter}'）")
            + $"，当前配置为：{(string.IsNullOrWhiteSpace(options.Model) ? "(未设置)" : options.Model)}\n");

        foreach (var (id, created) in models)
        {
            var date = created > 0
                ? DateTimeOffset.FromUnixTimeSeconds(created)
                    .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : "?";
            var mark = id == options.Model ? " ← 当前配置" : "";
            Console.WriteLine($"  {date}  {id}{mark}");
        }

        return 0;
    }
}

/// <summary>打印当前生效的 prompt（已注入真实类目）。</summary>
internal static class PromptCommand
{
    internal static async Task<int> RunAsync(IConfiguration config, string[] args)
    {
        await using var db = Shared.OpenDb(config);
        var note = Shared.Flag(args, "--note");
        var rendered = await Shared.RenderProductionPromptAsync(db, config, note);

        var unknown = PromptRenderer.FindUnknownPlaceholders(rendered);
        if (unknown.Count > 0)
        {
            Console.Error.WriteLine(
                $"⚠ 发现无法识别的占位符：{string.Join(", ", unknown)}");
            Console.Error.WriteLine(
                $"  支持的是：{string.Join(", ", PromptRenderer.SupportedPlaceholders)}");
            Console.Error.WriteLine(
                "  未识别的占位符会原样进 prompt，模型收到一个字面量，归类质量会莫名下降。\n");
        }

        Console.WriteLine(rendered);
        Console.Error.WriteLine($"\n--- 共 {rendered.Length} 字符 ---");
        return 0;
    }
}

/// <summary>抽取单个票据并打印结果。不写库，用于快速验证。</summary>
internal static class ExtractCommand
{
    internal static async Task<int> RunAsync(IConfiguration config, string[] args)
    {
        var path = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
        if (path is null)
        {
            Console.Error.WriteLine("用法：tax-helper extract <文件路径> [--note \"备注\"] [--model <id>]");
            return 1;
        }

        var options = Shared.LoadOpenAiOptions(config);
        var note = Shared.Flag(args, "--note");
        var model = Shared.Flag(args, "--model");

        await using var db = Shared.OpenDb(config);
        var prompt = await Shared.RenderProductionPromptAsync(db, config, note);
        var input = await Shared.PrepareFileAsync(options, path);

        Console.WriteLine($"文件      {Path.GetFileName(path)}");
        Console.WriteLine($"路径选择  {(input.UsedVision ? "vision（图片）" : "文本（PdfPig 直抽）")}"
            + (input.Note is null ? "" : $" —— {input.Note}"));
        if (input.Text is not null)
        {
            Console.WriteLine($"文本长度  {input.Text.Length} 字符");
        }

        if (input.ImageJpeg is not null)
        {
            Console.WriteLine($"图片大小  {input.ImageJpeg.Length / 1024} KB"
                + $"（长边上限 {options.MaxImageEdgePx}px, JPEG q{options.JpegQuality}）");
        }

        Console.WriteLine();

        var outcome = await Shared.NewService(options).ExtractAsync(input, prompt, model);
        Printer.PrintOutcome(outcome);
        return outcome.Succeeded ? 0 : 1;
    }
}

/// <summary>
/// 多 model 横向比对。
/// <para>
/// <b>这个命令是 prompt 与 model 变更的安全网。</b>改完 prompt 或换了 model 之后跑一遍，
/// 拿真实票据看结果有没有变差。没有这一步，调 prompt 就是闭眼开车 ——
/// 你不知道改动是变好还是变差。
/// </para>
/// </summary>
internal static class BakeoffCommand
{
    internal static async Task<int> RunAsync(IConfiguration config, string[] args)
    {
        var options = Shared.LoadOpenAiOptions(config);

        var files = (Shared.Flag(args, "--files") ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (files.Length == 0)
        {
            Console.Error.WriteLine(
                "用法：tax-helper bakeoff --files <f1,f2,...> [--models <m1,m2,...>] [--note \"备注\"]");
            return 1;
        }

        var models = (Shared.Flag(args, "--models") ?? options.Model)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        await using var db = Shared.OpenDb(config);
        var prompt = await Shared.RenderProductionPromptAsync(db, config, Shared.Flag(args, "--note"));

        Console.WriteLine($"prompt {prompt.Length} 字符（数据库 active 版本 + 真实类目注入，与生产同一份）");
        Console.WriteLine($"model  {string.Join(", ", models)}");
        Console.WriteLine($"票据   {files.Length} 个\n");

        var service = Shared.NewService(options);
        var byModel = models.ToDictionary(
            m => m, _ => (Cost: 0m, Ms: 0L, Ok: 0, Fail: 0), StringComparer.Ordinal);

        foreach (var file in files)
        {
            var input = await Shared.PrepareFileAsync(options, file);
            Console.WriteLine(new string('=', 100));
            Console.WriteLine($"{Path.GetFileName(file)}   "
                + $"[{(input.UsedVision ? "vision" : "文本")}]"
                + (input.ImageJpeg is not null ? $" {input.ImageJpeg.Length / 1024}KB" : "")
                + (input.Text is not null ? $" {input.Text.Length} 字符" : ""));
            Console.WriteLine(new string('=', 100));
            Printer.PrintHeader();

            foreach (var model in models)
            {
                var o = await service.ExtractAsync(input, prompt, model);
                Printer.PrintRow(model, o);

                var acc = byModel[model];
                byModel[model] = (acc.Cost + (o.CostUsd ?? 0m), acc.Ms + o.LatencyMs,
                    acc.Ok + (o.Succeeded ? 1 : 0), acc.Fail + (o.Succeeded ? 0 : 1));
            }

            Console.WriteLine();
        }

        PrintSummary(byModel, files.Length);
        return 0;
    }

    /// <summary>
    /// 按 model 汇总。bakeoff 的意义在于横向比 —— 只给一个总数没有比较价值。
    /// <para>
    /// 「每张」和「每 1000 张」两个刻度都给：前者用来判断单次调用贵不贵，
    /// 后者用来判断年度支出量级（几百张票的规模下，成本往往根本不是变量，
    /// 而看到这个数字才能确认这一点，而不是靠猜）。
    /// </para>
    /// </summary>
    private static void PrintSummary(
        Dictionary<string, (decimal Cost, long Ms, int Ok, int Fail)> byModel, int fileCount)
    {
        Console.WriteLine(new string('=', 112));
        Console.WriteLine($"{"model",-18} {"成功/失败",-11} {"总成本",10} {"每张",11} "
            + $"{"每1000张",12} {"平均延迟",10}");
        Console.WriteLine(new string('-', 112));

        foreach (var (model, a) in byModel.OrderBy(kv => kv.Value.Cost))
        {
            var per = fileCount > 0 ? a.Cost / fileCount : 0m;
            Console.WriteLine($"{model,-18} {$"{a.Ok}/{a.Fail}",-11} "
                + $"{(a.Cost > 0m ? $"${a.Cost:F5}" : "—"),10} "
                + $"{(per > 0m ? $"${per:F5}" : "—"),11} "
                + $"{(per > 0m ? $"${per * 1000:F2}" : "—"),12} "
                + $"{(fileCount > 0 ? a.Ms / fileCount : 0),8}ms");
        }

        if (byModel.Values.All(a => a.Cost == 0m))
        {
            Console.WriteLine();
            Console.WriteLine("成本未知 —— appsettings 的 OpenAI:Pricing 里没有这些 model 的单价。"
                + "不猜一个数，因为错的成本数字会被当真。");
        }
    }
}

internal static class Printer
{
    internal static void PrintHeader()
    {
        Console.WriteLine($"{"model",-18} {"日期",-11} {"总额",10} {"GST",9} "
            + $"{"行",3} {"类目",-12} {"置信",5} {"ms",6} {"in/out",-11} {"成本",9}");
        Console.WriteLine(new string('-', 112));
    }

    internal static void PrintRow(string model, ExtractionOutcome o)
    {
        if (!o.Succeeded)
        {
            Console.WriteLine($"{model,-18} 失败: {Trim(o.Error, 70)}");
            return;
        }

        var p = o.Payload!;
        Console.WriteLine(
            $"{model,-18} {p.TxDate ?? "—",-11} {Money(p.GrossAmount),10} {Money(p.GstAmount),9} "
            + $"{p.LineItems.Count,3} {Trim(p.CategoryName, 12),-12} {p.Confidence,5:0.00} "
            + $"{o.LatencyMs,6} {o.InputTokens}/{o.OutputTokens,-6} "
            + $"{(o.CostUsd is { } c ? $"${c:F5}" : "—"),9}");

        // 模型自己提出的疑问要显示出来 —— 这是它在说"我不确定"，
        // 比一个默默填错的值有价值得多。
        foreach (var q in p.QuestionsForUser)
        {
            Console.WriteLine($"{"",20}? {q}");
        }
    }

    internal static void PrintOutcome(ExtractionOutcome o)
    {
        if (!o.Succeeded)
        {
            Console.Error.WriteLine($"抽取失败：{o.Error}");
            return;
        }

        var p = o.Payload!;
        Console.WriteLine($"商家      {p.Merchant ?? "—"}");
        Console.WriteLine($"ABN       {p.MerchantAbn ?? "—（票面无，未填是对的）"}");
        Console.WriteLine($"日期      {p.TxDate ?? "—"}");
        Console.WriteLine($"含税总额  {Money(p.GrossAmount)} {p.Currency}");
        Console.WriteLine($"GST       {Money(p.GstAmount)}");
        Console.WriteLine($"tax invoice  {p.IsTaxInvoice}");
        Console.WriteLine($"类目      {p.CategoryName}");
        Console.WriteLine($"用途      {p.Purpose ?? "—（票面查不到，需你补）"}");
        Console.WriteLine($"置信度    {p.Confidence:0.00}");
        Console.WriteLine($"文档类型  {p.DocKind}");

        if (p.LineItems.Count > 0)
        {
            Console.WriteLine($"\n明细 {p.LineItems.Count} 行：");
            foreach (var l in p.LineItems)
            {
                Console.WriteLine($"  {Money(l.LineTotal),10}  GST {Money(l.GstAmount),8}"
                    + $"  {(l.IsGstFree ? "GST-free" : "taxable "),-9} {Trim(l.Description, 50)}");
            }

            var sum = p.LineItems.Sum(l => l.LineTotal ?? 0m);
            Console.WriteLine($"  {"合计",-10} {Money(sum)}"
                + (Math.Abs(sum - (p.GrossAmount ?? 0m)) > 0.02m ? "   ⚠ 与总额不符（BR-02）" : ""));
        }

        if (p.QuestionsForUser.Count > 0)
        {
            Console.WriteLine("\n模型提出的疑问：");
            foreach (var q in p.QuestionsForUser)
            {
                Console.WriteLine($"  ? {q}");
            }
        }

        Console.WriteLine($"\nmodel={o.Model}  {o.LatencyMs}ms  "
            + $"token in/out={o.InputTokens}/{o.OutputTokens}  "
            + $"vision={o.UsedVision}  "
            + $"cost={(o.CostUsd is { } c ? $"${c:F4}" : "未知（单价表未配置）")}");
    }

    private static string Money(decimal? v) =>
        v is null ? "—" : v.Value.ToString("N2", CultureInfo.InvariantCulture);

    private static string Trim(string? s, int max) =>
        s is null ? "" : s.Length <= max ? s : s[..(max - 1)] + "…";
}


/// <summary>
/// 导出交给报税师的 Excel。<b>这是系统真正的交付物。</b>
/// </summary>
internal static class ExportCommand
{
    internal static async Task<int> RunAsync(IConfiguration config, string[] args)
    {
        await using var db = Shared.OpenDb(config);
        var report = new FinancialYearReport(db);

        var fy = Shared.Flag(args, "--fy");
        var outDir = Shared.Flag(args, "--out") ?? "exports";

        if (fy is null)
        {
            // 不给财年就列出有哪些，而不是报错 —— 用户往往不记得标签怎么写
            Console.WriteLine("可导出的财年：");
            Console.WriteLine();
            foreach (var b in await report.ListYearsAsync())
            {
                var mark = b.IsUnassigned ? "   <-- 缺日期，需先补" : "";
                Console.WriteLine($"  {b.FinancialYear,-16} 条目 {b.EntryCount,3}"
                    + $"  待确认 {b.PendingCount,3}  含税合计 {b.GrossSum,12:N2}{mark}");
            }

            Console.WriteLine();
            Console.WriteLine("用法：tax-helper export --fy 2025-26 [--out exports]");
            return 1;
        }

        Directory.CreateDirectory(outDir);

        var workbook = new LedgerWorkbook(db, report);
        using var wb = await workbook.BuildAsync(fy);

        var safe = new string([.. fy.Where(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-')]);
        var path = Path.Combine(outDir,
            $"ES-Software-记账-{(safe.Length > 0 ? safe : "未归属")}.xlsx");
        wb.SaveAs(path);

        var summary = await report.SummariseAsync(fy);
        Console.WriteLine($"已导出 {Path.GetFullPath(path)}");
        Console.WriteLine($"  财年 {fy}   已确认 {summary.EntryCount} 条");
        Console.WriteLine($"  支出可抵扣额 {summary.ExpenseDeductible:N2}"
            + $"   收入不含税 {summary.IncomeNet:N2}");
        Console.WriteLine($"  GST  1A {summary.GstCollected:N2}"
            + $"  1B {summary.GstCreditable:N2}  净额 {summary.GstNet:N2}");
        Console.WriteLine($"  已排除 {summary.ExcludedCount} 条  {summary.ExcludedGross:N2}");

        if (summary.ForeignCurrency.Count > 0)
        {
            Console.WriteLine("  ⚠ 外币未换算：" + string.Join("；",
                summary.ForeignCurrency.Select(f => $"{f.Currency} x{f.EntryCount} {f.GrossAmount:N2}")));
        }

        return 0;
    }
}


/// <summary>
/// 导入旧的 <c>记账本.docx</c>。
/// <para>
/// 默认 <b>dry-run</b>：先看解析成什么样，再决定要不要真写库。
/// 源数据脏到需要这一步 —— 直接写库然后发现解析错了，清理成本比多跑一次高得多。
/// </para>
/// </summary>
internal static class ImportLegacyCommand
{
    internal static async Task<int> RunAsync(IConfiguration config, string[] args)
    {
        var path = Shared.Flag(args, "--file");
        if (path is null)
        {
            Console.Error.WriteLine(
                "用法：tax-helper import-legacy --file <记账本.docx> [--commit]");
            Console.Error.WriteLine("      默认只解析不写库；加 --commit 才真正导入。");
            return 1;
        }

        var commit = args.Contains("--commit", StringComparer.OrdinalIgnoreCase);

        await using var db = Shared.OpenDb(config);
        var store = new LocalFileStore(config["Storage:RootPath"] ?? "store");
        var importer = new LegacyDocxImporter(db, store);

        LegacyDocxImporter.ImportSummary summary;
        try
        {
            summary = await importer.ImportAsync(path, dryRun: !commit);
        }
        catch (IOException ex)
        {
            // 真实踩过：Word 开着的时候文件被独占，会留下 ~$ 锁文件
            Console.Error.WriteLine($"读不到文件：{ex.Message}");
            Console.Error.WriteLine("如果 Word 正开着这个文件，先关掉再试。");
            return 1;
        }

        Console.WriteLine($"{summary.SourceFile}   {(commit ? "已导入" : "试运行（未写库）")}");
        Console.WriteLine();
        Console.WriteLine($"{"日期",-12} {"金额",10}  描述");
        Console.WriteLine(new string('-', 78));

        foreach (var r in summary.Rows)
        {
            var date = r.Date?.ToString("yyyy-MM-dd") ?? "⚠ 无日期   ";
            var amount = r.Amount?.ToString("N2") ?? "⚠ 无金额";
            var desc = string.IsNullOrWhiteSpace(r.Description) ? "⚠ 无描述" : r.Description;
            Console.WriteLine($"{date,-12} {amount,10}  {desc}");
        }

        Console.WriteLine(new string('-', 78));
        Console.WriteLine($"{"合计",-12} {summary.TotalAmount,10:N2}");
        Console.WriteLine();
        Console.WriteLine($"行数 {summary.RowsFound}"
            + $"（缺日期 {summary.RowsWithoutDate}"
            + $" / 缺金额 {summary.RowsWithoutAmount}"
            + $" / 缺描述 {summary.RowsWithoutDescription}）");
        Console.WriteLine($"内嵌图 {summary.ImagesFound} 张"
            + (commit ? $"，已提取 {summary.ImagesImported} 张" : "（试运行不提取）"));
        Console.WriteLine();
        Console.WriteLine("注意：旧记账本没有「商业用途」列，导入的每一条都缺这个字段。");
        Console.WriteLine("      它是报税师会问的第一个问题，票面上也查不到 —— 只能你自己补。");

        if (!commit)
        {
            Console.WriteLine();
            Console.WriteLine("以上是试运行。确认无误后加 --commit 真正导入。");
        }

        return 0;
    }
}
