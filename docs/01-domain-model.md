# 领域模型

> 本文档记录实体的**业务语义**——字段"为什么存在"、状态之间的关系、以及那些代码类型签名说不出来的意图。
>
> **不记录**字段类型清单和长度约束：那些在 `src/TaxHelper.Domain/` 和 `AppDbContext.OnModelCreating` 里，且第一次改动就会让本文档过期。

---

## 1. 全局约定

### 1.1 枚举以字符串存库

所有枚举列存的是字符串（`'Include'`、`'PendingReview'`），不是整数。

两个理由：
1. **可读性** —— 这个库会被手写 SQL 查询（核对 GST 汇总、排查归类问题）。`tax_treatment = 'Exclude'` 比 `tax_treatment = 1` 好用得多。
2. **对重排序免疫** —— 整数存储下，有人在枚举中间插入一个成员，所有历史数据的含义会静默改变。这是一个报税记录系统，不能有这种风险。

### 1.2 表名与列名用 snake_case

`EFCore.NamingConventions` 的 `UseSnakeCaseNamingConvention()`。理由同上：Postgres 下 PascalCase 标识符每次查询都要加双引号。

### 1.3 计算属性不落库

`Entry.DeductibleAmount`、`Entry.ClaimableGst` 是 C# 计算属性，`Ignore` 掉不建列。避免与源字段（`NetAmount`、`BusinessUsePercent`、`TaxTreatment`）漂移——落库的冗余值一定会在某次部分更新后变成错的。

代价是无法直接在 SQL 里 `SUM(deductible_amount)`。可接受：汇总由导出层负责，且该层本来就要按 sheet 口径分组。

---

## 2. `Entry` —— 账本条目

收入与支出共用一张表，靠 `Direction` 区分。这样做的理由：BAS 需要同时呈现 GST 收取侧（1A）与可抵扣侧（1B），分两张表会让每个汇总查询都要 union。

### 2.1 `Purpose` —— 整个系统里最重要的字段

它记录的是**「为什么这笔支出与公司业务有关」**。

三件事让它成为关键字段：

1. **它是报税时会计师问的第一个问题**，也是 ATO 审计时的核心关注点。
2. **旧记账本的 18 行全部缺失这个信息**。这是迁移到新系统最主要的动机之一。
3. **AI 永远无法可靠推断它。** 一根 HDMI 线是给公司显示器还是给家里电视，票面上没有任何线索。金额、日期、商家 AI 都能抽，唯独这个不能。

所以它的来源是**用户在快速记账时打的那句话**（`note` → `Purpose`），而不是模型的推测。

**这直接决定了 UI 设计**：快速记账页的备注输入框必须显著、默认聚焦、有占位提示，不能折叠、不能是可选的次要字段。系统里最有价值的一条数据，不能让用户懒得填。

### 2.2 `Description` vs `Purpose`

容易混，必须分清：

| 字段 | 内容 | 来源 |
|---|---|---|
| `Description` | 买了**什么**（客观） | 票面 / AI 抽取 |
| `Purpose` | **为什么**买（业务关联） | 用户备注 |

`Description = "UGREEN HDMI 2.1 线材 2m"`，`Purpose = "给客户演示用的会议室显示器"`。

### 2.3 `GstAmount` —— 不能用 `Gross / 11` 反推

澳洲 GST 是 10%，含税价除以 11 得 GST。但**整票反推是错的**：

- 基本食品 **GST-free**：牛奶、水果、面包、肉类
- 但**饼干含 GST**（confectionery / biscuit goods 被明确排除在 GST-free 之外）
- 卫生纸、洗洁精等日用品含 GST

一张超市收据是 **GST-free 与 taxable 混合**的，整票反推在数学上就不成立。GST 必须逐行从 `LineItem` 汇总。

完整讨论见 [04-adr.md](04-adr.md) ADR-009，校验规则是 BR-01。

**连带影响**：`LineItem` 因此是核心表，不是可选优化。

### 2.4 `FinancialYear` —— 持久化但由代码回填

澳洲财年 7/1–6/30。值形如 `2026-27`。

- **真相源**是 `AustralianFinancialYear.For(DateOnly)`，纯整数运算，不碰任何 culture 相关 API（BR-05）。
- **持久化**而非计算属性，是为了能在 SQL 里索引和分组——所有报表都按财年切。
- **由 `AppDbContext.SaveChanges` 统一回填**，不让调用方设置。

最后一点是关键：任何路径写入的条目，财年都经过同一个函数。若靠调用方赋值，只要有一条代码路径忘了，就会出现财年为空或错误的条目，而这种错误在汇总时表现为"钱不见了"，极难排查。

### 2.5 `PaidBy` —— 现在加是一列，事后加是考古

记录这笔钱是公司卡、个人卡代付、现金还是直接扣款。

**存在理由**：`借款清洁\` 目录里有 `personal_company_transfer_review_detailed.csv` 和跨 2022–2026 的十几份银行 statement，说明公私资金混用已经导致过一次人工清理返工。

**成本不对称**是全部理由：现在加是一列，事后加是几百条历史记录的考古。

**边界**：系统只**记录**付款主体，**不做** Div 7A 判断——那属于被排除的税法判断范畴（ADR-005）。

### 2.6 `BusinessUsePercent` 是纯记录字段

默认 100。**系统不判断这里该填几**——那是税法判断。由用户或会计师填。

存储层有约束 `ck_entry_business_use_percent_range` 保证值在 0–100。

### 2.7 状态机

```
PendingReview ──(用户确认/修改)──► Confirmed ──(锁定财年)──► Locked
```

- **`PendingReview`** —— AI 抽取完成，等用户确认。**AI 永远不直接写入已确认账目。**
- **`Confirmed`** —— 用户已确认，进汇总与导出。
- **`Locked`** —— 所属财年已锁定，不可编辑。防止报税后被误改。

### 2.8 状态 ≠ 报税口径 —— 这两个概念不能混

**排除项也是 `Confirmed`。**

`Status` 回答的是"这条记录是否已被人工核实"；`TaxTreatment` 回答的是"这条记录是否计入报税口径"。

一条已确认的停车罚单：`Status = Confirmed`，`TaxTreatment = Exclude`。它入账、可查询、会出现在导出的 `02-已排除` sheet 里——它只是不计入可报口径。

旧记账本没有这个区分，导致"记了但不能报"的支出要么被漏记（丢失了付款记录），要么混在可报项里（口径错误）。

---

## 3. Exclude 三层机制

用户的原始需求是「可以标记哪些不计入 tax，导出给报税师时隔离」。落地为三层：

```
第一层：Category.DefaultTaxTreatment     ← 用户配置的类目级默认，承担绝大部分重复决策
          ↓
第二层：Entry.TaxTreatment + ExcludeReasonId   ← 逐条可覆盖
          ↓
第三层：Excel 导出分 sheet                ← 物理隔离，会计师一眼看到
```

### 3.1 `CategoryTaxDefault` 比 `TaxTreatment` 多一个 `AskMe`

| 枚举 | 取值 | 用在哪 |
|---|---|---|
| `CategoryTaxDefault` | `Include` / `Exclude` / **`AskMe`** | 类目级默认 |
| `TaxTreatment` | `Include` / `Exclude` | 具体条目 |

`AskMe` 只存在于类目层。落到具体条目时必须二选一。

**`AskMe` 表达的是「这类我每次要自己看一眼」**，不是系统在判断税法。当前配成 `AskMe` 的三个类目——车辆、Home Office、场地装修——都是凭证要求复杂、需要用户或会计师逐笔定夺的。命中时置 `Entry.NeedsInfo = true`，进 `03-待确认` sheet。

### 3.2 `Exclude` 必须有原因（BR-07）

在**存储层**用 check 约束强制：

```sql
ck_entry_exclude_requires_reason:
  tax_treatment <> 'Exclude' OR exclude_reason_id IS NOT NULL
```

校验器会先给出友好提示，但约束是真正的保证——任何路径都绕不过去。

**理由**：导出的 `02-已排除` sheet 每一行都必须能告诉会计师"为什么排除"。一个没有原因的排除项，对会计师来说等于一个新的疑问，反而增加工作量。

### 3.3 「待会计师确认」是一个特殊的排除原因

预置的 6 个排除原因里，这一个的性质与其他 5 个不同：它表达的是**「我不知道」**，而不是「我判定不能报」。

这两类必须能被区分开——会计师应当最先看的就是这一堆。旧记账本把它们混在一起是隐性缺陷。

---

## 4. `Category` —— 用户维护的类目

### 4.1 `Description` 是本表真正起作用的字段

它不是给人看的备注，而是**告诉模型"什么情况下该选这个类目"**。运行时渲染进 prompt 的 `{{CATEGORIES}}` 占位符，格式：

```
- 硬件设备 (Equipment): 研发用硬件：电脑、显示器、键盘、鼠标、存储卡、固态硬盘…
```

**所以 UI 上它必须是显眼的必填项**，不能是可折叠的可选备注。描述写得含糊，归类准确率就跟着降——这是用户能直接控制的调优杠杆，比改 prompt 更直接也更安全。

### 4.2 加类目不需要改 prompt

这是「可维护」能否成立的关键（ADR-008）。类目列表运行时注入，用户在 UI 加一个「摄影器材」，模型下一次调用就认识它。

如果加类目还要手工去 prompt 文本里补一行，两处不同步是必然的。

### 4.3 只有软删除

`IsActive = false`。**不提供硬删除。**

硬删会让历史条目变成孤儿，而历史条目是报过税的记录，不能失去类目归属。UI 上「删除」操作实际执行的是：
- 若该类目已有条目 → 阻止，并提供「停用 + 批量改归到另一类目」
- 若无条目 → 可停用

外键 `OnDelete(Restrict)` 在存储层兜底。

### 4.4 模型不许造类目

模型返回的 `category_name` 必须在服务端校验命中现有 `Category`；不命中则落 `PendingReview` + `NeedsInfo`。

否则类目表会被污染成一堆同义词（"硬件"/"硬件设备"/"电子设备"），汇总时按类目分组就失去意义。

---

## 5. `PromptTemplate` —— 版本永不覆盖

编辑 prompt = **新增版本行**，不是 UPDATE。

三个理由：
1. `ExtractionResult.PromptTemplateId` 指向具体版本。没有版本历史，就无法回答"这条账是哪版规则抽的"。
2. 无法回滚。
3. 无法实现「试跑 diff」——那个功能的本质就是拿新版本和旧版本的输出做对比。

存储层保证：
- `(Key, Version)` 唯一索引
- `Key` 上的**部分唯一索引**（`WHERE is_active`）保证同一 Key 只有一条生效版本，避免"激活新版本时忘记停用旧版本"这类竞态

**输出的 JSON schema 不在这张表里**，锁死在 `ExtractionSchema.cs`。prompt 是"怎么问"，schema 是"答案长什么样"——前者需要频繁调优，后者必须稳定。见 ADR-007。

---

## 6. `Document` —— 内容寻址

文件在存储层的名字是内容的 **SHA-256**，不是原文件名。

两个后果，都是想要的：

1. **天然去重**（BR-08）：同一张收据你可能既截图又拍照存了两份，哈希相同就只存一份。`Sha256` 上有唯一索引，存储层保证不可能有两行。
2. **迁 Azure Blob 零改动**：`StorageKey` 现在是相对路径 `{sha[0..2]}/{sha}.{ext}`，迁移后是 blob name——**同一个值**。这是 ADR-006 的核心。

`OriginalFileName` 只用于显示和溯源，不参与寻址。

`SourceKind` 里 **`LegacyEmbedded`** 值得单独说：旧 `记账本.docx` 里内嵌了 9 张截图，它们可能是对应支出的**唯一凭证副本**。导入时必须提取保存，不能随 docx 一起丢弃。

---

## 7. `EntryDocument` —— 多对多，两个方向都是真需求

| 方向 | 场景 |
|---|---|
| 一条账 → 多张票 | invoice + 付款凭证 + 银行记录 |
| 一张票 → 多条账 | Amazon 一单同时买了公司显示器和私人物品，拆成一条 Include 一条 Exclude |

**旧 docx 在结构上做不到后者**——一行只能贴一张图。这是新系统的刚需之一。

---

## 8. `LineItem` —— 核心表，非可选

两个场景使它成为必需：

1. **混合 GST 收据**（见 2.3）。`IsGstFree` 与 `GstAmount == 0` **不等价**：GST-free（牛奶）和"含 GST 但恰好为 0"是不同状态，BR-01 需要知道"是否全部明细均为 taxable"才能决定要不要做整票 `Gross/11` 核对。
2. **一票多用途**：行级 `TaxTreatment` 和 `CategoryId` 允许同一单内部拆分。

---

## 9. `ExtractionResult` —— 看着像日志，实际支撑三个功能

| 支撑的功能 | 依赖的字段 |
|---|---|
| **「试跑 diff」**（Step 8） | `RawJson` + `PromptTemplateId` |
| **成本可见** | `CostUsd` / `InputTokens` / `OutputTokens` |
| **验证双路策略真的生效** | `UsedVision` |

第三项容易被忽略但很实际：文字型 PDF 应当走便宜的 PdfPig 文本路，`UsedVision = false`。如果某天它被悄悄降级到 vision，成本会翻十倍而功能表面上毫无变化。有这个字段才能发现。

`RawJson` 存 PostgreSQL **`jsonb`** 而非 `text`：可以直接用 SQL 查历史抽取结果的某个字段，做离线对比时不必反序列化几百条记录。这是选 Postgres 的主要动机之一（ADR-002）。

---

## 10. `MerchantRule` —— 商家记忆

同一商家第二次出现时，套用上次的归类。

| 收益 | 说明 |
|---|---|
| **归类稳定** | Amazon 不会这次归「硬件设备」下次归「其他」。模型的随机性在重复商家上被消掉 |
| **省钱** | 命中后归类部分无需模型推理。Amazon、GoDaddy、加油站在历史票据里反复出现 |

ABN 精确匹配优先于名称模糊匹配——商家名在票面上写法多变（`AMAZON AU`/`Amazon.com.au`/`AMZN Mktp AU`），ABN 不变。

存储层约束 `ck_merchant_rule_has_matcher` 保证名称模式和 ABN 至少有一个，否则规则匹配不到任何东西。

**这不是税法判断**。它只是「上次你把这家归到 X，这次也归 X」，决定权始终在用户——用户改过一次，规则跟着更新。

---

## 11. 初始数据用运行时播种，不用 `HasData`

`DatabaseSeeder` 只在表为空时插入。

**为什么不用 EF Core 的 `HasData`**：类目和排除原因是**用户维护**的数据。`HasData` 会把它们变成由 migration 管理的行——用户在 UI 里改了名字或停用了某个类目，下次 `database update` 就会试图改回去，甚至主键冲突失败。

规则是：**播完之后这些行的主人是用户，不是 migration。**

初始播种内容：18 个类目（映射 `C:\pluto\报税2026-2027\ES` 下的真实票据类型）、6 个排除原因、1 版抽取 prompt。
