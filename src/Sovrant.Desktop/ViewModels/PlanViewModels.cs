using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Permissions;

namespace Sovrant.Desktop.ViewModels;

/// <summary>The plan a reply works through, one card with the state of each step (Phase 152).</summary>
public sealed class PlanCardViewModel(IReadOnlyList<PlanStep> steps, bool live)
{
    public static string Title => PlanCardText.Title;
    public string Progress { get; } = PlanCardText.Progress(steps, live);
    public IReadOnlyList<PlanCardStep> Steps { get; } = [.. steps.Select(s => new PlanCardStep(s.Text, s.Note, PlanCardText.Shown(s, live)))];
}

/// <summary>One line of a plan card.</summary>
public sealed record PlanCardStep(string Text, string? Note, PlanStepState State)
{
    public bool IsWaiting => State == PlanStepState.Waiting;
    public bool IsRunning => State == PlanStepState.Running;
    public bool IsDone => State == PlanStepState.Done;
    public bool IsFailed => State == PlanStepState.Failed;
    public string StateText => PlanCardText.Describe(State);
}

/// <summary>Shows a plan before anything in it runs, and lets the person approve, change or refuse it (Phase 152).</summary>
public sealed partial class PlanQuestionViewModel(PlanRequest request, Action<PlanAnswer> answer) : ViewModelBase
{
    public static string Title => PlanCardText.Title;
    public static string ApproveText => PlanCardText.Approve;
    public static string DeclineText => PlanCardText.Decline;
    public static string AddStepText => PlanCardText.AddStep;
    public static string Note => PlanCardText.Note;

    public IReadOnlyList<string> Steps => request.Steps;

    /// <summary>The steps being changed. Empty until the person chooses to edit.</summary>
    public ObservableCollection<PlanStepEdit> Edits { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditText), nameof(Subtitle))]
    private bool _isEditing;

    public string EditText => IsEditing ? PlanCardText.CancelEdit : PlanCardText.Edit;
    public string Subtitle => PlanCardText.NeedsApproval(IsEditing ? Left.Count : Steps.Count);

    private IReadOnlyList<string> Left => PlanSteps.Clean(Edits.Select(e => e.Text));
    private bool CanApprove => !IsEditing || Left.Count > 0;
    private bool CanAddStep => Edits.Count < PlanSteps.MaxSteps;

    [RelayCommand(CanExecute = nameof(CanApprove))]
    private void Approve() => answer(new PlanAnswer(true, IsEditing ? Left : Steps));

    [RelayCommand]
    private void Decline() => answer(PlanAnswer.Declined);

    [RelayCommand]
    private void ToggleEdit()
    {
        Edits.Clear();
        IsEditing = !IsEditing;
        foreach (var step in IsEditing ? Steps : [])
            Edits.Add(new PlanStepEdit(this) { Text = step });
        StepsChanged();
    }

    [RelayCommand(CanExecute = nameof(CanAddStep))]
    private void AddStep()
    {
        Edits.Add(new PlanStepEdit(this));
        StepsChanged();
    }

    internal void Remove(PlanStepEdit step)
    {
        Edits.Remove(step);
        StepsChanged();
    }

    internal void StepsChanged()
    {
        for (var i = 0; i < Edits.Count; i++)
            Edits[i].Number = i + 1;
        OnPropertyChanged(nameof(Subtitle));
        ApproveCommand.NotifyCanExecuteChanged();
        AddStepCommand.NotifyCanExecuteChanged();
    }
}

/// <summary>One step while the person changes a plan.</summary>
public sealed partial class PlanStepEdit(PlanQuestionViewModel plan) : ViewModelBase
{
    public static int MaxLength => PlanSteps.MaxStepLength;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label), nameof(RemoveLabel))]
    private int _number;

    [ObservableProperty]
    private string _text = string.Empty;

    public string Label => $"Step {Number}";
    public string RemoveLabel => $"Remove step {Number}";

    partial void OnTextChanged(string value) => plan.StepsChanged();

    [RelayCommand]
    private void Remove() => plan.Remove(this);
}
