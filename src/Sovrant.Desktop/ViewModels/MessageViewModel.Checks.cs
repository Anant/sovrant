using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Api.Ui;
using Sovrant.Runtime.Checks;
using Sovrant.Runtime.Conversation;

namespace Sovrant.Desktop.ViewModels;

/// <summary>One command on the Checks card.</summary>
public sealed record CheckRow(CodeCheck Check, bool ShowOutput)
{
    public string Label => Check.Label;
    public string Command => Check.Command;
    public string Result => CodeCheckText.Result(Check);
    public string? Output => Check.Output;
    public bool HasOutput => ShowOutput && Check.Output is not null;
    public bool Passed => Check.State == CodeCheckState.Passed;
    public bool Failed => Check.State == CodeCheckState.Failed;
    public bool Running => Check.State == CodeCheckState.Running;
    public bool Waiting => Check.State is CodeCheckState.Waiting or CodeCheckState.NotRun;
}

/// <summary>Phase 165 — checks of code changes, the folder's instructions and the reply limit.</summary>
public partial class MessageViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChecks), nameof(IsNotChecked), nameof(ChecksSummary), nameof(CheckRows),
        nameof(HasCheckOutput), nameof(ChecksFailed), nameof(NotCheckedReason), nameof(CanCheckAgain), nameof(CanTryAgain))]
    private RuntimeEvent.CodeChecks? _checks;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CheckRows), nameof(OutputToggleText))]
    private bool _isCheckOutputShown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInstructions), nameof(InstructionsFolder), nameof(InstructionsLink), nameof(InstructionsFile), nameof(InstructionsText))]
    private RuntimeEvent.InstructionsFollowed? _instructions;

    [ObservableProperty]
    private bool _areInstructionsShown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLimit), nameof(LimitDetail))]
    private string? _limitReached;

    /// <summary>Whether this is the last reply and the chat can take a message.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckAgain), nameof(CanTryAgain), nameof(OffersTools))]
    private bool _canAskAgain;

    public string? ToolGroupNeededId { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersTools), nameof(ToolOfferTitle))]
    private string? _toolGroupNeededName;

    public bool OffersTools => ToolGroupNeededName is not null && CanAskAgain;
    public string ToolOfferTitle => $"Turn on {ToolGroupNeededName} for this chat?";

    public bool HasChecks => Checks is { State: not CodeChecksState.NotChecked };
    public bool IsNotChecked => Checks is { State: CodeChecksState.NotChecked };
    public bool ChecksFailed => Checks is { State: CodeChecksState.Failed };
    public string ChecksSummary => Checks is { } c ? CodeCheckText.Summary(c.State, c.Checks) : string.Empty;
    public string? NotCheckedReason => Checks?.Reason;
    public IReadOnlyList<CheckRow> CheckRows => Checks?.Checks.Select(c => new CheckRow(c, IsCheckOutputShown)).ToList() ?? [];
    public bool HasCheckOutput => Checks?.Checks.Any(c => c.Output is not null) == true;
    public string OutputToggleText => IsCheckOutputShown ? "Hide output" : "Show output";
    public bool CanCheckAgain => CanAskAgain && IsNotChecked;
    public bool CanTryAgain => CanAskAgain && ChecksFailed;

    public bool HasInstructions => Instructions is not null;
    public string InstructionsFolder => Instructions?.Folder ?? string.Empty;
    public string InstructionsFile => Instructions?.FileName ?? string.Empty;
    public string InstructionsText => Instructions?.Text ?? string.Empty;
    public string InstructionsLink => Instructions is { } i ? CodeCheckText.Follows(i.FileName, i.Cut) : string.Empty;

    public bool HasLimit => LimitReached is not null;
    public string LimitDetail => LimitReached is { } limit ? CodeCheckText.LimitDetail(limit) : string.Empty;

    [RelayCommand]
    private void ToggleCheckOutput() => IsCheckOutputShown = !IsCheckOutputShown;

    [RelayCommand]
    private void ToggleInstructions() => AreInstructionsShown = !AreInstructionsShown;
}
