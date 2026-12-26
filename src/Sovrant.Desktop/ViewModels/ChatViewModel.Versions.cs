using Avalonia.Threading;
using Sovrant.Runtime.Preferences;
using Sovrant.Runtime.Providers;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.TrustBoundary;

namespace Sovrant.Desktop.ViewModels;

/// <summary>Phase 152 — message versions (regenerate, edit) and export.</summary>
public partial class ChatViewModel
{
    /// <summary>Puts each message's saved entry and versions on screen.</summary>
    private async Task RefreshVersionsAsync(string sessionId, IReadOnlyList<SessionEntry>? entries = null, CancellationToken ct = default)
    {
        try
        {
            var state = await _sessionStore.GetVersionsAsync(sessionId, App.SovrantUserId, ct);
            entries ??= await _sessionStore.LoadAsync(sessionId, ownerUserId: App.SovrantUserId, ct: ct);
            if (sessionId != SessionId) return;

            var asked = Messages.Where(m => m.IsUser).ToList();
            var ids = VersionActions.Match(asked.Select(m => m.Text).ToList(), entries);
            var versions = state.Messages.ToDictionary(v => v.EntryId, StringComparer.Ordinal);
            var files = _chatFiles is null ? [] : await _chatFiles.ListAsync(sessionId, ct);
            for (var i = 0; i < asked.Count; i++)
            {
                var message = asked[i];
                message.EntryId = ids[i];
                if (ids[i] is { } saved)
                    message.Files = [.. files.Where(f => f.MessageIds.Contains(saved))];
                message.Version = ids[i] is { } id ? versions.GetValueOrDefault(id) : null;
                message.ReplyChanged = ids[i] is { } replied ? ReplyChanges.Describe(entries, replied) : null;
                message.LaterChanged = ids[i] is { } later ? ReplyChanges.Describe(entries, later, andLater: true) : null;
            }

            MessageViewModel? question = null;
            foreach (var message in Messages)
            {
                if (message.IsUser) question = message;
                else message.Question = question;
            }
        }
#pragma warning disable CA1031 // the conversation is still readable without its version controls
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Messages.LastOrDefault()?.SetError($"Couldn't read the versions of this conversation: {ex.Message}");
        }
#pragma warning restore CA1031
    }

    public Task RegenerateAsync(MessageViewModel question, ModelPick? model) => StartVersionAsync(question, question.Text, model);

    public async Task SendEditAsync(MessageViewModel message)
    {
        var text = message.Draft.Trim();
        if (text.Length == 0 || IsSending) return;
        message.IsEditing = false;
        await StartVersionAsync(message, text, model: null);
    }

    private async Task StartVersionAsync(MessageViewModel question, string text, ModelPick? model)
    {
        if (IsSending || question.EntryId is not { } entryId) return;
        var at = Messages.IndexOf(question);
        if (at < 0) return;
        if (!await VersionActions.StartAsync(_sessionStore, _sessionPool, SessionId, entryId, App.SovrantUserId))
        {
            question.SetError("Couldn't start a new version of this message.");
            return;
        }

        while (Messages.Count > at) Messages.RemoveAt(Messages.Count - 1);
        await SendToRuntimeAsync(text, CancellationToken.None, model, newVersion: true, files: question.Files);
    }

    public async Task ShowVersionAsync(string? entryId)
    {
        if (IsSending || entryId is null) return;
        if (await VersionActions.ShowAsync(_sessionStore, _sessionPool, SessionId, entryId, App.SovrantUserId))
            await LoadSessionAsync(SessionId);
    }

    /// <summary>
    /// The other models this reply can be tried with. This app talks to one provider at a time, so they are that one's.
    /// </summary>
    public async Task LoadModelChoicesAsync(MessageViewModel reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        IReadOnlyList<ModelPick> choices = [];
        if (!App.IsConnectedToServer
            && App.Services?.GetService(typeof(IProviderProfileStore)) is IProviderProfileStore profiles
            && App.Services.GetService(typeof(IUserPreferenceStore)) is IUserPreferenceStore prefs)
        {
            var active = await prefs.GetAsync(App.SovrantUserId, UserPreferenceKeys.ActiveProviderProfileId);
            var allowed = await profiles.ListUserAndWorkspaceAsync(App.SovrantUserId, _activeContext.ActiveWorkspaceId,
                App.Services.GetService(typeof(Sovrant.Runtime.Workspaces.IWorkspaceSettingsStore)) as Sovrant.Runtime.Workspaces.IWorkspaceSettingsStore);
            choices = KnownModels.Choices(allowed.Where(p => p.ProfileId == active).ToList(),
                Messages.Select(m => m.ModelName), reply.ModelName ?? _config.Model);
        }

        reply.Choices.Clear();
        foreach (var choice in choices) reply.Choices.Add(choice);
        reply.ChoicesLoaded = false;
        reply.ChoicesLoaded = true;
    }

    public string CurrentModelName => _config.Model;

    /// <summary>The title and file of the version on screen, for the export window.</summary>
    public async Task<(string Title, Func<ExportFormat, bool, Task<string>> Write)> PrepareExportAsync()
    {
        var sessionId = SessionId;
        var title = await _sessionStore.GetTitleAsync(sessionId) ?? "Conversation";
        return (title, async (format, includeWork) =>
        {
            var saved = await _sessionStore.LoadAsync(sessionId, ownerUserId: App.SovrantUserId);
            var entries = saved.Select(e => e with { Content = Sovrant.Rendering.FollowUps.FollowUpReader.Strip(e.Content) }).ToList();
            var sanitizer = App.Services?.GetService(typeof(IPromptSanitizer)) as IPromptSanitizer;
            return ConversationExport.Write(title, entries, format, includeWork, sanitizer is null ? null : sanitizer.SanitizeRawText);
        });
    }
}
