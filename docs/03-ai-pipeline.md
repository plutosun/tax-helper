# AI 管线

> 记录 prompt 工程和成本控制的**隐性知识**——判据从哪来、参数为什么是这个值、哪些取舍已经用真实数据验证过。这些在代码里只表现为几个常量。

---

## 1. 单次调用，不是两阶段

早期设计是两阶段：Stage 1 用便宜模型只抽事实（任务是照抄），Stage 2 用强模型做税法判定（任务是推理）。分开的理由是**混在一个 prompt 里两件事会互相污染**——模型看到"公司"字样就抬高金额置信度这类问题。

ADR-005 砍掉税法判断后，剩下的「抽事实」和「选类目」都是照票面办事的低风险任务。**分两次调用要花两次 token 却不再解决任何问题**，推理类的重活已经不存在了。

> ⚠️ **如果将来加回税务判断层，两阶段的理由会重新成立。** 届时判断应当是独立的第二次调用，不要塞回抽取 prompt。原始的污染顾虑依然有效。见 [05-extension-seams.md](05-extension-seams.md) §6.2。

---

## 2. 双路输入：文本路 vs vision 路

**成本差约一个数量级。** 走错路不会报错，只会静静多花十倍钱——所以路径选择必须有测试。

### 2.1 判据

```
PDF  → PdfPig 抽文字层
       ├─ 文字有用 → 文本路
       └─ 文字无用 → PDFium 光栅化第一页 → vision 路
                     └─ 光栅化也失败 → 标记不可读，不调模型
图片 → SkiaSharp 降采样 → vision 路
文本 → 直接用
```

「文字有用」的三个条件**必须同时满足**：

| 条件 | 为什么 |
|---|---|
| 非空 | — |
| 长度 ≥ 200 字符 | 扫描件 PDF 常有极少量 OCR 残留文字 |
| **含金额样式** | ← 这条最关键 |

**第三个条件的理由**：有些 PDF 的文字层只有页眉页脚或水印，字符数够但**没有任何票据内容**。这种情况下走文本路会得到一个「自信但空洞」的抽取结果——比走 vision 慢一步失败要糟糕得多，**因为它不报错**。

### 2.2 实测依据

`C:\pluto\报税2026-2027\ES` 下的 PDF 都是 **iText 生成的文字型**（探测到字体表）。所以文本路是主路径，不是兜底。

| 票据 | 路径 | 结果 | token |
|---|---|---|---|
| `其他/20260328-sandisk-amazon.pdf` | **文本** | `$227.82`，4 行明细（含 −9.85 的 Promotions 行）合计相符 | in 3258 / out 879 |
| `加油/2024-07-01.jpg` | vision | `2024-07-01`、`$64.14`、GST `$5.83`、ABN 校验通过 | in 4397 / out 282 |
| `其他/换车胎矫正20260619.jpg` | vision | `$1,277.00`、GST `$116.09`、4 行合计 1277、**ABN 正确留空** | in 4399 / out 674 |

第三行值得单说：那张 mycar 发票**票面根本没有 ABN**，模型正确返回 `null` 而不是编一个。这是 vision 路上最真实的风险，BR-03 的校验位检查是第二道防线。

### 2.3 sandisk 那张票暴露的一个细节

票面 GST 是 `$20.70`，而 `227.82 ÷ 11 = 20.71`——**差 1 分钱**。

原因是票面 GST 由逐行四舍五入后相加得出（13.80 + 6.90 + 0.90 − 0.90），与整票反推必然有零星差异。**这正是 BR-01 需要 $0.02 容差的实证**。没有容差，每张多行发票都会误报。

---

## 3. 图片参数：1568px / JPEG q80

### 3.1 不要往下调

实测把票据降到**长边 640 / JPEG q35**，抽取准确率从 7/7 掉到 **4/7**。

**这个结果的含义比它看起来重要**：图片质量对准确率的影响，大于模型档位的差别（5 个候选模型在 1568/q80 下全部满分，见 ADR-019）。**省 token 的正确做法是走文本路，不是压缩图片。**

### 3.2 已经省了多少

| 文件 | 原图 | 处理后 |
|---|---|---|
| `加油/2024-07-01.jpg` | 1080×1920, 429KB | 882×1568, **155KB**（−64%） |
| `其他/换车胎矫正20260619.jpg` | — | 882×1568, **118KB** |

手机原图直传是纯浪费，但再往下压的边际收益远小于风险。

### 3.3 `detail: high` 是必须的

vision 调用用 `ChatImageDetailLevel.High`。`low` 能省 token，但票据上的小数点和数字必须看清——**读错一个数字会直接进你的报税数字里**，而且不报错。

### 3.4 只光栅化 PDF 第一页

票据的关键信息（商家、日期、总额、GST）几乎总在第一页。多页 PDF 通常是附了条款或历史流水。全部光栅化会让成本随页数线性增长，换来的信息极少。

`PreparedInput.PageCount` 记录真实页数，需要时可人工去看原件。

---

## 4. 占位符契约

| 占位符 | 注入内容 |
|---|---|
| `{{CATEGORIES}}` | `Category` 表里 `IsActive` 的类目，按 `SortOrder` |
| `{{COMPANY_PROFILE}}` | `appsettings.json` 的 `Company` 节 |
| `{{TODAY}}` | 显式传入的日期（**不读系统时钟**，便于测试与可重现） |
| `{{USER_NOTE}}` | 用户在快速记账时打的那句话 |

### 4.1 `{{CATEGORIES}}` 是「可维护」的支点

渲染格式：

```
- 硬件设备 (Equipment): 研发用硬件：电脑、显示器、键盘… [关键词: amazon,sandisk,ssd,hdmi]
```

**`Category.Description` 是真正起作用的部分**——它就是告诉模型"什么情况下该选这个类目"的依据。

用户在 UI 加一个「摄影器材」，模型下一次调用就认识它，**prompt 文本一个字都不用改**。这条由测试 `Render_PicksUpNewCategoryWithoutTemplateChange` 钉住。

**推论：UI 上 `Description` 必须是显眼的必填项**，不能是可折叠的可选备注。描述写得含糊，归类准确率就跟着降——这是用户能直接控制的调优杠杆，比改 prompt 更直接也更安全。

**只渲染 `IsActive` 的类目**：停用的类目不该再被模型选中，但历史条目仍指向它——这就是软删除的意义。

### 4.2 `{{USER_NOTE}}` → `purpose`，唯一可靠来源

`Purpose`（商业用途）是**AI 永远无法可靠推断**的字段。一根 HDMI 线是给公司显示器还是给家里电视，票面上没有任何线索。

prompt 里明确告诉模型：**用户备注比你从票面推断的更权威**。

已验证：三张测试票据传 `--note` 后，`purpose` 都正确落成备注内容。

备注为空时渲染成「（用户未填备注）」而不是留一个空洞——空洞会让模型自己揣测，反而可能编出一个用途。

### 4.3 拼错的占位符必须能检出

`PromptRenderer.FindUnknownPlaceholders` 在 UI 保存 prompt 时给出警告。

理由很实际：用户手打 `{{CATEGORY}}`（少个 S）不会报错，只会让那段文字**原样进 prompt**，模型收到一个字面量 `{{CATEGORY}}`，然后归类质量莫名下降。这种问题极难排查，早点告警便宜得多。

---

## 5. Schema 锁死在代码

`ExtractionSchema.Json` 在代码里，**不可由 UI 编辑**（ADR-007）。切口是刻意的：

| | 是什么 | 可变性 |
|---|---|---|
| prompt | "怎么问" | UI 可编辑，频繁调优 |
| schema | "答案长什么样" | 代码，必须稳定 |

若 schema 可编辑：一个笔误就让反序列化炸掉、整条管线停摆；更糟的是历史 `RawJson` 结构不一致，**「试跑 diff」失去可比性**。

### 5.1 strict 模式的要求

OpenAI 的 `strict: true` 要求：
- 每个 object 都有 `additionalProperties: false`
- **所有属性都必须列进 `required`**——可选字段用 nullable 类型表达（`["string", "null"]`），不是从 required 里省略

### 5.2 `category_name` 必须服务端校验

模型返回的类目名要校验命中现有 `Category`；不命中则落 `PendingReview` + `NeedsInfo`。

**不允许模型凭空造类目**，否则类目表会被污染成一堆同义词（"硬件"/"硬件设备"/"电子设备"），按类目分组的汇总就失去意义。

### 5.3 `questions_for_user` 不是装饰

prompt 明确要求：**与其猜，不如把问题写进 `questions_for_user` 并调低 `confidence`**。

模型说"我不确定"比它默默填一个错值有价值得多。CLI 的输出会把这些问题显示出来。

---

## 6. 失败处理：不抛异常

抽取调用在后台队列里跑，**一张票失败不该让整批停下**。所以 `ExtractAsync` 失败时返回带 `Error` 的 `ExtractionOutcome`，而不是抛异常。

### 6.1 两个实测发现的健壮性 bug

这两个都是单测抓出来的，都会让后台队列因一份坏文件整批停下：

**(a) `SKBitmap.Decode` 对无法识别的字节会抛，不是返回 null。**

抛的是 `ArgumentNullException`（Skia 内部找不到 codec）。所以 `if (bitmap is null)` 这种检查**完全不够**，必须 try/catch。HEIC 在某些平台缺 codec 就会走到这里。

**(b) `PDFtoImage` 对损坏/加密的 PDF 抛 `PdfInvalidFormatException`。**

`PdfPig` 也会抛。两处都要兜。

### 6.2 不可读时不调模型

既抽不出文字、也栅格化不了 → `PreparedInput.Unreadable(note)`，抽取服务**直接返回失败而不调用模型**。

没有内容可看，调用只会浪费一次 token 换回一句"我读不出来"。原件已经在 `store/` 里，条目进人工复核由人去打开看。

---

## 7. 成本核算

### 7.1 单价表配置在 `appsettings.json`

```json
"OpenAI": {
  "Pricing": {
    "gpt-5.6-luna": { "InputPerMillion": 0.20, "CachedInputPerMillion": 0.02, "OutputPerMillion": 1.20 }
  }
}
```

### 7.2 表里没有就留空，不猜

`ExtractionResult.CostUsd` 在单价表缺失时为 `null`。

**一个错的成本数字比没有数字更糟——它会被当真，然后基于它做容量决策。**

### 7.3 缓存命中单独计价

`ModelPricing.CachedInputPerMillion` 与 `InputPerMillion` 分开配置（Luna 是 $0.02 vs $0.20，差 10 倍）。

**理由**：本系统的 prompt 有一大段稳定前缀（公司画像 + 抽取规则 + 类目列表），会被自动缓存命中。实测约 1100/3255 个 input token 命中缓存。若按普通单价算，成本会被系统性高估。

### 7.4 实测每张成本

| Model | 每张 | 每 1000 张 |
|---|---|---|
| `gpt-5.6-luna` | $0.00132 | $1.32 |
| `gpt-5.4` | $0.00921 | $9.21 |
| `gpt-5.6-terra` | $0.01224 | $12.24 |

按每年几百张票，Luna 的年成本约 **$0.40**。见 [04-adr.md](04-adr.md) ADR-019。

`bakeoff` 的汇总同时给「每张」和「每 1000 张」两个刻度：前者判断单次调用贵不贵，后者判断年度支出量级 —— 后者才能让人确认"成本不是变量"，而不是靠猜。

### 7.5 `UsedVision` 字段的实际用途

它让你能**验证双路策略真的生效**。文字型 PDF 应当 `UsedVision = false`；如果某天它被悄悄降级到 vision（比如 PdfPig 升级后行为变化），成本会翻十倍而功能表面上毫无变化。有这个字段才能发现。

---

## 8. CLI：变更的安全网

```bash
tax-helper models [关键词]        # 列出账号可用 model id
tax-helper prompt                 # 打印当前生效 prompt（已注入真实类目）
tax-helper extract <文件> --note "备注" [--model <id>]
tax-helper bakeoff --files f1,f2 --models m1,m2
```

### 8.1 为什么 CLI 必须用生产那一份 prompt

`bakeoff` 和 `extract` 都从**数据库取 active 的 prompt** 并注入真实类目。

如果 CLI 用一份自己写的 prompt 去测，测出来的结论对生产没有参考价值。**bakeoff 的全部意义在于测的是真实那一份。**

同理，`TaxHelper.Tools` 的 `appsettings.json` 是**链接** `TaxHelper.Api` 的那一份，不是复制。复制会导致改了一处忘了另一处，而两边 Model / 阈值不一致极难发现。

### 8.2 什么时候必须跑 bakeoff

- 改了 prompt
- 换了 model
- 升级了 PdfPig / SkiaSharp / OpenAI SDK

**没有这一步，调 prompt 就是闭眼开车**——你不知道改动是变好还是变差。

Step 8 会把这个能力搬进 UI（「试跑 diff」），Step 11 会把几张典型票据固化成回归基线。

---

## 9. Prompt 版本治理

见 [01-domain-model.md](01-domain-model.md) §5。要点：

- 编辑 = **新增版本行，永不覆盖**
- `(Key, Version)` 唯一索引
- `Key` 上的**部分唯一索引**（`WHERE is_active`）保证同一 Key 只有一条生效版本，避免"激活新版本时忘记停用旧版本"的竞态
- `ExtractionResult.PromptTemplateId` 指向具体版本，所以能回答"这条账是哪版 prompt 抽的"

`PromptTemplate.Note` 应当写**为什么改**，不是改了什么——后者 diff 能看出来。
