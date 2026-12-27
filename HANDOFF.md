0. 一句话摘要

Windows 平台 WPF + Windows Service 双端 Active Directory 管理工具，.NET 8。所有写 AD 操作统一走 OperationOrchestrator（演练拦截 / 审批门禁 / 审计落库 / 会话串行锁 / 只重试建连不重放写请求）。当前仓库默认分支 master，最新状态：编译 0 错误、dotnet test 44 个测试全绿、桌面端可正常运行、图标已生效。下一步重点是死代码清理、审批参数脱敏、密码策略、占位恢复操作修正、GPO 桌面入口、健康结果持久化、补测试。
1. 仓库与全量读取方法（接手第一步）
仓库

    GitHub：https://github.com/dongfangcaifu/AdManagerPro

    默认分支：master（不是 main）

    最新提交：3c0cfe6（全量覆盖更新，约 368 files changed）

Raw 链接规则（重点）
text

https://raw.githubusercontent.com/dongfangcaifu/AdManagerPro/master/<相对路径>

示例：
text

https://raw.githubusercontent.com/dongfangcaifu/AdManagerPro/master/readme.txt
https://raw.githubusercontent.com/dongfangcaifu/AdManagerPro/master/src/AdManagerPro.Core/Operations/OperationOrchestrator.cs
https://raw.githubusercontent.com/dongfangcaifu/AdManagerPro/master/src/AdManagerPro.Desktop/ViewModels/MainViewModel.cs

也可以用：
text

https://github.com/dongfangcaifu/AdManagerPro/raw/master/<相对路径>
已知读取失败模式

    不要直接读 blob 页面（github.com/.../blob/...），页面渲染可能失败或被截断；用 raw。

    不要依赖对话里上传 .7z / .zip 二进制：会被转成乱码文本，无法解压。

    对话界面拒收 .zip；.7z 改 .txt 后也只是乱码，对代码审查无用。

    如果 raw 读取返回空/超时/截断，让用户直接贴文件内容，或按路径提供 raw 链接。

    仓库中 MainViewModel.Health.cs 等个别文件曾出现 raw 读取不稳定；读不到就让用户贴。

    大仓库不要一次拉 368 个文件。先读：

        readme.txt（最新变更清单）

        最新目录树.txt（raw 可读）

        src/AdManagerPro.Core/Operations/OperationRegistry.cs

        src/AdManagerPro.Core/Domain/DomainSession.cs

        src/AdManagerPro.Core/Operations/OperationOrchestrator.cs

        src/AdManagerPro.Core/Configuration/DbPaths.cs

        src/AdManagerPro.Desktop/ViewModels/MainViewModel.cs

        src/AdManagerPro.Desktop/ViewModels/MainViewModel.Users.cs

        src/AdManagerPro.Service/Program.cs

        各 .csproj

        再按任务读对应模块。

建议的批量读取顺序

    读 readme.txt、最新目录树.txt

    读四个 .csproj

    读 OperationRegistry.cs、DomainSession.cs、OperationOrchestrator.cs、DbPaths.cs

    读 Program.cs、MainViewModel.cs

    按模块读 MainViewModel.Users/Groups/Computers/Health/Compliance/Approval/Backup/MailAutomation/Connection.cs

    读对应 Core 服务（ComplianceService、NativeDiagnosticService、Backup*、ApprovalStore/Service 等）

    读 AdManagerPro.Tests 现有测试

如果文件读取失败，向用户索取：

    该文件 raw 链接

    或直接贴文件内容

    或贴 dotnet build / dotnet test 输出
	2. 项目架构
AdManagerPro/
├── AdManagerPro.sln
├── readme.txt
├── 最新目录树.txt
├── src/
│   ├── AdManagerPro.Core/          # 核心业务层
│   │   ├── Audit/                  # AuditLogStore、AuditMaintenanceService、DbBackupService
│   │   ├── Automation/             # AutomationTask、AutomationTaskStore
│   │   ├── Backup/                 # BackupModels、BackupMetadataStore、BackupService、BackupCompareRestoreService、AdBackupService、GpoBackupService
│   │   ├── Compliance/             # ComplianceService（含 AffectedAccounts，排除禁用账户）
│   │   ├── Configuration/          # DomainProfile、ProfileStore、MailProfile、DbPaths
│   │   ├── Diagnostics/            # ConnectivityDiagnostics、NativeDiagnosticService
│   │   ├── Domain/                 # DomainSessionManager、DomainSession、LdapConnectionFactory、DcSelector、SiteResolver
│   │   ├── Operations/             # IAdOperation、OperationRequest/Result、OperationRegistry、OperationOrchestrator、ApprovalStore/Service/Request
│   │   │   ├── User/               # Disable/Enable/Unlock/ResetPassword/Create/Move/...
│   │   │   ├── Group/              # ModifyGroupMember、CreateGroup
│   │   │   └── Restore/            # ReanimateObject、RestoreFromSnapshot（注意占位）
│   │   ├── Reports/                # ReportColumn、ReportExporter
│   │   ├── ThreatDetection/        # ThreatDetectionService
│   │   └── Tools/                  # BitLocker、DomainJoin、EmployeeId、PasswordExpiry、Reporting、StaleObjects
│   ├── AdManagerPro.Desktop/       # WPF 表现层
│   │   ├── Assets/adm.ico          # 程序/窗口图标（已生效）
│   │   ├── Converters/             # ApprovalStatusToText/Color
│   │   ├── ViewModels/             # MainViewModel + 分部类
│   │   └── MainWindow.xaml(.cs)
│   ├── AdManagerPro.Service/       # 后台服务层（Quartz）
│   │   ├── Jobs/                   # AutomationJob、UniversalJob
│   │   └── Program.cs
│   └── AdManagerPro.Tests/         # xUnit，当前 44 个测试
└── artifacts/
当前 UI 模块状态

    保留：连接设置、概览仪表板（含 FSMO）、目录树导航（子页：目录树、用户管理、分组管理、计算机管理）、域控健康（子页：DNS 健康、复制健康、修复建议、密码过期预警、僵尸清理、AD 回收站）、合规审计（子页：合规检查与审计日志、审批中心）、威胁检测、数据报表中心、备份与恢复、邮件/自动化。

    已删除：站点与拓扑、跨域管理、域控核对、高级工具、域控清理（内容已迁移）。

    审批中心已合并到合规审计。

    “DC 定位与端口”已移到连接设置右侧诊断表。

    FSMO 已移到概览仪表板。

    用户/分组/计算机管理已移到目录树导航子页。

核心机制

    DomainSession：会话级串行锁 _opGate；建连阶段可重试，请求发出后不重放写操作。

    OperationOrchestrator：未知操作审计、演练拦截、审批门禁（FindPending 去重）、真实执行走 session.ExecuteTaskAsync(conn => op.ExecuteAsync(conn, req, false, ct), ct)、审计成功/失败/异常/取消。

    OperationRegistry.CreateAll()：桌面端与服务端共用，当前已注册 28 个操作（含 StaleCleanup、ReanimateObject、RestoreFromSnapshot）。

    DbPaths.Resolve()：桌面端与服务端共用 %ProgramData%\AdManagerPro\admanager.db，支持 ADMANAGERPRO_DB 覆盖，首次迁移旧库及 -wal/-shm。

    审批：ApprovalStore + ApprovalService + MainViewModel.Approval.cs，RequireApproval 持久化到 SQLite。

    备份：LDAP 级全量/增量、墓碑检测、冲突策略（覆盖/跳过/重命名）、仅恢复差异属性、恢复历史、仪表板。

    健康检查：多 DC 并行、repadmin /showrepl /csv、dcdiag 子测试、w32tm、LDAP currentTime 时间偏差、修复建议；未加域会话动态跳过远程 dcdiag 子项，不是硬编码。

    合规：特权组、闲置账户、密码永不过期；数量和账户清单排除禁用账户；HTML 报告含“涉及账户”。

    批量：BatchOperationHelper（进度、取消、失败明细 CSV、批次 ID）。

    图标：Assets/adm.ico + ApplicationIcon + Resource + Window.Icon。

3. 开发规范与血泪经验

    所有写 AD 操作必须走 OperationOrchestrator，禁止 ViewModel 直接 conn.SendRequest(Modify/Add/Delete/ModifyDN)。只读查询可直接走 DomainSession.ExecuteAsync。

    禁止 catch { } 吞异常。必须 Serilog.Log.Error/Warning(ex, ...) 或 AddUiLog。当前全仓空 catch 已清为 0，后续不要新增。

    密码修改必须 LDAPS：unicodePwd 操作前检查 conn.SessionOptions.SecureSocketLayer；pwdLastSet 只允许 0 / -1，不要传具体时间戳。

    二进制属性（objectGUID / objectSid 等）必须按 byte[] 读取再转 Hex，不要 GetValues(typeof(string))。

    LDAP 过滤器必须转义：使用 LdapFilter.Escape。

    分页：搜索加 PageResultRequestControl(1000) 后必须循环读 cookie，不能只取第一页。

    重试语义：只重试建连阶段；业务请求发出后不重放。DomainSession 已实现，不要在 Orchestrator 层再加第二层重试。

    代码格式：大括号必须换行，拒绝单行压缩代码；保持与现有文件一致的分部类结构。

    ViewModel 分部类：MainViewModel.cs 只放模型、构造、公共方法、批量基础；各模块放 MainViewModel.*.cs，命令统一在构造函数通过 InitXxxCommands() 初始化。

    桌面端/服务端共享：数据库路径统一 DbPaths.Resolve()；操作注册统一 OperationRegistry.CreateAll()；不要再各写一份。

    GitHub raw 读取：用 master，不要 main；blob 页面不可靠。

    PowerShell 5.1：脚本不能使用 PS7 语法（??、三元、-Depth 等）；文件读写用 [System.IO.File] + UTF8Encoding($true)；XML 修改不要给 SDK-style csproj 引入 xmlns，否则 MSB4066。
	4. 当前已知遗留问题（按优先级）
P0 死代码清理

    MainViewModel.Connection.cs：LoadSitesAsync、LoadSiteSubnetsAsync、AddSubnetToSiteAsync、CompareDcsAsync、FetchFromSpecificDc 及对应命令/字段已无 UI 入口；LoadFsmoAsync 保留。

    MainViewModel.cs：AdSiteRecord、AdSubnetRecord、AdSiteLinkRecord、DcDiffRecord 仅服务已删模块。

    MainWindow.xaml 残留空注释（7/8/9/10/10.5/10.8）。

    HealthServices 集合在“DC 定位与端口”移走后应不再被写入，确认可删或留空。

    AddSubnetOperation 仍注册但无 UI 入口，暂时保留，后续决定是否恢复站点子网 UI。

P1 安全/正确性

    ApprovalStore.Create 把 Parameters 明文序列化进 SQLite，NewPassword/Pwd 明文落库。需要脱敏/DPAPI 加密或占位，批准执行时还原。

    ResetPasswordAsync 硬编码 111111Aa，且审计文案含明文。等待用户下一步指示是否要改为随机强密码或弹窗输入，UI 一次性展示，不写审计明文。

    RestoreFromSnapshotOperation 是占位实现，直接返回成功。应改为失败提示或接入 BackupRestoreService。

    ReanimateObjectOperation 用 ModifyRequest 改 distinguishedName，不是标准复活方式；应改为 isDeleted=FALSE + ModifyDNRequest（参考 BackupRestoreService.ReviveTombstone）。

    ApprovalStore.FindPending(domainId, operationName, targetDn) 去重键不包含参数，同目标不同参数会合并；需确认业务语义。

    AddMemberAsync / BatchAddMemberAsync 已在未找到对象时直接写 _auditStore.Append；RemoveMemberAsync 仍缺确认弹窗？——已加确认弹窗，验证过。后续注意不要回退。

    未加域会话远程 dcdiag 子项会被动态跳过；这是设计，不是 bug。发布后已加域环境会自动执行。
	P2 功能闭环

    GPO 备份/恢复桌面端入口缺失；GpoBackupOperation / GpoRestoreOperation 已注册，但桌面端无按钮。需要 GPMC（PowerShell GroupPolicy 模块）。

    健康检查结果未持久化；建议 health_history 表 + 仪表板最近一次/7 天趋势。

    审计日志自动归档调度缺失；AuditMaintenanceService 已有，可加 Quartz 任务。

    多域切换后仪表板/健康/合规/威胁/备份列表需清空或刷新，避免残留上一域数据。

    批量属性更新失败明细导出按钮在用户管理页需确认可达。

    ApprovalService.Submit 可能已成死代码（Orchestrator 自行创建审批单）；需确认后删除。
    目前审批人 = 申请人最小约束未做（当前都是 Environment.UserName）。等待用户下一步指示是否要改审批人 ≠ 申请人。

    DbPaths 迁移到 %ProgramData% 后，桌面端/服务端不同身份运行的目录权限需在部署时确认。

    GPO 操作在未安装 GPMC 的机器会返回明确失败并写审计，需在 UI/文档提示。
	P3 测试与发布

    建议补：

        ApprovalStoreTests.FindPending_ReusesPending / DifferentParameters

        DbPathsTests.Resolve_MigratesLegacyDb

        NativeDiagnosticServiceTests（ParseShowReplCsv、ParseShowReplText、AnalyzeDcdiag、时间偏差解析）

        ComplianceServiceTests（禁用账户过滤、AffectedAccounts）

        OperationRegistryCoverageTests.Registry_OperationNamesAreUnique

        DomainSessionTests（建连重试、请求发出后不重放）

    发布前：dotnet build 0 警告、dotnet test 全绿、单文件发布验证图标、Service 日志有内容、%ProgramData%\AdManagerPro\admanager.db 权限。

    更新 readme.txt：DbPaths、OperationRegistry、健康检查原生工具、图标、已删除模块、GPO 依赖 GPMC、占位操作说明。
	5. 与用户协作方式（必须遵守）

    改代码规则：

        小改、容错率高 → 给一键 PowerShell 脚本（PS 5.1 兼容）。

        大改、容错率低 → 直接给完整覆盖代码。

        文件改动较大且容易误伤 → 先给脚本，脚本失败时附完整覆盖兜底。

    脚本要求：

        开头设置 $repoRoot（用户环境：D:\Program Files (x86)\AdManagerPro-deepseek\AdManagerPro）。

        必须备份到 backup_yyyyMMdd_HHmmss。

        优先完整覆盖关键文件，少用复杂正则；正则必须考虑多行、括号、中文。

        修改 csproj 时不要引入 xmlns；用字符串替换或完整覆盖。

        脚本末尾自动 dotnet build / dotnet test；失败提示备份路径。

        不要使用 PS7 语法。

    验证：每次改动后编译 + 测试；涉及 UI 的说明手动验证步骤。失败时让用户贴 dotnet build / dotnet test 完整输出。

    不要盲改：读不到文件就让用户贴内容或 raw 链接；不要靠猜测改签名。

    不写死环境：域控、账号、密码、本机是否加域都必须运行时检测；不要把用户环境硬编码进程序。

    不要泄露/记录明文密码：审计、审批、日志、HTML 报告都不能出现密码明文。

    测试域：用户使用 iauto.com 与单标签 storm 域；账号密码由用户提供，不写入仓库/文档。单标签域无 SRV，需手动首选 DC，连接后从 AD 内部枚举全部 DC。
	6. 常用命令
powershell

# 编译
dotnet build AdManagerPro.sln -c Debug

# 测试
dotnet test src\AdManagerPro.Tests\AdManagerPro.Tests.csproj -c Debug --nologo

# 运行桌面端
dotnet run --project src\AdManagerPro.Desktop\AdManagerPro.Desktop.csproj

# 单文件发布
dotnet publish src/AdManagerPro.Desktop -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true

# 全仓空 catch 检查
Get-ChildItem -Path src -Recurse -Filter *.cs |
  Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' } |
  Select-String -Pattern 'catch\s*\{\s*\}'
7. 需要向用户索要的文件（按当前下一步）

    src/AdManagerPro.Core/Operations/ApprovalStore.cs（审批参数脱敏/去重）

    src/AdManagerPro.Core/Operations/ApprovalService.cs（确认 Submit 死代码）

    src/AdManagerPro.Desktop/ViewModels/MainViewModel.Backup.cs（GPO 桌面入口）

    src/AdManagerPro.Core/Backup/BackupRestoreService.cs（复活逻辑参考）

    src/AdManagerPro.Service/Program.cs + Jobs/（自动归档调度）

    src/AdManagerPro.Tests/ 目录文件列表（补测试）

    如 raw 读取失败：对应文件 raw 链接或直接贴内容

8. 交接检查清单

    □

    用 raw 读到 readme.txt、OperationRegistry.cs、DomainSession.cs、OperationOrchestrator.cs、DbPaths.cs、MainViewModel.cs
    □

    本地 dotnet build 成功、dotnet test 44 全绿
    □

    确认当前 UI Tab 与子页结构（无站点与拓扑/跨域管理/域控核对/高级工具/域控清理）
    □

    确认 Assets/adm.ico 存在且 csproj/XAML 图标配置存在
    □

    读完本交接文档的“开发规范与血泪经验”
    □

    与用户确认下一步优先级（建议先 P0 死代码清理）

9. 给接手者的第一句话建议

“我已读完 HANDOFF.md 和关键文件，当前编译/测试基线是 44 全绿。下一步建议先做 P0 死代码清理（不需要你补文件），给一键脚本并自动编译验证；然后再做 P1 审批参数脱敏/密码策略/GPO 桌面入口。请确认是否按此顺序推进。”

	