using System;
using System.Collections.Generic;
using System.Globalization;

namespace AdManagerPro.Core.Backup;

public enum BackupType
{
    Full,
    Incremental
}

public enum BackupConflictPolicy
{
    Overwrite,
    Skip,
    Rename
}

public class BackupMetadata
{
    public string Id { get; set; } = "";
    public string FileName { get; set; } = "";
    public string FilePath { get; set; } = "";
    public string CreatedAtUtc { get; set; } = "";
    public string ScanStartUtc { get; set; } = "";
    public string TargetOu { get; set; } = "";
    public string BackupType { get; set; } = "Full";
    public string? ParentBackupId { get; set; }
    public int ObjectCount { get; set; }
    public int DeletedCount { get; set; }
    public string LastWhenChanged { get; set; } = "";
    public string Status { get; set; } = "Success";
    public string ErrorMessage { get; set; } = "";
    public string Operator { get; set; } = "";
    public bool Simulated { get; set; }
}

public class BackupRestoreRecord
{
    public string Id { get; set; } = "";
    public string BackupId { get; set; } = "";
    public string RestoredAtUtc { get; set; } = "";
    public string TargetOu { get; set; } = "";
    public string ConflictPolicy { get; set; } = "";
    public int SuccessCount { get; set; }
    public int FailCount { get; set; }
    public int SkippedCount { get; set; }
    public bool Simulated { get; set; }
    public string Status { get; set; } = "";
    public string Detail { get; set; } = "";

    public string RestoredAtLocal
    {
        get
        {
            if (DateTime.TryParse(RestoredAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt))
                return dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
            return RestoredAtUtc;
        }
    }

    public string SimulatedText => Simulated ? "是" : "否";
}

public class BackupOptions
{
    public BackupType Type { get; set; } = BackupType.Full;
    public string TargetOu { get; set; } = "";
    public string Operator { get; set; } = "";
}

public class BackupCompareItem
{
    public string SourceDn { get; set; } = "";
    public string Dn { get; set; } = "";
    public string Name { get; set; } = "";
    public string ObjectClass { get; set; } = "";
    public string Status { get; set; } = "";
    public string DifferenceDetail { get; set; } = "";
    public List<string> DiffAttributes { get; set; } = new();
    public bool IsDeletedObject { get; set; }
    public string TombstoneDn { get; set; } = "";
    public string Guid { get; set; } = "";
    public string SamAccountName { get; set; } = "";
}

public class BackupCompareReport
{
    public List<BackupCompareItem> Items { get; set; } = new();
    public int TotalCount { get; set; }
    public int NewCount { get; set; }
    public int TombstoneCount { get; set; }
    public int DiffCount { get; set; }
    public int SameCount { get; set; }
    public string Summary { get; set; } = "";
}

public class RestoreOptions
{
    public BackupConflictPolicy ConflictPolicy { get; set; } = BackupConflictPolicy.Overwrite;
    public bool RestoreOnlyDifferences { get; set; } = true;
    public bool RestoreObjectLocation { get; set; } = false;
    public bool Simulate { get; set; } = false;
    public bool UseLdaps { get; set; } = true;
    public string RestoreTargetOu { get; set; } = "";
}

public class RestoreDetail
{
    public string Dn { get; set; } = "";
    public string Name { get; set; } = "";
    public string Status { get; set; } = "";
    public string Message { get; set; } = "";
}

public class RestoreReport
{
    public int SuccessCount { get; set; }
    public int FailCount { get; set; }
    public int SkippedCount { get; set; }
    public bool Simulated { get; set; }
    public int CreatedUsersWithRandomPassword { get; set; }
    public List<RestoreDetail> Details { get; set; } = new();
    public string Summary { get; set; } = "";
}

public class BackupDashboardStats
{
    public DateTime? LastBackupUtc { get; set; }
    public int LastObjectCount { get; set; }
    public string LastStatus { get; set; } = "";
    public int FailedCount { get; set; }
    public int RestoreCount { get; set; }
    public DateTime? LastRestoreUtc { get; set; }
}