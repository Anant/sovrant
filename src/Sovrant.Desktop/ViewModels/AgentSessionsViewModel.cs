using System.Collections.ObjectModel;
using Avalonia.Threading;
using Sovrant.Runtime.Workflows;

namespace Sovrant.Desktop.ViewModels;

/// <summary>
/// Phase 149 - Agents mode's "Agent sessions": the person's workflows grouped by status (Needs you, Running, Done),
/// the same as Web's Agents sidebar. Team and swarm runs join this list when they have a home of their own.
/// </summary>
public sealed class AgentSessionsViewModel : ViewModelBase
{
    public ObservableCollection<AgentSessionGroup> Groups { get; } = [];
    public bool IsEmpty => Groups.Count == 0;

    /// <summary>Groups workflows by status; empty groups are left out.</summary>
    public static IReadOnlyList<AgentSessionGroup> Group(IReadOnlyList<Workflow> workflows)
    {
        ArgumentNullException.ThrowIfNull(workflows);
        var groups = new List<AgentSessionGroup>();
        void Add(string title, IEnumerable<Workflow> items, int take)
        {
            var rows = items.Take(take).Select(w => new AgentSessionRow(Shorten(w.Goal), StatusText(w.Status), w.Goal)).ToList();
            if (rows.Count > 0)
                groups.Add(new AgentSessionGroup($"{title} · {rows.Count}", rows));
        }
        Add("Needs you", workflows.Where(w => w.Status == WorkflowStatus.AwaitingHuman), 8);
        Add("Running", workflows.Where(w => w.Status is WorkflowStatus.Planning or WorkflowStatus.Running), 8);
        Add("Done", workflows.Where(w => w.Status is WorkflowStatus.Completed or WorkflowStatus.Failed or WorkflowStatus.Cancelled), 5);
        return groups;
    }

    /// <summary>Reloads from the workflow store (best effort: a failure leaves the list empty).</summary>
    public async Task RefreshAsync()
    {
        IReadOnlyList<Workflow> workflows = [];
        try
        {
            if (App.Services?.GetService(typeof(IWorkflowStore)) is IWorkflowStore store)
                workflows = await store.ListAsync(App.SovrantUserId, status: null, limit: 40).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            workflows = [];
        }
        var groups = Group(workflows);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            Groups.Clear();
            foreach (var g in groups) Groups.Add(g);
            OnPropertyChanged(nameof(IsEmpty));
        });
    }

    private static string Shorten(string goal) => goal.Length > 44 ? string.Concat(goal.AsSpan(0, 41), "…") : goal;

    private static string StatusText(WorkflowStatus s) => s switch
    {
        WorkflowStatus.AwaitingHuman => "Awaiting you",
        WorkflowStatus.Planning => "Planning",
        _ => s.ToString(),
    };
}

public sealed record AgentSessionGroup(string Title, IReadOnlyList<AgentSessionRow> Rows);

public sealed record AgentSessionRow(string Name, string Meta, string Tooltip);
