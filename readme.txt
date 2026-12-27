本版本更新如下：
A（P0）重试不再重放写操作
AdManagerPro.Core/Domain/DomainSession.cs
新增会话级串行锁 _opGate（SemaphoreSlim(1,1)）：LdapConnection 不是线程安全的，同会话的请求现在串行执行（原来的“共享连接无锁”问题一并解决）。
ExecuteAsync<T>(同步 lambda) / ExecuteTaskAsync<T>(异步 lambda) 收口到私有 ExecuteCoreAsync<T>。
重试语义：只在建连阶段抛 LdapException 时丢连接重试一次（此时业务请求还没发出，无副作用）；
请求发出之后抛 LdapException 只 Serilog.Log.Warning + 丢弃连接 + throw，绝不重放。
新增 internal 构造函数（注入 connector），供单测绕开真实 LDAP；文件内加 [assembly: InternalsVisibleTo("AdManagerPro.Tests")]。
AdManagerPro.Core/Operations/OperationOrchestrator.cs
删除第二层重试（原来按消息子串 000004DC / successful bind 判断断线 → ReconnectAsync → 再执行一次 lambda，正是“写操作被重放”的来源）。
执行改走 session.ExecuteTaskAsync(conn => op.ExecuteAsync(conn, req, false, ct), ct)；dc = session.CurrentDc 在执行之后取。
AdManagerPro.Desktop/ViewModels/MainViewModel.Users.cs
ExecuteWithRetryAsync 改名 ExecuteReadAsync，去掉 catch 里的“重连后再执行一次 action”。它只服务两个只读查询（用户列表、锁定用户）；异常记日志后向上抛，由调用方 catch 更新 StatusText。写操作一律走 orchestrator。
B（P0）桌面端与服务端共用同一个 SQLite
新增 AdManagerPro.Core/Configuration/DbPaths.cs
统一路径：%ProgramData%\AdManagerPro\admanager.db（Environment.SpecialFolder.CommonApplicationData）；可用环境变量 ADMANAGERPRO_DB 覆盖。
Resolve()：首次启动时若公共目录没有库，而程序目录有旧库，则把 admanager.db 连 -wal / -shm 一起搬过去；任何一步失败只记 Warning 并退回旧路径（不会因路径问题起不来）。
AdManagerPro.Desktop/ViewModels/MainViewModel.cs：_dbPath = DbPaths.Resolve();
AdManagerPro.Service/Program.cs：var dbPath = DbPaths.Resolve();
提醒：迁移只在公共目录“还没有库”时发生一次；升级后请确认 %ProgramData%\AdManagerPro\ 的 ACL（默认继承 ProgramData 的 Users 写权限，通常没问题；若桌面端与服务的运行身份不同，请确保两者都能读写）。
C（P1）审批单去重
AdManagerPro.Core/Operations/ApprovalStore.cs 新增 FindPending(domainId, operationName, targetDn)：
SELECT * FROM approval_requests WHERE status=0 AND domain_id=$dom AND operation_name=$op AND target_dn=$dn ORDER BY requested_at DESC LIMIT 1
OperationOrchestrator：需要审批时先 FindPending，命中就复用，返回“该操作已有待审批请求 (ID: xxxx)，请到审批中心处理”，审计记“合并到已有待审批单”，不再每轮定时任务都新建一张 Pending 单；未命中才 Create。
新增 ShortId()，避免短 id 越界。
D（P1）桌面端 / 服务端共用同一份操作注册表
新增 AdManagerPro.Core/Operations/OperationRegistry.cs：OperationRegistry.CreateAll() 返回 25 个 IAdOperation（与桌面端原来手工列的 25 个一致：用户 13、组 2、报表 1、OU/站点/子网 3、计算机 4、GPO 2）。
MainViewModel.cs 的 new IAdOperation[] { ... }（原来 25 个一行挤在一起）→ OperationRegistry.CreateAll()。
AdManagerPro.Service/Program.cs：删掉零散的 5 个 AddSingleton<IAdOperation, ...>()，改为 OperationRegistry.CreateAll()；保留 AddSingleton<ReportMailSender>()；顺手把 cron 注释改成“每分钟扫描一次启用的任务（任务自身按 CronExpression 判断到点）”，与 0 * * * * ? 一致。
删除重复类 AdManagerPro.Core/Operations/Computer/MoveComputerOperation.cs（命名空间 ...Operations.Computer，和根命名空间里的 MoveComputerOperation 同名 "MoveComputer"，注册表会因重复键抛异常，且 Desktop/Service 从来没引用过 .Computer 命名空间 → 死代码）。
备注：AdManagerPro.Core/Tools/StaleObjects/StaleCleanupOperation.cs（Name="StaleCleanup"）仍未进注册表 —— 它此前也没有任何地方注册，本次不扩大授权面；需要的话再加一行。
E（P1）36+ 处空 catch 全部补日志
共处理 39 处（36 处块状/单行 catch {} + BackupService.cs 里 1 处“只有注释的空 catch” + NativeDiagnosticService.cs 2 处杀进程）。
统一写成：
catch (Exception ex)
{
    Serilog.Log.Warning(ex, "…");
}

级别选择：查询/加载失败用 Error，尽力而为的清理、UI 刷新、杀进程、解锁密码失败用 Warning；App.xaml.cs 的 LogSetup.Init 失败时 Serilog 还是静默 Logger，改用 System.Diagnostics.Debug.WriteLine 记录。
同时把原来的一行 try { … } catch { } 展开成多行（符合项目“拒绝单行压缩代码”的约定）。
涉及文件：见下方清单（MainViewModel.Approval/Backup/Computers/Connection/Groups/Health/MailAutomation.cs、MainViewModel.cs、App.xaml.cs、MainWindow.xaml.cs、ComplianceService.cs(5)、BackupCompareRestoreService.cs(4)、BackupService.cs(3)、NativeDiagnosticService.cs(3)、GpoBackupService.cs、ReportMailOperation.cs、ConnectivityDiagnostics.cs、ThreatDetectionService.cs、DcSelector.cs、SiteResolver.cs）。
F（P2）死代码清理
删除 AdManagerPro.Core/Operations/ApprovalGate.cs（重写 Orchestrator 后已无任何引用：IsApproved 从没被调用）。
删除 AdManagerPro.Core/Operations/ApprovalService.cs 的 Submit(...)（从没被调用；审批单现在只由 Orchestrator 创建）。
OperationOrchestrator.Approval 属性（ApprovalGate 类型）已移除；RequireApproval 变成普通自读写属性，MainViewModel.Approval.cs 与既有测试按原样可用。
G（P2）会话串联行锁
见 A：DomainSession._opGate（SemaphoreSlim(1,1)），Dispose 里一并释放。
H（P2）补测试（+13 个用例，总 43）
新增 AdManagerPro.Tests/DomainSessionTests.cs（4）
请求发出后抛 LdapException → action 只调用 1 次（不重放）、连接被丢弃、下次调用重新建连
建连失败一次 → 自动重试一次并成功
建连连续失败两次 → 抛 LdapException（只重试 1 次）
5 个并发调用被串行化（最大并发 = 1）
新增 AdManagerPro.Tests/OperationRegistryTests.cs（2）：注册表 Name 不重复；覆盖 ResetPassword/CreateUser/MoveUser/MoveComputer/ReportMail/GpoBackup/UnlockUser 且 ≥25 个
新增 AdManagerPro.Tests/DbPathsTests.cs（2）：环境变量覆盖生效；默认路径以 AdManagerPro/admanager.db 结尾
ApprovalStoreTests.cs +3：FindPending 命中 / 忽略非 Pending / 三个键必须同时匹配
OperationOrchestratorTests.cs +1：RequireApproval 连续两次只生成 1 张 Pending 单，第二次返回“已有待审批”，FakeOperation 一次都没执行
变更文件清单（33 个，另有 2 个删除）
新增（5）：Core/Configuration/DbPaths.cs、Core/Operations/OperationRegistry.cs、
Tests/DomainSessionTests.cs、Tests/OperationRegistryTests.cs、Tests/DbPathsTests.cs

修改（28）：
Core：Domain/DomainSession.cs、Domain/DcSelector.cs、Domain/SiteResolver.cs、Operations/OperationOrchestrator.cs、
Operations/ApprovalStore.cs、Operations/ApprovalService.cs、Operations/ReportMailOperation.cs、Backup/BackupService.cs、
Backup/BackupCompareRestoreService.cs、Backup/GpoBackupService.cs、Compliance/ComplianceService.cs、
Diagnostics/ConnectivityDiagnostics.cs、Diagnostics/NativeDiagnosticService.cs、ThreatDetection/ThreatDetectionService.cs
Desktop：App.xaml.cs、MainWindow.xaml.cs、ViewModels/MainViewModel.cs、MainViewModel.Users.cs、MainViewModel.Approval.cs、
MainViewModel.Backup.cs、MainViewModel.Computers.cs、MainViewModel.Connection.cs、MainViewModel.Groups.cs、
MainViewModel.Health.cs、MainViewModel.MailAutomation.cs
Service：Program.cs
Tests：ApprovalStoreTests.cs、OperationOrchestratorTests.cs

删除（2）：Core/Operations/ApprovalGate.cs、Core/Operations/Computer/MoveComputerOperation.cs