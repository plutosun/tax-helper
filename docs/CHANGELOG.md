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
