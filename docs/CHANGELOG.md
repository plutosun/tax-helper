# 变更记录

按实施阶段记录。每个 Step 完成时追加。

## Step 0 — 仓库与地基 · 2026-08-20

**代码**
- 解决方案骨架：9 个项目（`Domain` / `Data` / `Storage` / `Validation` / `Ai` / `Export` / `Api` / `Tools` / `Tests.Unit`），依赖方向单向指向 `Domain`
- `Directory.Build.props`：统一 `net10.0`、nullable 警告升级为错误、`InvariantGlobalization`
- `Directory.Packages.props`：中央包版本管理（ADR-014）
- `docker-compose.yml`：`postgres:17`，宿主端口 5433，`locale=C`
- `.gitignore`：密钥、`store/`、`_inbox/`、`_processed/` 优先排除
- `dotnet user-secrets` 就位（`UserSecretsId = taxhelper-api`）
- `Program.cs`：`/health` 端点 + 启动时配置缺口告警（缺配置只警告不中断，Step 0/1 阶段不应因未接 OpenAI 而起不来）

**实施期间产生的决定**（原计划外）
- ADR-013 图片处理改用 SkiaSharp，弃 SixLabors.ImageSharp（授权 + 零新增依赖 + 实测数据）
- ADR-014 采用中央包版本管理
- ADR-015 `Microsoft.AspNetCore.OpenApi` 提到 10.0.11，消除 NU1903 高危漏洞警告

**实施期间的纠错**
- NuGet 包 id 是 `PdfPig`（0.1.15），不是计划里写的 `UglyToad.PdfPig`（后者无稳定版本）

**文档**
- `docs/README.md`（索引 + 防腐烂机制）
- `docs/00-scope.md`
- `docs/04-adr.md`（ADR-001 … ADR-015）
- `docs/06-known-gaps.md`

## Step 1 — 领域模型 + 迁移 + Seed · 2026-08-20

**代码**
- 9 个实体 + 7 个枚举，全部带业务语义注释并交叉引用 ADR / BR 编号
- `AustralianFinancialYear`：财年推导（7/1–6/30），纯整数运算不碰 culture（BR-05）
- `AppDbContext`：枚举以字符串存库、snake_case 命名、`jsonb` 存 AI 原始返回、
  索引覆盖报表主路径与 BR-09 重复探测
- `AppDbContext.SaveChanges` 统一回填 `Entry.FinancialYear`，消除调用方漏设的可能
- 三条 check 约束下沉到存储层（ADR-018），已实测拒绝违规插入
- `prompt_templates` 部分唯一索引：同一 Key 只能有一条 `is_active`
- `DatabaseSeeder`：运行时幂等播种（不用 `HasData`，理由见 01-domain-model.md §11）
  —— 18 类目 / 6 排除原因 / 1 版抽取 prompt
- `Program.cs`：DbContext 注册、播种、`/health` 加数据库连通性与 seed 计数

**实施期间产生的决定**（原计划外）
- ADR-016 表名列名 snake_case（`EFCore.NamingConventions`）
- ADR-017 显式钉住 EF Core 核心程序集 10.0.11，消除 MSB3277 版本冲突
- ADR-018 关键不变式下沉到数据库 check 约束

**验收结果**
- `dotnet build` 0 warning 0 error
- migration `InitialSchema` 应用成功，10 张表 + snake_case 命名生效
- `/health` 返回 `status: ok`，`categories: 18`，`pendingMigrations: 0`
- check 约束实测：Exclude 无原因被拒、商用比例 150 被拒、合法插入通过

**文档**
- `docs/01-domain-model.md`（完整落地）
- `docs/04-adr.md` 追加 ADR-016 … ADR-018（共 18 条）

## Step 2 — 存储层 · 2026-08-20

**代码**
- `IFileStore` —— Azure 迁移唯一替换点。接口刻意不含"列目录/重命名/移动"
  （内容寻址下这些概念不存在，加进来会诱使调用方依赖本地文件系统语义）
- `ContentHasher` —— SHA-256 + `{sha[0..2]}/{sha}{ext}` 分片布局
- `LocalFileStore` —— 三个非显然的实现细节，理由见 05-extension-seams.md §1.5：
  - **原子写入**（先写 `.part` 再 rename）：防止进程被杀留下"文件名正确但内容不完整"
    的半份票据，那会被 `File.Exists` 误判为已存在而永久损坏
  - **不可 Seek 流先 spool**：内容寻址必须先算完哈希才知道位置，HTTP 上传体做不到单遍写
  - **路径穿越拒绝**：存储键会从数据库和 HTTP 参数进来，含 `../` 就能读到 store/ 之外

**测试**：11 个，全绿
- BR-08 去重：同内容不同文件名 → 同一 key，磁盘只一份
- 16 路并发写同一内容 → 恰好一个文件、无 `.part` 残留、长度正确
- 路径穿越三种形式全部拒绝
- 不可 Seek 流与可 Seek 流哈希一致
- 扩展名不同视为不同对象（有意代价，用测试固定住行为避免将来误判为 bug）

**构建配置**
- `tests/Directory.Build.props`：测试项目豁免 CA1707（xUnit 的
  `Method_Scenario_Expectation` 命名带下划线）和 CA1859

**模型选型**
- ADR-019：`OpenAI:Model = gpt-5.6-luna`。依据是真实票据实测（5 个候选模型
  在生产质量输入上全部 14/14），不是凭记忆推荐

**文档**
- `docs/05-extension-seams.md`（完整落地，含税务判断层挂点与两条警告）
- `docs/04-adr.md` 追加 ADR-019（共 19 条）

## Step 3 — 数据校验器 · 2026-08-20

**代码**（`TaxHelper.Validation`，纯 C#、零 AI 依赖、零数据库依赖）
- `EntryValidator` —— BR-01/02/03/04/06/07/10
- `Abn` —— BR-03，ATO 公布的校验位算法
- `DuplicateProbe` —— BR-09 纯判定逻辑（候选集由调用方查库，保持项目零 DB 依赖）
- `ValidationIssue` / `ValidationSeverity` / `ValidationOptions`
- 只有 BR-07 是 Error 级。其余全是提示 —— 一张凭证不全的票据仍应能入账，
  被拒之门外的结果是付款记录彻底丢失，比带提示入账糟糕得多

**领域模型补充**
- 新增 `Entry.IsTaxInvoice`（`bool?`）。写 BR-04 时发现的缺口：抽取 schema 里
  本来就有 `is_tax_invoice`，但实体没有对应字段。
- 刻意可空：`null` = 手工录入不知道，`false` = 确认票面无此字样。**是不同的事实**，
  对前者报警是纯噪音。
- migration `AddEntryIsTaxInvoice` 已应用。

**修复**
- Step 0 批量重写 csproj 时丢掉了 `Validation → Domain` 的 ProjectReference，已补回。
- 注意 `Storage` 确实不需要引用 `Domain`（它只处理字节和哈希，零领域耦合）。
  这个性质让 Blob 替换更干净，是有意保留的。

**测试**：84 个，全绿
- `MixedGstReceipt_DoesNotTriggerWholeInvoiceCheck` 是 BR-01 的守门测试：
  牛奶(GST-free)+饼干+卫生纸，`Gross/11 = $2.73` 而实际 GST `$1.00`。
  规则若写回早期那个错版本，这个测试立刻红。
- `EvidenceWarning_DoesNotClaimDeductibility` 断言 BR-04 消息里**不出现**
  「不能抵扣」——把 ADR-005 的边界钉在测试里，不只写在文档里。
- 真实票据数据入测试：加油小票（$64.14/$5.83/ABN 48627185497）、
  mycar 换胎发票（1188+0+0+89=1277，票面无 ABN）、
  旧记账本的 `2025.09.17 Icare worker insurance`（无金额）。
- 财年测试逐日遍历整个 FY2026-27（365 天全部断言）。

**文档**
- `docs/02-business-rules.md`（完整落地，BR-01 … BR-10 含理由/实现/测试）

## Step 4 — OCR 管线 · 2026-08-20

**代码**（`TaxHelper.Ai`）
- `ExtractionSchema` —— strict json_schema，**锁死在代码**（ADR-007）。
  prompt 是"怎么问"可频繁调优，schema 是"答案长什么样"必须稳定
- `PromptRenderer` —— `{{CATEGORIES}}` / `{{COMPANY_PROFILE}}` / `{{TODAY}}` /
  `{{USER_NOTE}}` 运行时注入，加类目不需要改 prompt 文本（ADR-008）
  + `FindUnknownPlaceholders` 检出拼错的占位符（`{{CATEGORY}}` 少个 S 不会报错，
  只会让字面量进 prompt 然后归类质量莫名下降）
- `DocumentPreparer` —— 双路选择 + SkiaSharp 降采样 + PDFium 光栅化兜底
- `OpenAiExtractionService` —— 单次调用（ADR-004），失败返回而不抛异常
  （后台队列里一张票失败不该让整批停下）

**CLI**（`TaxHelper.Tools`，可执行名 `tax-helper`）
- `models` / `prompt` / `extract` / `bakeoff`
- 全部从**数据库取 active 的 prompt** 并注入真实类目 —— 测的是生产那一份，
  否则结论对生产没有参考价值
- `appsettings.json` 是**链接** Api 的那一份而非复制：配置只有一个真相源

**两个由单测抓出的健壮性 bug**（都会让后台队列因一份坏文件整批停下）
- `SKBitmap.Decode` 对无法识别的字节**抛 `ArgumentNullException`**（Skia 内部
  找不到 codec），不是返回 null —— 只判 null 完全不够，必须 try/catch。
  HEIC 在缺 codec 的平台就会走到这里
- `PDFtoImage` 对损坏/加密 PDF 抛 `PdfInvalidFormatException`，未捕获
- 修法：两处都兜住；既抽不出文字又栅格化不了时标记 `IsUnreadable`，
  **直接返回失败不调模型** —— 没内容可看，调用只是浪费 token 换回"我读不出来"

**端到端验证**（真实票据，计划验收点 1–3 全部达成）

| 票据 | 路径 | 结果 |
|---|---|---|
| `20260328-sandisk-amazon.pdf` | 文本 `UsedVision=false` | $227.82 / 硬件设备 / 4 行含 −9.85 折扣行，合计相符 |
| `加油/2024-07-01.jpg` | vision | **2024-07-01**（澳式日期未误读）/ $64.14 / GST $5.83 / ABN 校验通过 / 车辆 |
| `换车胎矫正20260619.jpg` | vision | **ABN 正确留空**（票面确无，无幻觉）/ $1,277.00 / GST $116.09 / 4 行合计 1277 |

三张的 `purpose` 都从 `--note` 正确落入。

**一个实证细节**：sandisk 那张票面 GST `$20.70` 而 `227.82÷11 = 20.71`，差 1 分。
原因是票面 GST 由逐行四舍五入后相加。**这正是 BR-01 需要 $0.02 容差的实证** ——
没有容差，每张多行发票都会误报。

**DI**：`IFileStore` / `DocumentPreparer` / `IExtractionService` / `EntryValidator` /
`DuplicateProbe` 注册完成。`IFileStore` 那一行是 Azure 迁移唯一要改的注册点。

**测试**：105 个（+21），全绿

**文档**
- `docs/03-ai-pipeline.md`（完整落地，含所有参数的实测依据）

## Step 4 补充 — 成本核算落地 · 2026-08-20

**单价填入**（取自 OpenAI 定价页，每百万 token USD）

| Model | Input | Cached Input | Output |
|---|---|---|---|
| gpt-5.6-luna | $0.20 | $0.02 | $1.20 |
| gpt-5.6-terra | $2.00 | $0.20 | $12.00 |
| gpt-5.4 | $2.50 | $0.25 | $15.00 |

**缓存命中单独计价**：`ModelPricing.CachedInputPerMillion`，并从
`Usage.InputTokenDetails.CachedTokenCount` 取实际命中数。prompt 有一大段
稳定前缀会被命中（实测约 1100/3255 token），按普通单价算会系统性高估成本。

**`bakeoff` 汇总改为按 model 分组**，给「每张」和「每 1000 张」两个刻度。
只给一个总数没有比较价值 —— 而 bakeoff 的全部意义在于横向比。

**实测结论**

| Model | 每张 | 每 1000 张 | 延迟 | 准确率 |
|---|---|---|---|---|
| **gpt-5.6-luna** | **$0.00132** | **$1.32** | 5800ms | 14/14 |
| gpt-5.4 | $0.00921 | $9.21 | 2446ms | 14/14 |
| gpt-5.6-terra | $0.01224 | $12.24 | 5276ms | 14/14 |

luna 比 terra 便宜 9.3 倍、比 5.4 便宜 7 倍，**准确率完全相同** —— 严格占优，
不是妥协。按每年几百张票，年成本约 $0.40。

低 Reasoning 档（3/5）在这个任务上不吃亏：需要的是 OCR 保真度，不是推理深度。

**已测量但决定不做的优化**（记录以免将来重算）：把 `{{TODAY}}` 和
`{{USER_NOTE}}` 移到 prompt 末尾可让缓存前缀从 ~1100 扩到 ~2700 token，
每张省约 $0.00027 —— 按 300 张/年是 **$0.08/年**。不值得，且会打乱
prompt 现在对人友好的结构。票据量涨到每年上万张再评估。

## Step 5 — 处理队列 + 商家记忆 · 2026-08-20

**新增项目 `TaxHelper.Pipeline`**（偏离原计划的结构决定）
理由：`DocumentPipeline` 要同时被 Api（上传/watcher）和 Tools（Step 9 历史扫描）调用，
而两者不能互相引用。放任一边都会导致复制，而复制必然漂移。

**代码**
- `IIngestQueue` / `ChannelIngestQueue` —— Azure 迁移第二个替换点。
  消息只带 `DocumentId` + `UserNote`，**不带文件内容** —— Storage Queue
  单条上限 64KB，一张手机照片 150KB 直接放进去就超了
- `DocumentIntake` —— 存文件 + 建 Document + 入队。三个入口共用一份，
  因为 BR-08 去重必须在所有入口一致
- `DocumentPipeline` —— 完整流程，含**幂等保护**（检查 DocumentId 是否已有
  关联 EntryDocument）。Storage Queue 是 at-least-once，本地 Channel 不会暴露
  这个问题，是那种"迁移当天才炸、症状是账本莫名多出重复条目"的坑
- `EntryMapper` —— 纯函数，Exclude 三层机制的第一二层在此落地
- `MerchantRuleMatcher` —— ABN 精确匹配优先于名称包含匹配；名称匹配选模式最长的
- `ProcessingWorker` —— 串行 BackgroundService，循环内 try/catch
  （一份崩掉不能让 worker 退出，否则后面全卡死而现象是"上传后什么都没发生"）
- API 端点：`POST /api/entries/quick`、`GET /api/entries`；`/health` 加队列深度

**验收通过：类目默认值分流（配置驱动，非 AI 判税法）**

| 票据 | 类目 | 类目默认 | 结果 |
|---|---|---|---|
| `罚款/fine.jpg` | 罚款 | Exclude | `Exclude` + 原因「罚款类」，自动 |
| `加油/2024-08-02.jpg` | 车辆 | AskMe | `Include` + `needs_info` |
| `其他/ext-screen.pdf` | 硬件设备 | Include | `Include` |

BR-08 去重实测：4 次上传 → 3 个条目。

---

### 实测抓出的三个问题

**1. BR-01 在停车罚单上误报（真实 bug，已修）**

Revenue NSW 罚单 $235.00 / GST $0 被告警「GST 应约为 $21.36」。
**罚款不构成 taxable supply，本来就没有 GST，模型返回 0 是对的。**

错在把 `IsGstFree == false` 当成「确认含 GST」的正面证据 —— 那只是模型没去
区分时的默认值。这和 ADR-009 里被推翻的原始规则是**同一类错误：默认假定应税**，
会命中所有罚款、政府规费和 GST-free 商品。

修法：全票 GST 为零时降级为 Info 并说明两种可能。信号保留，不当成问题 ——
一个天天误报的检查，用户很快学会无视它，于是它真正该报警时也被忽略了。

**2. 管线信任客户端声明的 MIME 类型（真实 bug，已修）**

一个 PDF 被声明成 `image/jpeg` → 走图片分支 → 解码失败 → 兜底"原样交给模型"
把 PDF 字节当 JPEG 发出去 → HTTP 400 + 一条失败条目。

新增 `ContentTypeSniffer`：从魔术字节判断真实类型（PDF/JPEG/PNG/GIF/WebP/
HEIC/zip）。**声明是提示，字节是真相。** 代价是读 16 个字节。
含 HEIC 识别 —— iPhone 默认存 HEIC 且视觉模型不接受，必须在发请求**之前**知道。

实测：同一个 PDF 现在 `mime_type = application/pdf`、`used_vision = false`，
走文本路成功。

**3. `Entry` 没有币种字段（真实税务错误，已修 → BR-11）**

真实票据 `20260512-ext-screen.pdf`（ARZOPA 显示器）票面是 **983.59 CNY**。
没有币种字段的话它会被记成 **983.59 澳元** —— 按汇率算是两倍多的虚增抵扣额，
**没有任何报错**，在汇总表里完全看不出来。

新增 `Entry.Currency`（默认 AUD）+ BR-11 告警。**系统不自动取汇率**：
汇率选取（交易日 / ATO 年度平均 / 银行结算）本身有税务含义，属会计师判断。
migration `AddEntryCurrency` 已应用。

---

**测试**：111 个（+4），全绿。BR-01 零 GST 与 BR-11 都用真实票据数据做回归。

**一个测试方式的坑**（不是代码问题）：用 curl 从 Windows shell 传中文表单字段会
被转成 GBK。判定方法是查 `octet_length/char_length` —— 正确的 UTF-8 中文是
3 字节/字，GBK 是 2。用显式 UTF-8 的客户端（或浏览器）没问题。

**文档**
- `02-business-rules.md`：BR-01 二次修正、BR-11 新增（BR-01…BR-11 共 11 条）
- `05-extension-seams.md` §2：`IIngestQueue` 迁移路径、幂等、无界队列与串行的理由

## 财年报表 · 2026-08-20（Step 10 的聚合层提前落地）

用户提出「应该有分财年生成 report」。审计结果：财年从 Step 1 起就是一等概念
（持久化 + `(FinancialYear, TaxTreatment)` 复合索引 + `SaveChanges` 统一回填），
但报表本身原计划在 Step 10。提前把**聚合层**做了，因为它暴露了三个缺口。

**代码**
- `FinancialYearReport`（在 `TaxHelper.Export`，不在 Api）
  —— 放这里的理由：Excel 导出的 `04-财年汇总`/`05-GST汇总` 与 API 的 JSON 汇总
  **必须用同一份聚合**。两处各写一遍迟早给出不同数字，而那种 bug 只会在报税季
  被会计师发现，那时候要靠翻原件判断哪个对。
- `GET /api/reports/financial-years` —— 财年列表，未归属桶排最前
- `GET /api/reports/financial-years/{fy}?confirmedOnly=` —— 单财年汇总

**审计暴露的三个缺口**

**1. 无日期条目会从财年报表里静默消失（已修）**

没有 `TxDate` 的条目 `FinancialYear` 是 null，不属于任何财年。这不是假设 ——
实测就有一笔 $983.59（识别失败的 ARZOPA 发票）。只按财年分组的话这笔钱人间蒸发，
正是 BR-05 警告的「汇总时表现为钱不见了」。
修法：显式 `(未归属财年)` 桶，且排在列表最前 —— 它是待处理的异常。

**2. `EntryStatus.Locked` 从来没被任何代码设置过（未修，待决策）**

grep 确认：它只在重复探测里被**读**，没有任何地方**写**。缺一个「锁定财年」操作。
需要先定清楚锁定的语义（阻止编辑在哪一层强制？能否解锁？）再实现。

**3. 只捕获一个日期（未修，记入已知缺口）**

现金收付制下 `TxDate` 够用；应计制下发票日期与付款日期可能落在不同财年，
现在表达不出来。会计基础的选择属 ADR-005 边界内（交会计师），
但**能不能表达**是数据模型问题。

**实测验证**（造了跨 FY2024-25 / 2025-26 / 2026-27 的数据 + 一条无日期的）
- 未归属桶抓住 $983.59，并标出 `CNY x1` 未换算
- 商用比例正确穿透：mycar 60% → 1160.91×0.6 = 696.55，GST 116.09×0.6 = 69.65
- BAS：1A 收取 $1,000.00 / 1B 可抵扣 $90.35 / 净额 $909.65
- 罚款 $235 进「已排除」带原因「罚款类」，不进可抵扣额
- **不变式在三个财年全部成立**：按类目之和 == 顶层合计（金额与 GST 各一条）

**测试**：120 个（+9），全绿。含不变式、未归属桶、商用比例穿透、两个口径差异、
外币单列、Locked 计入已确认口径。
