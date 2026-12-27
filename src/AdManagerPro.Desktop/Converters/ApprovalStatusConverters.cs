using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using AdManagerPro.Core.Operations;

namespace AdManagerPro.Desktop.Converters;

public class ApprovalStatusToTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is ApprovalStatus status)
        {
            return status switch
            {
                ApprovalStatus.Pending => "待审批",
                ApprovalStatus.Approved => "已批准",
                ApprovalStatus.Rejected => "已拒绝",
                ApprovalStatus.Executed => "已执行",
                ApprovalStatus.Failed => "失败",
                _ => status.ToString()
            };
        }
        return value?.ToString() ?? "";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

public class ApprovalStatusToColorConverter : IValueConverter
{
    private static readonly SolidColorBrush PendingBrush = new(Color.FromRgb(0xFF, 0xF4, 0xCE));
    private static readonly SolidColorBrush ApprovedBrush = new(Color.FromRgb(0xD4, 0xED, 0xDA));
    private static readonly SolidColorBrush ExecutedBrush = new(Color.FromRgb(0xC6, 0xEF, 0xCE));
    private static readonly SolidColorBrush FailedBrush = new(Color.FromRgb(0xF8, 0xD7, 0xDA));
    private static readonly SolidColorBrush RejectedBrush = new(Color.FromRgb(0xE2, 0xE3, 0xE5));
    private static readonly SolidColorBrush DefaultBrush = Brushes.Transparent;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is ApprovalStatus status)
        {
            return status switch
            {
                ApprovalStatus.Pending => PendingBrush,
                ApprovalStatus.Approved => ApprovedBrush,
                ApprovalStatus.Executed => ExecutedBrush,
                ApprovalStatus.Failed => FailedBrush,
                ApprovalStatus.Rejected => RejectedBrush,
                _ => DefaultBrush
            };
        }
        return DefaultBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}