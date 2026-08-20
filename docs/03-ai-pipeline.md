# AI 管线

> **状态**：本文档在 **Step 4（OCR 管线）** 落地。
>
> 届时记录：双路抽取（PDF 文本路 vs 图片 vision 路）的判据与实测依据、prompt 占位符契约（`{{CATEGORIES}}` / `{{COMPANY_PROFILE}}` / `{{TODAY}}` / `{{USER_NOTE}}`）、JSON schema 锁定的理由、token 成本模型。
> Step 8 追加 prompt 版本治理与「试跑 diff」。
>
> 已确定的背景：
> - 单次调用而非两阶段 → [04-adr.md](04-adr.md) ADR-004
> - schema 锁死 / prompt 开放 → ADR-007
> - 类目运行时注入 → ADR-008
> - 图片缩放用 SkiaSharp，含实测压缩数据 → ADR-013
