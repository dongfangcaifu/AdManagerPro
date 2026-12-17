using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using AdManagerPro.Core.Automation;

namespace AdManagerPro.Desktop.ViewModels;

public sealed class AutomationDesignerViewModel : INotifyPropertyChanged
{
    private readonly AutomationTaskStore _store;
    private readonly string[] _knownOperations =
    {
        "DisableUser", "UnlockUser", "MoveComputer",
        "ModifyGroupMember", "RestoreFromSnapshot"
    };

    public ObservableCollection<AutomationTask> Tasks { get; } = new();
    public IReadOnlyList<string> KnownOperations => _knownOperations;
    public IReadOnlyList<ApprovalPolicy> ApprovalPolicies { get; } =
        Enum.GetValues<ApprovalPolicy>();

    private AutomationTask? _selected;
    public AutomationTask? Selected
    {
        get => _selected;
        set { _selected = value; OnPropertyChanged(); }
    }

    public string NewParameterKey { get; set; } = "";
    public string NewParameterValue { get; set; } = "";

    public ICommand AddTaskCommand { get; }
    public ICommand SaveTaskCommand { get; }
    public ICommand DeleteTaskCommand { get; }
    public ICommand AddParameterCommand { get; }

    public AutomationDesignerViewModel(AutomationTaskStore store)
    {
        _store = store;
        LoadTasks();

        AddTaskCommand = new RelayCommand(_ =>
        {
            var t = new AutomationTask { Name = "新任务" };
            Tasks.Add(t);
            Selected = t;
        });

        SaveTaskCommand = new RelayCommand(_ =>
        {
            if (Selected == null) return;
            _store.Save(Selected);
            LoadTasks(); 
        });

        DeleteTaskCommand = new RelayCommand(_ =>
        {
            if (Selected == null) return;
            _store.Delete(Selected.Id);
            Tasks.Remove(Selected);
            Selected = null;
        });

        AddParameterCommand = new RelayCommand(_ =>
        {
            if (Selected == null || string.IsNullOrWhiteSpace(NewParameterKey)) return;
            Selected.Parameters[NewParameterKey] = NewParameterValue;
            NewParameterKey = ""; NewParameterValue = "";
            OnPropertyChanged(nameof(Selected));
        });
    }

    private void LoadTasks()
    {
        Tasks.Clear();
        foreach (var t in _store.LoadAll()) Tasks.Add(t);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? n = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}