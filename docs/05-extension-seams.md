# 扩展接缝

> **这份文档的用途**：记录哪些地方是**有意留出的替换点**，以及替换时到底要动什么。
>
> 接缝是设计意图。代码里它只是一个 `interface`，看不出"为什么存在"和"将来要换成什么"。

---

## 1. `IFileStore` —— Azure Blob 迁移的唯一替换点

**状态**：v1 已就位（`LocalFileStore`），Blob 实现待写

### 1.1 为什么现在不上 Blob

见 [04-adr.md](04-adr.md) ADR-006。核心理由：当前要迭代的是 prompt 和归类规则，每次测试走一趟公网上传是纯摩擦，换不来任何当下功能。

### 1.2 迁移为什么是"换实现类"而不是"重写"

关键在**内容寻址**。`Document.StorageKey` 存的值是：

```
{sha256前2位}/{完整sha256}{扩展名}
例：a3/a3f8c1...e29b.jpg
```

- **本地实现**：把它当相对路径，落在 `store/` 下
- **Blob 实现**：把它当 blob name

**是同一个值。** 所以迁移时**数据库里已有的几百行 `Document` 记录一个字都不用改**。这是 ADR-006 唯一真正重要的设计决定。

### 1.3 迁移时具体要做什么

| 步骤 | 内容 |
|---|---|
| 1 | 写 `BlobFileStore : IFileStore`，用 `Azure.Storage.Blobs` |
| 2 | 认证用 **Managed Identity**，不用连接字符串（App Service 上零密钥） |
| 3 | DI 里按环境切换：本地 `LocalFileStore`，Azure `BlobFileStore` |
| 4 | 把 `store/` 目录下的文件用 `azcopy` 一次性上传，**文件名即 blob name，无需重命名** |

### 1.4 `IFileStore` 接口里刻意没有的东西

没有"列出目录"、"重命名"、"移动"。

**理由**：内容寻址下这些概念不存在（内容变了就是另一个对象，名字由内容决定）。把它们加进接口只会诱使调用方依赖本地文件系统的语义，然后在迁 Blob 时发现用不了。

### 1.5 `LocalFileStore` 里三个值得知道理由的实现细节

**(a) 原子写入（先写 `.part` 再 rename）**

直接写目标路径的风险很具体：进程写一半被杀（关电脑、Ctrl-C），留下一个**内容不完整但文件名是正确哈希**的文件。之后 `File.Exists` 认为它已存在并跳过，这份票据就永久损坏了——而它是税务凭证。

原子改名让半份文件不可能出现在目标位置。已有并发测试覆盖（16 个并发写同一内容 → 恰好一个文件、无 `.part` 残留、长度正确）。

**(b) 不可 Seek 的流先落临时文件**

HTTP 上传体不能 Seek。而内容寻址**必须先算完整个内容的哈希**才知道最终位置，做不到单遍流式写入。所以先 spool 到临时文件，再按正常路径处理。

**(c) 路径穿越检查**

存储键理论上都由 `ContentHasher.BuildStorageKey` 生成因而安全，但它也会**从数据库读出来、从 HTTP 参数传进来**。一个含 `../` 的键就能读到 `store/` 之外的任意文件。检查便宜，漏掉的代价不便宜。已有测试覆盖三种穿越形式。

### 1.6 一个已知的、有意接受的代价

同一内容用不同扩展名上传会存两份（哈希相同、键不同）。

**为什么保留扩展名**：内容寻址本不需要它，但 MIME 嗅探、图片预览、以及人工去 `store/` 目录翻文件都要靠它。实际不会触发，因为扩展名由内容类型决定而非用户随意填。有测试明确记录这个行为，避免将来有人误以为是 bug。

---

## 2. `IIngestQueue` → Azure Storage Queue

**状态**：v1 已就位（`ChannelIngestQueue`）

处理管线是 `DocumentIntake → IIngestQueue → ProcessingWorker → DocumentPipeline`。

### 2.1 消息里刻意只有 id

`IngestJob` 只带 `DocumentId` 和 `UserNote`，**不带文件内容**。内容在 `IFileStore` 里，凭 `StorageKey` 取。

这样队列消息足够小，换成 Azure Storage Queue（单条消息 **64KB 上限**）时不会撞墙 —— 一张手机照片 150KB，直接放消息里就超了。

### 2.2 幂等保护已经就位

Storage Queue 是 **at-least-once** 投递，同一消息可能被处理两次。本地 `Channel` 不会暴露这个问题 —— 所以它是那种**迁移当天才炸、且症状是"账本里莫名多了重复条目"**的坑。

`DocumentPipeline.ProcessAsync` 开头检查该 `DocumentId` 是否已有关联 `EntryDocument`，有就跳过。这同时保护了 `MerchantRule.HitCount++` 这个非幂等写入。

### 2.3 无界队列是有意的

有界队列在满时要么阻塞上传请求、要么丢任务，两者都不可接受 —— 票据是税务凭证。实际排队量的上限是"用户一次拖进来多少张"，内存里放几百个 Guid 不构成问题。

⚠️ **进程重启会丢掉未处理的任务**。但文件和 `Document` 记录已经落库，所以**不丢数据** —— 重启后重新入队即可。这是选内存队列可接受的前提。

### 2.4 串行处理是有意的

`ProcessingWorker` 一次处理一份。并发调用 OpenAI 对几百张票的规模没有意义，而串行让日志可读、失败可定位、不会撞 rate limit。

真需要并行时，正确做法是在 Azure 上**多开 worker 实例**，而不是在这个类里加并发 —— 那样还得自己处理 DbContext 隔离和 rate limit 退避。

### 2.5 worker 不能因一份票据崩掉而退出

`ExecuteAsync` 的循环内对每份票据做 try/catch。一份处理崩了让 worker 退出的后果是**后面排队的全部卡死**，而用户看到的现象是"上传后什么都没发生" —— 最难排查的那种故障。

---

## 3. PostgreSQL → Azure Database for PostgreSQL Flexible Server

`pg_dump` / `pg_restore` 即可。两点已在 v1 铺好：

- `docker-compose.yml` 里 `POSTGRES_INITDB_ARGS: --encoding=UTF8 --locale=C`，固定排序/大小写行为，避免本地与 Azure 之间的行为漂移。
- 没有用任何 Postgres 特有的扩展。唯一的非标准依赖是 `jsonb`，Azure PostgreSQL 原生支持。

---

## 4. 密钥 → Key Vault

v1 用 `dotnet user-secrets`（存 `%APPDATA%`，仓库之外）。Azure 上换 Key Vault + Managed Identity。

ASP.NET Core 的 `IConfiguration` 抽象让这个替换是加一个 configuration provider 的事，**读配置的代码不变**（`Configuration["OpenAI:ApiKey"]` 照旧）。

---

## 5. 认证 → Entra ID

v1 单人本地使用，无认证。Azure 部署时接 Entra ID。

届时需要补的不只是登录：`Entry.ReviewedBy` 目前是自由文本，多用户下应改为用户标识。这是**唯一一处**为多用户预留但尚未定型的字段。

---

## 6. 税务判断层 —— 最重要的一个接缝

**状态**：v1 明确不做（ADR-005）。将来若要做，这里是它的挂点。

### 6.1 它不需要改动 v1 任何一张表

`Entry.TaxTreatment` + `Entry.ExcludeReasonId` **已经是税务判断层的输出接口形状**。

一个税务判断模块只需要：
- **读** `Entry`（含 `LineItem`、`Category`、`Purpose`、`PaidBy`）
- **写** 一个建议值到 `TaxTreatment` / `ExcludeReasonId`，并落 `PendingReview` 等用户确认

所以它是一个**消费 `Entry` 的独立模块**，不是对现有模型的改造。这是 v1 数据模型刻意留出的余量。

### 6.2 加回来时的两个警告

**警告一：不要塞回抽取 prompt。**

ADR-004 把两阶段合并成单次调用，理由是"砍掉判断后，抽取和归类都是照票面办事的低风险任务"。**判断一旦加回来，两阶段的理由就重新成立**——原始的污染顾虑（模型看到"公司"字样就抬高金额置信度）依然有效。判断应当是独立的第二次调用。

**警告二：先补确定性规则，再补 AI 判断。**

被排除的那些税务功能里，有一部分是**确定性的、可单测的、不需要 AI 的**。它们的性价比远高于 AI 判断：

| 规则 | 为什么值得先做 |
|---|---|
| 67c 固定费率法互斥 | 纯逻辑：该财年选了 67c，则网络/手机/电费/文具/电脑消耗品不可再单独抵扣。能拦住真金白银的重复抵扣错误 |
| 罚款硬拦 | 已通过类目默认值实现，无需 AI |
| 资产阈值提示 | 需要一张**按财年的配置表**，绝不能硬编码（阈值历史上剧烈变动过） |

**如果将来只补一个税务功能，应当是 67c 互斥检查。** 详见 [06-known-gaps.md](06-known-gaps.md) §2。

---

## 7. 银行流水对账

**状态**：v1 不做

入口点是 `Entry.PaidBy`（已就位）。对账模块需要新增 `BankTransaction` 表和一个匹配状态机，与现有的「票据 → 账目」主线正交，不改现有表。

数据源已存在：`借款清洁\CSVData.csv`、`personal_company_transfer_review_detailed.csv`、约 20 份季度 statement PDF。

⚠️ 历史扫描 CLI 的目录白名单**必须排除** `借款清洁\`——那些 statement 不是票据，走 OCR 管线纯烧 token。
