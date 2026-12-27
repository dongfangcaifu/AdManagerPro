using System.Collections.Generic;
using AdManagerPro.Core.Operations.Group;
using AdManagerPro.Core.Operations.Restore;
using AdManagerPro.Core.Operations.User;
using AdManagerPro.Core.Tools.Reporting;
using AdManagerPro.Core.Tools.StaleObjects;

namespace AdManagerPro.Core.Operations;

/// <summary>
/// 可经 OperationOrchestrator 执行的操作注册表。
/// 桌面端与服务端共用这一份清单，避免两边各自维护后集合漂移
/// （曾经服务端只注册了 5 个操作，自动化任务配其它操作一律「未知操作」）。
/// </summary>
public static class OperationRegistry
{
    /// <summary>创建全部操作实例。每个实例都是无状态的，可安全的按进程复用。</summary>
    public static IReadOnlyList<IAdOperation> CreateAll()
    {
        return new IAdOperation[]
        {
            // ---- 用户 ----
            new DisableUserOperation(),
            new EnableUserOperation(),
            new UnlockUserOperation(),
            new ResetPasswordOperation(),
            new CreateUserOperation(),
            new MoveUserOperation(),
            new ForcePasswordChangeOperation(),
            new SetPasswordNeverExpiresOperation(),
            new SetWorkstationsOperation(),
            new UpdateUserAttributesOperation(),
            new RestoreObjectOperation(),
            new ImportUserOperation(),
            new RestoreBackupObjectOperation(),

            // ---- 组 ----
            new ModifyGroupMemberOperation(),
            new CreateGroupOperation(),

            // ---- 报表 ----
            new ReportMailOperation(new ReportMailSender()),

            // ---- OU / 站点 / 子网 ----
            new CreateOuOperation(),
            new DeleteOuOperation(),
            new AddSubnetOperation(),

            // ---- 计算机 ----
            new DisableComputerOperation(),
            new EnableComputerOperation(),
            new MoveComputerOperation(),
            new CleanupInactiveComputerOperation(),

            // ---- GPO 备份 ----
            new GpoBackupOperation(),
            new GpoRestoreOperation(),

            // ---- 清理 / 恢复 ----
            new StaleCleanupOperation(),
            new ReanimateObjectOperation(),
            new RestoreFromSnapshotOperation()
        };
    }
}