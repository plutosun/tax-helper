# 决定记录 (ADR)

> **这份文档的用途**：防止半年后重走已经走过的路。
>
> 每条记录都包含**被否决的方案和否决理由**。如果将来有人（包括作者自己或 AI 助手）提议某个方案，先在这里搜一遍——很可能已经讨论过了。
>
> 状态含义：`采纳` = 当前有效 / `已否决` = 考虑过并拒绝 / `已推翻` = 曾采纳后被后续 ADR 取代（保留记录，不删除）

---

## ADR-001 · 后端用 .NET 10，不用 .NET 11

**状态**：采纳 · 2026-08-20 · 对应计划 D1

**背景**：需要选运行时版本。作者主技能栈是 C#/.NET（日常做 SmartConnect.WebApp），机器上已装 SDK 10.0.302。

**决定**：`net10.0`，全解决方案统一在 `Directory.Build.props` 声明。

**理由**：.NET 10 是 LTS，支持到 2028-11。这是一个要跨多个财年使用的记账系统，运行时的支持周期必须长于业务生命周期。

**被否决：.NET 11**
- 2026-08 时仍是 preview，GA 要到 2026-11。
- 更关键的是它是 **STS**（Standard Term Support），只支持 18 个月。押一个 STS 版本，意味着不到两年就要被迫升级，而升级窗口可能正好撞上报税季。

**被否决：Python FastAPI**
- OCR / 文档处理生态更丰富（pdfplumber、pillow）。
- 但脱离作者的 .NET 技能栈，未来 Azure 部署要另学一套，长期维护成本更高。这个系统的重活在 prompt 和 schema 设计上，不在语言上。

**被否决：Node + Next.js 全栈**
- 单语言前后端。
- 但 PDF/图片处理库不如 .NET/Python，企业级数据层不如 EF Core。

---

## ADR-002 · 数据库用 PostgreSQL 17 (Docker)

**状态**：采纳 · 2026-08-20 · 对应计划 D2

**决定**：本地 `postgres:17` 容器 + EF Core 10 + Npgsql。端口默认 **5433**（避开本机可能已占用 5432 的 Postgres 实例）。

**理由**：
- `jsonb` 列型直接存 AI 原始返回（`ExtractionResult.RawJson`），无需序列化成字符串再解析。这对「换 prompt 后离线对比新旧抽取结果」这个功能是刚需。
- 可平滑迁 Azure Database for PostgreSQL Flexible Server。
- `POSTGRES_INITDB_ARGS: --encoding=UTF8 --locale=C` —— 固定排序/大小写行为，避免本地与 Azure 之间的行为漂移。

**被否决：SQLite**
- 单文件、零安装、备份就是拷一个文件，本地开发最省事。
- 但 `decimal` 精度处理是隐患：SQLite 无原生 decimal 类型，EF Core 映射到 `TEXT` 或 `REAL`。**这是一个金额系统**，GST 计算的舍入误差不能来自存储层。
- 无 `jsonb`，AI 原始返回只能存字符串，查询和对比都退化。

**被否决：SQL Server (Docker)**
- 与 Azure SQL 完全同源，迁移零方言差异，且更贴合作者的 SQL Server 技能。
- 但本地要常驻一个吃内存的容器；且没有 `jsonb` 的等价体验（`NVARCHAR(MAX)` + `JSON_VALUE` 不如原生 jsonb）。

---

## ADR-003 · 前端 React 19 + Vite + TypeScript

**状态**：采纳 · 2026-08-20 · 对应计划 D3

**决定**：React + Vite + TS，配 TanStack Table v8、react-dropzone、`vite-plugin-pwa`。

**理由**：主入口是「手机拍照上传 + 一句话」，其次是「表格内联编辑确认」。这两个交互 React 生态最成熟。PWA 让上传页可以装到手机桌面当 App 用。

**被否决：Blazor Server**
- 全 C# 单项目，`dotnet run` 就完事，无 npm 构建链。
- 但手机上传大图时走 SignalR 体验一般，弱网/离线不友好。这恰好是主入口的场景。

**被否决：Blazor WASM + PWA**
- 全 C# 且可装手机桌面。
- 但首屏下载体积大，调试体验不如 React。

---

## ADR-004 · OpenAI 单次调用，而非两阶段（抽取 + 判定）

**状态**：采纳 · 2026-08-20 · 对应计划 D4

**背景**：早期设计是两阶段——Stage 1 用便宜模型只抽事实（任务是照抄），Stage 2 用强模型做税法判定（任务是推理）。分开的理由是：混在一个 prompt 里会让两件事互相污染（比如模型看到"公司"字样就抬高金额置信度）。

**决定**：**单次调用**，同时完成抽取和归类。

**理由**：ADR-005 砍掉税法判断后，剩下的「抽取」和「归类」都是照票面办事的低风险任务。分两次调用要花两次 token 却不再解决任何问题——推理类的重活已经不存在了。

**注意**：如果将来加回税务判断层（见 [05-extension-seams.md](05-extension-seams.md)），**两阶段的理由会重新成立**。届时应把判断作为独立的第二次调用，不要塞回抽取 prompt 里。原始的污染顾虑依然有效。

---

## ADR-005 · 不做税法判断层 —— 最重要的一条决定

**状态**：采纳 · 2026-08-20 · 对应计划 D5

**背景**：原始需求包含「提醒我某笔消费能否按 ATO 规则报税」。设计过程中做过完整方案：绿/黄/红三档判定、引用 `s8-1` / `s32-5` / `s26-5` 等条款、67c 固定费率法互斥硬拦、CGT main residence exemption 警告、以及一个「我买了一桶牛奶能报吗」的聊天问答页。

**决定**：**全部移出 v1**。系统只做 OCR + 归类 + 记录 + 隔离 + 汇总。

**理由**：AI 判税法只有两种结局——
1. 给出听起来确定的答案，而它可能是错的。用户据此报税，风险由用户承担。
2. 堆满免责声明，那用户还是得问会计师，功能等于没有。

改为**「人 + 会计师在环」**：AI 只做它真正可靠的事，风险判断留给有执业资格的人。这个分工比让 AI 假装懂税法诚实。

**代价（必须写下来）**：系统**不再拦截记账错误**。安全网从「AI 判定」换成：
- 用户在录入时自行标记 `TaxTreatment`
- 类目级默认值（`Category.DefaultTaxTreatment`）承担大部分重复决策
- 导出时的物理隔离，让会计师一眼看到「已排除」和「待确认」

**设计阶段的一次实质纠错**（留档，因为它说明了为什么 AI 不该判税法）：

方案早期版本断言「办公室的牛奶和饼干在 ATO 下基本报不了」，引用 `s32-5` 的 entertainment 否认条款。这个论断**是错的**，错在两处：

- 卫生纸、洗洁精、清洁用品**根本不是食品**，`s32-5` 完全不适用，商业场所下是干净的可抵扣经营开支。把它们和食品混为一谈是纯粹的错误。
- 办公室的牛奶/咖啡/茶/饼干/水果，按 **TR 97/17**（ATO 自己的裁定）属于 *sustenance*（果腹）而非 *entertainment*，`s32-5` 不触发；且 **`s41 FBTAA 1986`** 对营业场所提供并消耗的食品饮料给予 FBT 豁免。

真正的分界线是 **sustenance vs meal entertainment**，而非"食品 vs 非食品"。而且真正的陷阱是反直觉的：场所内有酒的团餐属 meal entertainment → `s32-5` 否认抵扣，`s32-20` 的例外要求"实际缴了 FBT"，但 `s41` 又把 FBT 豁免掉了 → **两头落空**。

**这次纠错正是 ADR-005 的最佳论据**：一个听起来引经据典、条款编号齐全的判定，可以是完全错的。把这种输出摆在用户面前当作"系统判定"，比不判定危险得多。

---

## ADR-006 · v1 不上 Azure Blob，但从第一天用 `IFileStore` + 内容寻址

**状态**：采纳 · 2026-08-20 · 对应计划 D6

**背景**：需求方希望文件上传到 Azure Blob 并由此触发识别。

**决定**：v1 用 `LocalFileStore`，但接口和命名规则完全按 Blob 的形状设计——文件名是内容的 **SHA-256**，不是原文件名。队列用 `System.Threading.Channels`。

**理由**：
1. 当前真正需要迭代的是 prompt 和归类规则——同一张油票可能要反复跑十几遍才调准。每次都走一趟公网上传是纯摩擦，没有任何当下收益。
2. 票据是税务凭证，需留存多年。本地文件夹 + OneDrive 备份已满足；Blob 解决的是多设备/多人协作，目前没有这个问题。
3. 上 Blob 要管 SAS token 或 Managed Identity、CORS、Event Grid 订阅。这些是真实工作量，但换不来任何当下功能。

**内容寻址是关键**：blob name 直接就是 SHA-256，迁移时**零改动**；顺带天然解决重复票据去重（同一张收据可能既截图又拍照存了两份）。

迁移路径见 [05-extension-seams.md](05-extension-seams.md)。

---

## ADR-007 · Prompt 可由 UI 编辑，JSON schema 锁死在代码

**状态**：采纳 · 2026-08-20 · 对应计划 D7

**决定**：
- `PromptTemplate.Body` 存数据库，UI 可编辑。**编辑 = 新增版本行，永不覆盖。**
- 输出的 JSON schema 定义在 `ExtractionSchema.cs`，**不可由 UI 编辑**。

**理由**：这是一条正确的切口——**行为开放，契约锁死**。
- schema 若可编辑，一个笔误就让反序列化炸掉，整条管线停摆；且历史数据结构会不一致，`ExtractionResult.RawJson` 的历史记录失去可比性。
- prompt 是"怎么问"，schema 是"答案长什么样"。前者需要频繁调优，后者应当稳定。

**版本永不覆盖的理由**：`ExtractionResult.PromptTemplateId` 指向具体版本。没有版本历史，就无法回答"这条账是哪版规则抽的"，也无法回滚，更无法做「试跑 diff」。

---

## ADR-008 · 类目改动不需要修改 prompt

**状态**：采纳 · 2026-08-20 · 对应计划 D8

**决定**：prompt 里写 `{{CATEGORIES}}` 占位符，运行时由 `PromptRenderer` 从 `Category` 表渲染注入。

**理由**：需求方明确要求类目「添加或者调整删除可维护就好」。如果加一个类目还要手工去 prompt 文本里补一行，"可维护"就不成立——两处不同步是必然的。

**推论**：`Category.Description` 是真正起作用的字段，它就是**教模型何时选这个类目的依据**。UI 上必须把它做成显眼的必填项，而不是可选备注。

**推论 2**：模型返回的 `category_name` 必须在服务端校验命中现有 `Category`；不命中则落 `PendingReview` + `NeedsInfo`。**不允许模型凭空造类目**，否则类目表会被污染成一堆同义词。

---

## ADR-009 · 混合 GST 必须逐行处理，禁止用 `Gross / 11` 反推整票

**状态**：采纳 · 2026-08-20 · 对应计划 D9 · 实现见 BR-01

**背景**：澳洲 GST 是 10%，含税价除以 11 得 GST 额。方案早期版本因此写了一条校验规则：「GST ≠ Gross/11 且偏差 >$0.02 → 告警」。

**这条规则是错的**，会在**每一张超市收据上误报**：

- 澳洲**基本食品 GST-free**：牛奶、水果、面包、肉类。
- 但**饼干含 GST** —— confectionery / biscuit goods 被明确排除在 GST-free 之外。
- 卫生纸、洗洁精等日用品含 GST（不是食品）。

所以一张 Woolworths 收据是 **GST-free 与 taxable 混合**的，整票反推数学上就不成立。

**决定**：
- GST **逐行**从 `LineItem.GstAmount` 取。
- 整票 `Gross / 11` 校验**只在全部明细均为 taxable 时**才执行。

**连带影响**：`LineItem` 表从"nice to have"升级为**核心表**。没有行级数据，混合 GST 收据就无法正确处理。

---

## ADR-010 · `PaidBy` 字段在 v1 就必须存在

**状态**：采纳 · 2026-08-20 · 对应计划 D10

**决定**：`Entry.PaidBy` 枚举（`CompanyCard` / `PersonalCard` / `Cash` / `DirectDebit`），v1 即落地。

**理由**：`借款清洁\` 目录里有 `personal_company_transfer_review_detailed.csv` 和十几份跨越 2022–2026 的银行 statement，说明公私资金混用已经导致过一次人工清理返工。

**这个字段现在加是一列，事后加是几百条历史记录的考古。** 加列成本几乎为零，回溯成本极高——这种不对称就是现在加的全部理由。

**边界**：系统只**记录**谁付的钱，**不做** Div 7A 判断（那属于 ADR-005 排除的税法判断范围）。

---

## ADR-011 · 食品 / 茶水类默认 Exclude

**状态**：采纳 · 2026-08-20 · 对应计划 D11

**决定**：保留 `Food & Amenities` 类目，`DefaultTaxTreatment = Exclude`，默认排除原因「私人消费」。

**理由**：需求方决定本期不将食品类计入抵扣。

**留档的补充理由**（将来若换成独立商业租约可重新评估）：`s41 FBTAA 1986` 的 FBT 豁免要求在 *employer's business premises* 提供并消耗，而 ATO 对 home office 是否构成 business premises 口径很窄。当前办公场所是住宅内专用区域，没有 `s41` 打底，食品类要靠 `s8-1` 直接论证——在单人 home-based 公司里性价比很低。

类目保留而非删除，是为了将来重开时不需要改数据结构。

---

## ADR-012 · 租金收入线搁置

**状态**：采纳 · 2026-08-20 · 对应计划 D12

**背景**：`boyce\租房` 下有 `101-Residential-周一帆-20250922`、`102-Residential-孙弋婷-signed` 等编号住宅租约（含签署版 PDF）。

**决定**：v1 不处理。

**理由**：这看起来是**租金收入流**，与 ES Software 的软件业务是不同性质的收入，且很可能挂在不同的法律实体（个人名下投资房 vs 公司）。如果是个人名下的，混进公司账本是错的。归属未确认前不纳入。

登记在 [06-known-gaps.md](06-known-gaps.md)，未来面向"替代税务师"阶段统一考虑。

---

## ADR-013 · 图片处理用 SkiaSharp，不用 SixLabors.ImageSharp

**状态**：采纳 · 2026-08-20 · **实施 Step 0 期间产生，非原计划**

**背景**：需要「解码手机照片 → 缩放到长边 ≤1568px → JPEG 编码」以控制 vision token 成本。计划里原本写的是 SixLabors.ImageSharp。

**实施时发现的问题**：装上 `SixLabors.ImageSharp` 4.1.0 后，每次 `dotnet build` 都输出：

```
warning : No Six Labors license found. Set $(SixLaborsLicenseKey), ...
warning : Please obtain a license from https://sixlabors.com/pricing/
```

ImageSharp 从 3.x 起改用 **Six Labors Split License**，商业主体使用有授权门槛。ES Software 是注册公司，落在需要评估授权的范围内；而且这个 build 警告会永久污染警告列表，让真问题被淹没。

**决定**：换成 **SkiaSharp 4.150.1**（MIT 许可）。

**关键发现——这是零新增依赖的替换**：项目已经需要 `PDFtoImage`（PDF 光栅化兜底），而查它的 nuspec 发现它本身就依赖：

```
SkiaSharp 4.150.1
SkiaSharp.NativeAssets.Win32 / Linux.NoDependencies / macOS 4.150.1
bblanchon.PDFium.Win32 / Linux / macOS
```

所以 SkiaSharp 早已在依赖图里。显式引用它反而**统一了图片栈**——PDF 光栅化和图片缩放共用同一套类型（`SKBitmap`），少一层类型转换。

**实测验证**（真实票据照片，长边限 1568px，JPEG q80）：

| 文件 | 原始 | 处理后 |
|---|---|---|
| `加油/2024-07-01.jpg` | 1080×1920, 429KB | 882×1568, **155KB** |
| `加油/2024-08-02.jpg` | 1280×1707, 186KB | 1176×1568, **168KB** |
| `其他/20251127-bowl.png` | 1406×892, 173KB | 1406×892, **104KB**（未超限，仅转 JPEG） |

**被否决：`System.Drawing.Common`**
- BCL 自带，无需第三方包。
- 但自 .NET 6/7 起**仅支持 Windows**。ADR-006 的 Azure 迁移目标是 Linux App Service，这会在迁移时炸掉。

**被否决：`Magick.NET`**
- 功能最全，Apache 2.0。
- 但原生依赖体积大，且本项目只需要"解码-缩放-编码"这一条最基础的路径，用 ImageMagick 是高射炮打蚊子。

**被否决：降级到 ImageSharp 2.1.x（Apache-2.0）**
- 可以规避授权问题。
- 但 2.x 已进入维护末期且历史上有过 CVE，为了绕许可证而锁在旧版本是把一个问题换成另一个问题。

---

## ADR-014 · 采用中央包版本管理 (CPM)

**状态**：采纳 · 2026-08-20 · **实施 Step 0 期间产生，非原计划**

**决定**：`Directory.Packages.props` + `ManagePackageVersionsCentrally=true`。所有 NuGet 版本只在此一处声明，各 `csproj` 里的 `PackageReference` 不带 `Version`。同时开启 `CentralPackageTransitivePinningEnabled`。

**理由**：解决方案有 9 个项目。不集中管理，同一个包（如 `Microsoft.EntityFrameworkCore.Design`）在不同项目里版本漂移只是时间问题，而这类问题的症状往往是运行时的诡异行为而非编译错误。

**附带收益**：升级依赖或响应安全公告时改一处即可。ADR-015 就是一个实例。

**代价**：`dotnet add package` 的行为略有变化（版本写入 props 而非 csproj）。可接受。

---

## ADR-015 · `Microsoft.AspNetCore.OpenApi` 固定 10.0.11 以上

**状态**：采纳 · 2026-08-20 · **实施 Step 0 期间产生，非原计划**

**背景**：`dotnet new webapi -f net10.0` 模板带入 `Microsoft.AspNetCore.OpenApi` **10.0.10**，它传递依赖 `Microsoft.OpenApi` **2.0.0**，触发：

```
warning NU1903: Package 'Microsoft.OpenApi' 2.0.0 has a known high severity
vulnerability, https://github.com/advisories/GHSA-v5pm-xwqc-g5wc
```

**决定**：升到 `Microsoft.AspNetCore.OpenApi` **10.0.11**，其传递依赖变为 `Microsoft.OpenApi` **2.7.5**，警告消除。

**理由**：把已知高危漏洞警告带进项目基线，等于从第一天就训练自己忽略安全警告。Step 0 阶段修掉的成本是一行版本号。

---

---

## ADR-016 · 表名列名用 snake_case

**状态**：采纳 · 2026-08-20 · **实施 Step 1 期间产生，非原计划**

**决定**：引入 `EFCore.NamingConventions`，`UseSnakeCaseNamingConvention()`。

**理由**：这个库会被**手写 SQL 查询** —— 核对 GST 汇总数字、排查某条归类为什么不对、导出前抽查口径。Postgres 会把未加引号的标识符折叠成小写，所以 EF 默认的 PascalCase 列名每次查询都必须写成 `"GrossAmount"`。一个要长期人工核对的记账库，这个摩擦每天都在。

**代价**：多一个依赖，且引发了 ADR-017 的版本冲突。仍然值得。

---

## ADR-017 · 显式钉住 EF Core 核心程序集版本

**状态**：采纳 · 2026-08-20 · **实施 Step 1 期间产生，非原计划**

**背景**：装上 `EFCore.NamingConventions` 10.0.1 后 build 出现 7 个 `MSB3277`（找到同一程序集的多个版本）。根因是三方各自依赖不同的 EF Core：

| 包 | 依赖的 EF Core |
|---|---|
| `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.3 | 10.0.4 |
| `EFCore.NamingConventions` 10.0.1 | 10.0.4 |
| `Microsoft.EntityFrameworkCore.Design` 10.0.11 | 10.0.11 |

**决定**：在 `Directory.Packages.props` 里显式声明 `Microsoft.EntityFrameworkCore`、`.Relational`、`.Abstractions` 为 10.0.11，靠 `CentralPackageTransitivePinningEnabled` 把传递依赖也统一过来。

**理由**：同一进程里加载两个版本的 EF Core，失败方式是运行时的、间歇的、难排查的（类型不匹配、扩展方法解析到错误重载）。这类问题在开发期表现为"偶尔"出错，在报税季表现为灾难。MSB3277 是明确警告，不该带进基线。

**这也是 ADR-014（中央包管理）的第一次真实回报** —— 修复是在一个文件里加三行。

---

## ADR-018 · 关键不变式下沉到数据库 check 约束

**状态**：采纳 · 2026-08-20 · **实施 Step 1 期间产生，非原计划**

**决定**：三条不变式用 Postgres check 约束在存储层强制，而不只靠应用层校验：

| 约束 | 内容 |
|---|---|
| `ck_entry_exclude_requires_reason` | `tax_treatment <> 'Exclude' OR exclude_reason_id IS NOT NULL`（BR-07） |
| `ck_entry_business_use_percent_range` | 商用比例必须在 0–100 |
| `ck_merchant_rule_has_matcher` | 名称模式与 ABN 至少有一个 |

另有 `prompt_templates` 上的**部分唯一索引**（`WHERE is_active`），保证同一 Key 只有一条生效版本。

**理由**：应用层校验会被绕过——批量导入脚本、`Tools` CLI、将来的手工 SQL 修数据、以及我自己写的下一个端点。这些不变式的违反后果是**导出给会计师的数字是错的**，而这类错误往往在报税后才发现。

存储层约束绕不过去。应用层校验负责给出友好的中文提示，约束负责保证正确性——两者不重复，是分工。

**已验证**：三条约束都实测拒绝了违规插入，合法插入正常通过。

**代价**：约束变更需要 migration。可接受——这些不变式本来就不该轻易改。

---

## ADR-019 · 抽取模型选用 `gpt-5.6-luna`

**状态**：采纳 · 2026-08-20

**背景**：需要定 `OpenAI:Model`。可选项里 `gpt-5.6-terra` / `gpt-5.6-luna` / `gpt-5.6-sol`（均 2026-06-23 发布）在本项目作者的知识范围之外，无法凭经验推荐。

**决定过程**：按计划的规矩，先调 `GET /v1/models` 拿账号真实可用列表（132 个），再用**真实票据实测**，而不是凭印象选。

**实测方法**：
- 输入用生产管线的真实产物：SkiaSharp 缩到长边 1568 / JPEG q80
- prompt 取**数据库里 active 的那一版**，注入真实类目列表 —— 与生产完全同一份
- strict `json_schema`，与生产同一个 schema
- 人工先读图建立 ground truth，再按对报税的危害排序打分

**两张 ground truth 的选择理由**（不是随便挑的）：

| 票据 | 考察点 |
|---|---|
| `加油/2024-07-01.jpg` | 手机拍的热敏纸小票。`DATE/TIME 01/07/24` 是澳洲 DD/MM → 2024-07-01，误读成美式就是 2024-01-07，**财年直接从 FY2024-25 跳到 FY2023-24** |
| `其他/换车胎矫正20260619.jpg` | A4 发票照片，4 行明细（1188+0+0+89=1277）。**票面根本没有 ABN** —— 填出来就是幻觉 |

**结果（满分 14）**：

| 模型 | 得分 | 两张总耗时 | 推理 token |
|---|---|---|---|
| `gpt-5.6-terra` | 14/14 | 9.2s | 0 / 154 |
| **`gpt-5.6-luna`** | **14/14** | **10.8s** | 150 / 448 |
| `gpt-5.6-sol` | 14/14 | 20.1s | 106 / 468 |
| `gpt-5.5` | 14/14 | 34.7s | 393 / 997 |
| `gpt-5.4` | 14/14 | 6.2s | 0 / 0 |

**五个全部满分。** 日期格式、金额、GST、明细行数、类目全对，缺失的 ABN 都正确返回 `null`（无一幻觉）。

**结论与决定**：在生产质量的输入上，**这个任务对现代模型都不构成挑战**，模型选择不是准确率问题。用户选定 `gpt-5.6-luna`。

**这条决定的风险很低，原因要记下来**：
1. `OpenAI:Model` 在 `appsettings.json` 里，换模型是改一行配置，不用重编译、不用改代码。
2. `ExtractionResult` 记录了每次调用实际用的 `Model`，所以历史数据能追溯到具体模型。

**未被采纳但值得记录的观察**：
- `gpt-5.4` 最快（6.2s）且推理 token 为 0，理论上也最便宜。如果将来票据量上升到成本敏感的规模，它是第一个该回头验证的候选。
- 降级到长边 640 / JPEG q35 的压力测试中，`gpt-5.6-terra` 掉到 4/7 —— 说明**图片质量比模型选择重要得多**。这条支持了现有的 1568/q80 参数：不要为省 token 过度压缩。（该测试未跑完，用户决定不继续；此处记录已观察到的部分。）

### 单价与实测成本（2026-08 补充）

单价取自 OpenAI 定价页，每百万 token（USD）：

| Model | Input | Cached Input | Output | Reasoning 档 |
|---|---|---|---|---|
| `gpt-5.4` | $2.50 | $0.25 | $15.00 | 5/5 |
| `gpt-5.6-terra` | $2.00 | $0.20 | $12.00 | 4/5 |
| **`gpt-5.6-luna`** | **$0.20** | **$0.02** | **$1.20** | 3/5 |

用 `tax-helper bakeoff` 在真实票据上实测的**每张成本**（含缓存命中折算）：

| Model | 每张 | 每 1000 张 | 平均延迟 | 准确率 |
|---|---|---|---|---|
| **`gpt-5.6-luna`** | **$0.00132** | **$1.32** | 5800ms | 14/14 |
| `gpt-5.4` | $0.00921 | $9.21 | 2446ms | 14/14 |
| `gpt-5.6-terra` | $0.01224 | $12.24 | 5276ms | 14/14 |

**`gpt-5.6-luna` 比 terra 便宜 9.3 倍、比 5.4 便宜 7 倍，准确率完全相同。** 这不是"够用就好"的妥协，是**严格占优**。

按每年几百张票的规模，年成本约 **$0.40**。成本在这个量级下确实不是变量 —— 但知道这个数字，比"猜它应该很便宜"有价值：它让「不要为省钱牺牲准确率」这个判断有了依据。

**为什么低 Reasoning 档不吃亏**：这个任务需要的是 OCR 保真度，不是推理深度。Luna 的 Reasoning 只有 3/5，但实测与 4/5 的 terra、5/5 的 5.4 结果完全一致。**"更聪明"在这个任务上不等于"更准"。**

**一个 n=2 的观察，记录但不下定论**：两次测试中 Luna 都主动提出了 `questions_for_user` 而另两个模型没有 —— 一次指出用户备注与票面内容不匹配，一次指出发票收货人是个人、地址是住宅，追问存储卡是否全部用于公司研发。这类追问正是系统想要的行为（说"我不确定"胜过默默填错值）。样本太小不能当作模型属性，但至少不构成选它的顾虑。

### 已测量但决定不做的优化：prompt 缓存重排

从实测成本反推，当前约有 **1100 / 3255** 个 input token 命中了缓存。

原因是 prompt 的稳定前缀被两个变量打断：`{{TODAY}}`（每天变，且位置靠前）和 `{{USER_NOTE}}`（每次调用变，且后面还跟着固定内容）。把这两个占位符移到 prompt 末尾，能让稳定前缀从 ~1100 扩到 ~2700 token。

**收益：每张省约 $0.00027，按 300 张/年算是 $0.08/年。**

**决定：不做。** 记录在此是为了让将来的人不必重新算一遍 —— 这个优化在当前量级下没有意义，而重排 prompt 会打乱它现在的可读结构（规则、类目、备注的顺序对人来说是自然的）。如果票据量涨到每年上万张，可以重新评估。

## 次要实施决定（不单独成篇）

| 决定 | 理由 |
|---|---|
| Postgres 宿主端口 **5433** | 避开本机可能已有的 5432 实例 |
| `InvariantGlobalization=true` | 澳洲财年与日期解析必须显式指定 culture，禁止依赖机器 locale（见 BR-05） |
| Nullable 警告升级为错误（CS8600/8602/8603/8618/8625） | 金额与 GST 计算是核心正确性来源，不能让 `decimal?` 静默参与算术 |
| `NoWarn: CA1848` | 该规则要求所有日志改用 LoggerMessage 源生成委托。对单人本地系统这个量级，收益是纳秒级而噪音是每个日志点一条警告 |
| 密钥只走 `dotnet user-secrets` | 存 `%APPDATA%\Microsoft\UserSecrets\`，**在仓库之外**。本仓库有 GitHub remote，密钥进 git 的后果不可逆 |
| `store/` `_inbox/` `_processed/` 加入 `.gitignore` | 票据原件含私人信息且体积大，不应入库 |
