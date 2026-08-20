# tax-helper

ES Software Pty Ltd 的公司支出/收入记账系统。票据丢进来或拍张照 + 一句话 → OCR 抽取 → 归类 → 确认 → 导出 Excel 交会计师。

**设计文档在 [`docs/`](docs/README.md)** —— 维护和扩展请以文档为依据，不要读代码反推设计意图。

> 本系统**不做税法判断**，不判断某笔支出能否抵扣。它整理数据，风险判断由会计师做。原因见 [ADR-005](docs/04-adr.md#adr-005--不做税法判断层--最重要的一条决定)。

## 环境要求

| 组件 | 版本 | 本机状态 |
|---|---|---|
| .NET SDK | 10.0.x (LTS) | ✅ 10.0.302 |
| Node.js | 20+ | ✅ 24.14.0 |
| Docker Desktop | 任意近期版本 | 需手动启动 |

## 首次配置

```powershell
# 1. 数据库环境变量
Copy-Item .env.example .env
#    编辑 .env，把 POSTGRES_PASSWORD 改成你的本地密码

# 2. 启动数据库
docker compose up -d

# 3. 录入密钥（存在 %APPDATA%\Microsoft\UserSecrets\，不在仓库里）
dotnet user-secrets set "ConnectionStrings:Default" "Host=localhost;Port=5433;Database=taxhelper;Username=taxhelper;Password=<你在 .env 里设的密码>" --project src\TaxHelper.Api
dotnet user-secrets set "OpenAI:ApiKey" "<你的 OpenAI key>" --project src\TaxHelper.Api

# 4. appsettings.json 里的 OpenAI:Model 需填写
#    填之前先调 GET /v1/models 确认当前可用的 model id，不要凭记忆写
```

> ⚠️ **密钥绝不写进 `appsettings.json`**。本仓库有 GitHub remote，密钥一旦 commit 就必须视为泄露并轮换。`user-secrets` 存储位置在仓库之外，从机制上避免这个问题。

## 日常运行

```powershell
docker compose up -d                                  # 数据库
dotnet build                                          # 编译
dotnet test                                           # 单测（校验器不依赖 AI，应全绿）
dotnet run --project src\TaxHelper.Api                # 后端 → http://localhost:5080
cd src\web; npm run dev                               # 前端 → http://localhost:5173
```

健康检查：`http://localhost:5080/health` —— 会报告密钥是否已配置。

### 手机访问

后端和前端都监听 `0.0.0.0`。手机连同一 WiFi，浏览器打开 `http://<本机局域网IP>:5173`。

需要把该 IP 加进 `appsettings.json` 的 `Cors:AllowedOrigins`。

上传用 `<input type="file" capture>` 调系统相机，**不用 `getUserMedia`** —— 后者要求 secure context，局域网 HTTP 下不可用，会逼你去配证书。

## 解决方案结构

```
src/
  TaxHelper.Domain       实体与枚举。零依赖，其余项目都指向它
  TaxHelper.Data         AppDbContext、Migrations、Seed
  TaxHelper.Storage      IFileStore（内容寻址，SHA-256）→ 未来换 BlobFileStore
  TaxHelper.Validation   业务规则校验器。纯 C#，零 AI 依赖，可完整单测
  TaxHelper.Ai           OCR 抽取、prompt 渲染、JSON schema（schema 锁死在代码）
  TaxHelper.Export       ClosedXML 多 sheet 隔离导出
  TaxHelper.Api          Minimal API + 后台处理队列
  TaxHelper.Tools        CLI：历史票据扫描、旧 docx 记账本导入
  web/                   React + Vite + TS
tests/
  TaxHelper.Tests.Unit   校验器、GST 算术、ABN 校验位、财年推导
```

依赖方向单向：`Api` → 各功能库 → `Domain`。`Validation` 不依赖 `Ai`，因此校验逻辑可以在不调用任何 API 的情况下完整测试。

## 数据目录（均已 gitignore）

| 目录 | 用途 |
|---|---|
| `store/` | 票据原件，按 SHA-256 内容寻址 |
| `_inbox/` | 投递目录，watcher 监听 |
| `_processed/` | 已处理归档，按财年分 |
| `exports/` | 导出的 Excel |

票据含私人信息且体积大，不入库。备份靠 OneDrive 或手工拷贝。
