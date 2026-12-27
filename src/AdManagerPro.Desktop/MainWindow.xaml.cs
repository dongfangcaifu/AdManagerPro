using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AdManagerPro.Core.Configuration;
using AdManagerPro.Desktop.ViewModels;
using Microsoft.Win32;

namespace AdManagerPro.Desktop;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;

    public MainWindow()
    {
        InitializeComponent();
        _vm = new MainViewModel();
        DataContext = _vm;
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e) { if (sender is PasswordBox pb) _vm.Password = pb.Password; }
    private void OnSmtpPasswordChanged(object sender, RoutedEventArgs e) { if (sender is PasswordBox pb) _vm.SmtpPwd = pb.Password; }
    private void OnProfileSelected(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox cb && cb.SelectedItem is DomainProfile profile)
        {
            _vm.DomainDns = profile.DomainDns;
            _vm.Username = profile.Username;
            _vm.UseLdaps = profile.UseLdaps;
            try
            {
                var pwd = ProfileStore.Unprotect(profile.EncryptedPassword);
                PwdBox.Password = pwd;
                _vm.Password = pwd;
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "解密已保存的密码失败 profileId={ProfileId}", profile.Id);
            }
        }
    }
    private void OnUserSelectionChanged(object sender, SelectionChangedEventArgs e) { if (sender is DataGrid grid) _vm.SelectedUsersList = grid.SelectedItems.Cast<UiUserRecord>().ToList(); }
    private void OnComputerSelectionChanged(object sender, SelectionChangedEventArgs e) { if (sender is DataGrid grid) _vm.SelectedComputersList = grid.SelectedItems.Cast<UiComputerRecord>().ToList(); }
    
    private async void OnTreeSelected(object sender, RoutedPropertyChangedEventArgs<object> e) 
    { 
        if (e.NewValue is AdOrgUnitNode node) 
        {
            await _vm.SetSelectedOuNode(node); 
        }
    }

    private async void OnObjectDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGrid grid && grid.SelectedItem != null)
        {
            string? dn = grid.SelectedItem switch
            {
                UiUserRecord u => u.Dn,
                UiComputerRecord c => c.Dn,
                UiMemberRecord m => m.Dn,
                AdObjectNode o => o.Dn,
                _ => null
            };
            if (!string.IsNullOrEmpty(dn)) await _vm.ShowObjectPropertiesAsync(dn);
        }
    }

    private async void OnRunReportClick(object sender, RoutedEventArgs e)
    {
        var objType = (ReportObjectType.SelectedItem as ComboBoxItem)?.Content.ToString()?.Split(' ')[0] ?? "user";
        var filter = string.IsNullOrWhiteSpace(ReportFilter.Text) ? "" : ReportFilter.Text;
        var selectedAttrs = _vm.AvailableReportAttributes.Where(a => a.IsSelected).Select(a => a.LdapAttribute).ToList();
        
        if (selectedAttrs.Count == 0) { MessageBox.Show("请至少勾选一个属性"); return; }
        await _vm.RunReportAsync(objType, filter, selectedAttrs);
    }

    private void OnExportReportClick(object sender, RoutedEventArgs e) { _vm.ExportReport(); }

    

    private async void OnBatchUpdateAttributesClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Excel文件|*.xlsx" };
        if (dialog.ShowDialog() != true) return;
        await _vm.BatchUpdateAttributesAsync(dialog.FileName);
    }

    // 新建用户弹窗
        private async void OnCreateUserClick(object sender, RoutedEventArgs e)
    {
        if (_vm.SelectedOuNode == null) { MessageBox.Show("请先在左侧选中一个 OU 节点"); return; }

        var win = new Window
        {
            Title = $"在 {_vm.SelectedOuNode.Name} 下新建用户",
            Width = 400,
            Height = 620, // 增加高度以容纳新属性
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ResizeMode = ResizeMode.NoResize
        };

        var grid = new Grid { Margin = new Thickness(15) };
        for (int i = 0; i < 25; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        
        void AddLabel(string text, int row) { var tb = new TextBlock { Text = text, Margin = new Thickness(0, 8, 0, 3) }; Grid.SetRow(tb, row); grid.Children.Add(tb); }
        void AddTextBox(System.Windows.Controls.Control ctrl, int row) { ctrl.Margin = new Thickness(0, 0, 0, 5); Grid.SetRow(ctrl, row); grid.Children.Add(ctrl); }

        AddLabel("姓 (sn):", 0); var txtSn = new TextBox(); AddTextBox(txtSn, 1);
        AddLabel("名 (givenName):", 2); var txtGiven = new TextBox(); AddTextBox(txtGiven, 3);
        AddLabel("用户登录名 (sAMAccountName):", 4); var txtSam = new TextBox(); AddTextBox(txtSam, 5);
        AddLabel("密码:", 6); var txtPwd = new PasswordBox(); AddTextBox(txtPwd, 7);
        AddLabel("确认密码:", 8); var txtPwd2 = new PasswordBox(); AddTextBox(txtPwd2, 9);
        
        // 新增字段
        AddLabel("描述 (description):", 10); var txtDesc = new TextBox(); AddTextBox(txtDesc, 11);
        AddLabel("邮箱 (mail):", 12); var txtMail = new TextBox(); AddTextBox(txtMail, 13);
        AddLabel("工号 (employeeID):", 14); var txtEmpId = new TextBox(); AddTextBox(txtEmpId, 15);

        var chkMustChange = new CheckBox { Content = "用户下次登录时必须更改密码", Margin = new Thickness(0, 5, 0, 0) };
        Grid.SetRow(chkMustChange, 16); grid.Children.Add(chkMustChange);

        var chkNeverExpires = new CheckBox { Content = "密码永不过期", Margin = new Thickness(0, 5, 0, 0) };
        Grid.SetRow(chkNeverExpires, 17); grid.Children.Add(chkNeverExpires);

        var chkCantChange = new CheckBox { Content = "用户不能更改密码", Margin = new Thickness(0, 5, 0, 0) };
        Grid.SetRow(chkCantChange, 18); grid.Children.Add(chkCantChange);

        var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        var btnOk = new Button { Content = "确定", Width = 80, Height = 30, Margin = new Thickness(0, 0, 10, 0) };
        var btnCancel = new Button { Content = "取消", Width = 80, Height = 30 };
        
        btnOk.Click += async (s, args) =>
        {
            if (string.IsNullOrWhiteSpace(txtSn.Text) || string.IsNullOrWhiteSpace(txtGiven.Text) || string.IsNullOrWhiteSpace(txtSam.Text))
            {
                MessageBox.Show("姓、名、用户登录名不能为空"); return;
            }
            if (txtPwd.Password != txtPwd2.Password)
            {
                MessageBox.Show("两次输入的密码不一致"); return;
            }
            win.Close();
            // 传入新增的 3 个参数：描述、邮箱、工号
            await _vm.CreateUserInOuAsync(_vm.SelectedOuNode, txtSn.Text.Trim(), txtGiven.Text.Trim(), txtSam.Text.Trim(), txtPwd.Password, chkMustChange.IsChecked == true, chkNeverExpires.IsChecked == true, chkCantChange.IsChecked == true, txtDesc.Text.Trim(), txtMail.Text.Trim(), txtEmpId.Text.Trim());
        };
        btnCancel.Click += (s, args) => win.Close();
        btnPanel.Children.Add(btnOk);
        btnPanel.Children.Add(btnCancel);
        Grid.SetRow(btnPanel, 19);
        grid.Children.Add(btnPanel);

        win.Content = grid;
        win.ShowDialog();
    }


    // 新建组弹窗
    private async void OnCreateGroupClick(object sender, RoutedEventArgs e)
    {
        if (_vm.SelectedOuNode == null) { MessageBox.Show("请先在左侧选中一个 OU 节点"); return; }

        var win = new Window
        {
            Title = $"在 {_vm.SelectedOuNode.Name} 下新建组",
            Width = 400,
            Height = 280,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ResizeMode = ResizeMode.NoResize
        };

        var grid = new Grid { Margin = new Thickness(15) };
        for (int i = 0; i < 6; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        
        void AddLabel(string text, int row) { var tb = new TextBlock { Text = text, Margin = new Thickness(0, 8, 0, 3) }; Grid.SetRow(tb, row); grid.Children.Add(tb); }
        void AddTextBox(TextBox tb, int row) { tb.Margin = new Thickness(0, 0, 0, 5); Grid.SetRow(tb, row); grid.Children.Add(tb); }

        AddLabel("组名 (CN 与 sAMAccountName):", 0);
        var txtName = new TextBox();
        AddTextBox(txtName, 1);

        AddLabel("组作用域: 全局", 2);
        AddLabel("组类型: 安全组", 3);

        var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        var btnOk = new Button { Content = "确定", Width = 80, Height = 30, Margin = new Thickness(0, 0, 10, 0) };
        var btnCancel = new Button { Content = "取消", Width = 80, Height = 30 };
        
        btnOk.Click += async (s, args) =>
        {
            if (string.IsNullOrWhiteSpace(txtName.Text))
            {
                MessageBox.Show("组名不能为空"); return;
            }
            win.Close();
            await _vm.CreateGroupInOuAsync(_vm.SelectedOuNode, txtName.Text.Trim());
        };
        btnCancel.Click += (s, args) => win.Close();
        btnPanel.Children.Add(btnOk);
        btnPanel.Children.Add(btnCancel);
        Grid.SetRow(btnPanel, 4);
        grid.Children.Add(btnPanel);

        win.Content = grid;
        win.ShowDialog();
    }

    // 编辑用户属性弹窗
    private async void OnEditUserAttributesClick(object sender, RoutedEventArgs e)
    {
        if (_vm.SelectedUser == null) { MessageBox.Show("请先在列表中选中一个用户"); return; }
        
        var user = _vm.SelectedUser;

        var win = new Window
        {
            Title = $"编辑用户属性 - {user.SamAccountName}",
            Width = 400,
            Height = 300,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ResizeMode = ResizeMode.NoResize
        };

        var grid = new Grid { Margin = new Thickness(15) };
        for (int i = 0; i < 6; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        
        grid.Children.Add(new TextBlock { Text = "描述:", Margin = new Thickness(0, 5, 0, 5) });
        Grid.SetRow(grid.Children[0], 0);
        var txtDesc = new TextBox { Text = user.Description, Margin = new Thickness(0, 5, 0, 10) };
        Grid.SetRow(txtDesc, 1);
        grid.Children.Add(txtDesc);

        grid.Children.Add(new TextBlock { Text = "员工ID (employeeID):", Margin = new Thickness(0, 5, 0, 5) });
        Grid.SetRow(grid.Children[2], 2);
        var txtEmpId = new TextBox { Text = user.EmployeeID, Margin = new Thickness(0, 5, 0, 10) };
        Grid.SetRow(txtEmpId, 3);
        grid.Children.Add(txtEmpId);

        grid.Children.Add(new TextBlock { Text = "电子邮件 (mail):", Margin = new Thickness(0, 5, 0, 5) });
        Grid.SetRow(grid.Children[4], 4);
        var txtEmail = new TextBox { Text = user.Email, Margin = new Thickness(0, 5, 0, 10) };
        Grid.SetRow(txtEmail, 5);
        grid.Children.Add(txtEmail);

        var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 15, 0, 0) };
        var btnOk = new Button { Content = "保存", Width = 80, Height = 30, Margin = new Thickness(0, 0, 10, 0) };
        var btnCancel = new Button { Content = "取消", Width = 80, Height = 30 };
        
        btnOk.Click += async (s, args) =>
        {
            await _vm.UpdateUserAttributesAsync(user, txtDesc.Text.Trim(), txtEmpId.Text.Trim(), txtEmail.Text.Trim());
            win.Close();
        };
        btnCancel.Click += (s, args) => win.Close();
        btnPanel.Children.Add(btnOk);
        btnPanel.Children.Add(btnCancel);
        
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(btnPanel, 6);
        grid.Children.Add(btnPanel);

        win.Content = grid;
        win.ShowDialog();
    }

    // 站点拓扑事件
    private async void OnAddSubnetClick(object sender, RoutedEventArgs e)
    {
        if (_vm.SelectedSite == null) { MessageBox.Show("请先在左侧选中一个站点"); return; }
        await _vm.AddSubnetToSiteAsync(_vm.SelectedSite, _vm.NewSubnetName);
        _vm.NewSubnetName = "";
    }

    // 批量限制登录事件
    private async void OnLimitLoginClick(object sender, RoutedEventArgs e)
    {
        await _vm.LimitUserWorkstationsAsync();
    }
}