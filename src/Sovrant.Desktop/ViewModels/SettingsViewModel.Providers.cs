using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Api.Auth;
using Sovrant.Api.Capabilities;
using Sovrant.Api.Config;
using Sovrant.Api.Routing;
using Sovrant.Desktop.Adapters;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Preferences;
using Sovrant.Runtime.Providers;
using Sovrant.Runtime.Workspaces;
using RuntimeProfile = Sovrant.Runtime.Providers.ProviderProfile;

namespace Sovrant.Desktop.ViewModels;

// The Connection tab: providers and provider profiles.
public partial class SettingsViewModel
{
    // ── Connection tab ─────────────────────────────────────────────────────────
    [ObservableProperty] private bool _isRemoteMode;
    [ObservableProperty] private string _connectionServerUrl = string.Empty;
    [ObservableProperty] private string _connectionStatusMessage = string.Empty;

    /// <summary>Raised when the user switches mode and the app must restart.</summary>
    public event Action? RestartRequired;

    public bool IsGeneralTab => SelectedTab == 0;
    public bool IsProvidersTab => SelectedTab == 1;
    public bool IsConnectionTab => SelectedTab == 2;

    partial void OnSelectedTabChanged(int value)
    {
        OnPropertyChanged(nameof(IsGeneralTab));
        OnPropertyChanged(nameof(IsProvidersTab));
        OnPropertyChanged(nameof(IsConnectionTab));
        OnPropertyChanged(nameof(PageMaxWidth));
    }

    /// <summary>Providers and General are grids of cards (wider); Connection stays a narrow form.</summary>
    public double PageMaxWidth => IsConnectionTab ? 640 : 880;

    // ── Phase 153 follow-up: Edit provider ──────────────────────────────────────
    // An explicit form (Save / Cancel / Test / Delete): it holds an address and a secret, and a half-typed
    // value must never be stored. The key is never shown; "Replace key" reveals an empty field.
    [ObservableProperty] private ProviderProfile? _editingProfile;
    [ObservableProperty] private string _editName = string.Empty;
    [ObservableProperty] private string _editUrl = string.Empty;
    [ObservableProperty] private string _editKey = string.Empty;
    [ObservableProperty] private bool _isReplacingKey;
    [ObservableProperty] private string _editMessage = string.Empty;
    [ObservableProperty] private bool _editMessageIsError;
    [ObservableProperty] private bool _editBusy;
    [ObservableProperty] private bool _isConfirmingDelete;

    public ObservableCollection<WorkspaceSelectItem> EditWorkspaces { get; } = [];

    public bool IsEditOpen => EditingProfile is not null;
    public string EditTitle => EditingProfile is null ? string.Empty
        : (string.IsNullOrWhiteSpace(EditingProfile.Name) ? EditingProfile.Provider : EditingProfile.Name);
    public string EditKeyNote => EditingProfile is not null && !EditingProfile.HasKey && string.IsNullOrEmpty(EditingProfile.ApiKey)
        ? "No key saved" : "•••••••• saved. It is never shown again.";

    /// <summary>The server's providers while connected to one; null when this app keeps its own.</summary>
    private Sovrant.Runtime.Providers.IProviderAdmin? Server => App.IsConnectedToServer ? _providerAdmin : null;
    public bool IsKeepingKey => !IsReplacingKey;

    partial void OnEditingProfileChanged(ProviderProfile? value)
    {
        OnPropertyChanged(nameof(IsEditOpen));
        OnPropertyChanged(nameof(EditTitle));
        OnPropertyChanged(nameof(EditKeyNote));
    }

    partial void OnIsReplacingKeyChanged(bool value) => OnPropertyChanged(nameof(IsKeepingKey));

    private IEnumerable<string> EditTeamWorkspaceIds =>
        WorkspaceItems.Where(w => w.WorkspaceId != PersonalDefaultSetId).Select(w => w.WorkspaceId);

    [RelayCommand]
    private async Task OpenEditAsync(ProviderProfile profile)
    {
        if (profile is null) return;
        EditName = profile.Name;
        EditUrl = profile.BaseUrl;
        EditKey = string.Empty;
        IsReplacingKey = false;
        IsConfirmingDelete = false;
        EditMessage = string.Empty;
        EditMessageIsError = false;
        StatusMessage = string.Empty;
        EditWorkspaces.Clear();
        foreach (var w in WorkspaceItems)
            EditWorkspaces.Add(new WorkspaceSelectItem { WorkspaceId = w.WorkspaceId, Name = w.Name, IsSelected = false });
        EditingProfile = profile;

        if (Server is not null)
        {
            foreach (var w in EditWorkspaces)
                w.IsSelected = w.WorkspaceId == PersonalDefaultSetId ? profile.InDefaultSet : profile.TeamWorkspaceIds.Contains(w.WorkspaceId);
            return;
        }

        if (_wsSettings is null) return;
        try
        {
            var availability = await ProviderEditing.GetAvailabilityAsync(_wsSettings, profile.ProfileId, EditTeamWorkspaceIds);
            foreach (var w in EditWorkspaces)
                w.IsSelected = w.WorkspaceId == PersonalDefaultSetId
                    ? availability.InPersonalDefaultSet
                    : availability.TeamWorkspaceIds.Contains(w.WorkspaceId);
        }
        catch (Exception ex)
        {
            EditMessage = $"Could not read where this provider is available: {ex.Message}";
            EditMessageIsError = true;
        }
    }

    [RelayCommand]
    private void CloseEdit()
    {
        EditingProfile = null;
        IsConfirmingDelete = false;
    }

    [RelayCommand]
    private void ReplaceKey() => IsReplacingKey = true;

    [RelayCommand]
    private void KeepKey()
    {
        IsReplacingKey = false;
        EditKey = string.Empty;
    }

    [RelayCommand]
    private async Task SaveEditAsync()
    {
        var profile = EditingProfile;
        if (profile is null) return;
        if (!_sidebar.CanManageProviders) { EditMessage = "Only admins can change providers."; EditMessageIsError = true; return; }
        EditBusy = true;
        try
        {
            if (IsReplacingKey && string.IsNullOrWhiteSpace(EditKey) && !IsLocalProvider(profile.Provider))
            {
                EditMessage = "Type the new API key, or choose \"Keep the current key\".";
                EditMessageIsError = true;
                return;
            }

            if (Server is { } server)
            {
                var saved = await server.UpdateAsync(profile.ProfileId, new ProviderChange(
                    EditName, EditUrl, IsReplacingKey ? EditKey : null,
                    [.. EditWorkspaces.Where(w => w.WorkspaceId != PersonalDefaultSetId && w.IsSelected).Select(w => w.WorkspaceId)],
                    EditWorkspaces.Any(w => w.WorkspaceId == PersonalDefaultSetId && w.IsSelected)));
                if (saved.Provider is null)
                {
                    EditMessage = saved.Problem ?? "Could not save.";
                    EditMessageIsError = true;
                    return;
                }

                var name = EditName.Trim();
                EditingProfile = null;
                await LoadProfilesAsync();
                StatusMessage = $"'{name}' saved.";
                return;
            }

            var result = await ProviderEditing.SaveAsync(_profileStore, _credentials,
                new ProviderEdit(profile.ProfileId, EditName, EditUrl, IsReplacingKey ? EditKey : null));
            if (!result.Saved)
            {
                EditMessage = result.Problem ?? "Could not save.";
                EditMessageIsError = true;
                return;
            }

            if (_wsSettings is not null)
            {
                var team = EditWorkspaces.Where(w => w.WorkspaceId != PersonalDefaultSetId && w.IsSelected).Select(w => w.WorkspaceId);
                await ProviderEditing.SetAvailabilityAsync(_wsSettings, profile.ProfileId, EditTeamWorkspaceIds,
                    new ProviderAvailability(new HashSet<string>(team, StringComparer.Ordinal),
                        EditWorkspaces.Any(w => w.WorkspaceId == PersonalDefaultSetId && w.IsSelected)));
            }

            // If this is the provider in use, the running connection must follow the new address and key.
            var activeId = await _prefs.GetAsync(App.SovrantUserId, UserPreferenceKeys.ActiveProviderProfileId);
            if (string.Equals(activeId, profile.ProfileId, StringComparison.Ordinal))
            {
                var key = await _credentials.RetrieveAsync(profile.CredentialId) ?? string.Empty;
                var url = EditUrl.Trim();
                var parsed = string.IsNullOrWhiteSpace(url) ? null : new Uri(url);
                _config.ApiKey = key;
                _config.BaseUrl = parsed;
                _authProvider.ApiKey = key;
                _authProvider.BaseUrl = parsed;
            }

            var shown = EditName.Trim();
            EditingProfile = null;
            await LoadProfilesAsync();
            await _sidebar.LoadProviderProfilesAsync();
            StatusMessage = $"'{shown}' saved.";
        }
        catch (Exception ex)
        {
            EditMessage = $"Could not save: {ex.Message}";
            EditMessageIsError = true;
        }
        finally { EditBusy = false; }
    }

    [RelayCommand]
    private async Task TestEditAsync()
    {
        var profile = EditingProfile;
        if (profile is null) return;
        EditBusy = true;
        EditMessage = string.Empty;
        try
        {
            ProviderTestResult result;
            if (Server is { } server)
            {
                result = await server.TestAsync(profile.ProfileId, EditUrl, IsReplacingKey ? EditKey : null);
            }
            else
            {
                using var http = _httpFactory.CreateClient("ProviderProbe");
                result = await ProviderEditing.TestAsync(http, EditUrl, IsReplacingKey ? EditKey : profile.ApiKey);
            }

            EditMessage = result.Message;
            EditMessageIsError = !result.Ok;
        }
        finally { EditBusy = false; }
    }

    [RelayCommand]
    private void AskDelete() => IsConfirmingDelete = true;

    [RelayCommand]
    private void CancelDelete() => IsConfirmingDelete = false;

    [RelayCommand]
    private async Task ConfirmDeleteAsync()
    {
        var profile = EditingProfile;
        if (profile is null) return;
        EditingProfile = null;
        IsConfirmingDelete = false;
        await DeleteProfileAsync(profile);
    }

    /// <summary>Phase 153 - "Add provider" opens in the drawer.</summary>
    [ObservableProperty] private bool _isAddProviderOpen;

    [RelayCommand]
    private void OpenAddProvider()
    {
        StatusMessage = string.Empty;
        IsAddProviderOpen = true;
    }

    [RelayCommand]
    private void CloseAddProvider() => IsAddProviderOpen = false;

    [RelayCommand]
    private void SelectTab(string tab) => SelectedTab = int.Parse(tab, CultureInfo.InvariantCulture);

    /// <summary>
    /// Debounced auto-save: waits 600ms after the last change, then saves.
    /// </summary>
    private void ScheduleAutoSave()
    {
        if (!_initialized || _suppressAutoSave) return;

        _autoSaveCts?.Cancel();
        _autoSaveCts = new CancellationTokenSource();
        var token = _autoSaveCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(600, token);
                await Dispatcher.UIThread.InvokeAsync(() => SaveCommand.Execute(null));
            }
            catch (OperationCanceledException) { /* debounced */ }
        }, token);
    }

    [RelayCommand]
    private void ClearModel() => ModelName = string.Empty;

    [RelayCommand]
    private async Task RefreshModelsAsync() => await LoadModelsForProviderAsync(SelectedProvider);

    partial void OnSelectedProviderChanged(string value)
    {
        if (_suppressAutoSave) return;

        // Changing provider starts a fresh add-profile flow — clear the key field.
        ApiKey = string.Empty;

        // Update base URL for known providers.
        if (ProviderBaseUrls.TryGetValue(value, out var url))
            BaseUrl = url;

        _ = LoadModelsForProviderAsync(value);
        ScheduleAutoSave();
    }

    // Note: ApiKey and BaseUrl do NOT auto-save on every keystroke to avoid
    // saving partial values. They are saved when the provider dropdown changes
    // (which sets these programmatically) or when the user clicks Save Profile.
    // The debounced save from OnSelectedProviderChanged covers the switch case.
    partial void OnModelNameChanged(string value)
    {
        // Auto-detect correct provider from model name patterns so the user
        // doesn't accidentally send an OpenRouter model to the OpenAI endpoint.
        if (!_suppressAutoSave && _initialized)
        {
            var inferred = InferProviderFromModelName(value);
            if (inferred is not null && !string.Equals(inferred, SelectedProvider, StringComparison.Ordinal))
            {
                _suppressAutoSave = true;
                SelectedProvider = inferred;
                if (ProviderBaseUrls.TryGetValue(inferred, out var url))
                    BaseUrl = url;
                _suppressAutoSave = false;
            }
        }

        ScheduleAutoSave();
    }

    private async Task LoadModelsForProviderAsync(string provider)
    {
        IsLoadingModels = true;
        try
        {
            List<string> models;

            // The form ApiKey is cleared on provider switch before this fires.
            // Fall back to the saved credential for any existing profile that
            // matches the selected provider so the model list still loads.
            var effectiveKey = !string.IsNullOrWhiteSpace(ApiKey)
                ? ApiKey
                : SavedProfiles.FirstOrDefault(p =>
                    p.Provider.Equals(provider, StringComparison.OrdinalIgnoreCase))?.ApiKey
                  ?? string.Empty;

            if (provider == "OpenRouter")
            {
                models = await FetchAuthenticatedModelIdsAsync("https://openrouter.ai/api/v1", effectiveKey);
            }
            else if (provider == "Ollama")
            {
                models = await FetchLocalModelIdsAsync("http://localhost:11434/api/tags", "models", "name");
            }
            else if (provider == "LM Studio")
            {
                models = await FetchLocalModelIdsAsync("http://localhost:1234/v1/models", "data", "id");
            }
            else
            {
                // Try fetching from the provider's /models endpoint (OpenAI, DeepSeek, Groq, etc.)
                var baseUrl = ProviderBaseUrls.GetValueOrDefault(provider, string.Empty);
                models = !string.IsNullOrEmpty(baseUrl) && !string.IsNullOrWhiteSpace(effectiveKey)
                    ? await FetchAuthenticatedModelIdsAsync(baseUrl, effectiveKey)
                    : [];

                // Fall back to static list if API fetch returned nothing.
                if (models.Count == 0 && StaticProviderModels.TryGetValue(provider, out var staticList))
                    models = [.. staticList];
            }

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                AvailableModels.Clear();
                foreach (var m in models)
                    AvailableModels.Add(m);
            });
        }
        catch
        {
            // Best-effort — user can type manually.
        }
        finally
        {
            IsLoadingModels = false;
        }
    }

    /// <summary>
    /// Fetches model IDs from any OpenAI-compatible /models endpoint using an API key.
    /// Works with OpenAI, DeepSeek, Groq, Mistral, Together AI, Google, etc.
    /// </summary>
    private async Task<List<string>> FetchAuthenticatedModelIdsAsync(string baseUrl, string apiKey)
    {
        try
        {
            using var http = _httpFactory.CreateClient("ProviderProbe");
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));

            var modelsUrl = baseUrl.TrimEnd('/') + "/models";
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(modelsUrl));
            var safeKey = new string(apiKey.Where(c => c < 128).ToArray()).Trim();
            if (!string.IsNullOrEmpty(safeKey))
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", safeKey);

            var response = await http.SendAsync(request, cts.Token);
            response.EnsureSuccessStatusCode();

            using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token);

            var models = new List<string>();
            if (doc.RootElement.TryGetProperty("data", out var data))
            {
                foreach (var item in data.EnumerateArray())
                {
                    if (item.TryGetProperty("id", out var id) && id.GetString() is { } modelId)
                        models.Add(modelId);
                }
            }

            models.Sort(StringComparer.OrdinalIgnoreCase);
            return models;
        }
        catch
        {
            return [];
        }
    }

    private async Task<List<string>> FetchLocalModelIdsAsync(string url, string arrayProp, string idProp)
    {
        try
        {
            using var http = _httpFactory.CreateClient("ProviderProbe");
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var response = await http.GetAsync(new Uri(url), cts.Token);
            response.EnsureSuccessStatusCode();

            using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token);

            var models = new List<string>();
            if (doc.RootElement.TryGetProperty(arrayProp, out var arr))
            {
                foreach (var item in arr.EnumerateArray())
                {
                    if (item.TryGetProperty(idProp, out var id) && id.GetString() is { } modelId)
                        models.Add(modelId);
                }
            }
            return models;
        }
        catch
        {
            return [];
        }
    }

    // ─── Provider Profiles ─────────────────────────────

    private static bool IsLocalProvider(string provider) =>
        provider is "Ollama" or "LM Studio";

    public string ApiKeyLabel =>
        IsLocalProvider(SelectedProvider) ? "API Key (optional)" : "API Key";

    public string ApiKeyWatermark =>
        IsLocalProvider(SelectedProvider) ? "Not required for local providers" : "sk-...";

    [RelayCommand]
    private async Task AddProviderAsync()
    {
        if (!_sidebar.CanManageProviders) { StatusMessage = "Only admins can add providers."; return; }
        if (string.IsNullOrWhiteSpace(ApiKey) && !IsLocalProvider(SelectedProvider))
        {
            StatusMessage = "Please enter an API key.";
            return;
        }

        var displayName = string.IsNullOrWhiteSpace(NewProfileName)
            ? SelectedProvider
            : NewProfileName.Trim();

        var profileId = MakeProfileId(SelectedProvider, displayName);
        var credentialId = $"provider.{profileId}.api_key";

        if (Server is { } server)
        {
            var onServer = await server.AddAsync(App.SovrantUserId, new ProviderDraft(
                displayName, SelectedProvider, BaseUrl, ApiKey,
                [.. WorkspaceItems.Where(w => w.IsSelected && w.WorkspaceId != PersonalDefaultSetId).Select(w => w.WorkspaceId)],
                WorkspaceItems.Any(w => w.IsSelected && w.WorkspaceId == PersonalDefaultSetId)));
            if (onServer.Provider is null)
            {
                StatusMessage = onServer.Problem ?? "Could not add the provider.";
                return;
            }

            _suppressAutoSave = true;
            try
            {
                NewProfileName = string.Empty;
                ApiKey = string.Empty;
            }
            finally { _suppressAutoSave = false; }
            foreach (var item in WorkspaceItems) item.IsSelected = false;
            await LoadProfilesAsync();
            StatusMessage = $"Provider '{SelectedProvider}' added.";
            IsAddProviderOpen = false;
            return;
        }

        // Persist secret to credential store first so the row's reference is valid.
        await _credentials.StoreAsync(credentialId, new string(ApiKey.Where(c => c < 128).ToArray()).Trim());

        var now = DateTimeOffset.UtcNow;
        var runtimeProfile = new RuntimeProfile(
            ProfileId: profileId,
            UserId: App.SovrantUserId,
            Name: displayName,
            ProviderKind: SelectedProvider,
            BaseUrl: BaseUrl ?? string.Empty,
            // Always null at create time. The form's ModelName field is shared
            // with the current-session model selection; using it here would
            // carry over the user's previous pick and auto-stamp the new
            // provider with a model they never chose for it.
            DefaultModel: null,
            MaxTokens: _config.MaxTokens,
            CredentialId: credentialId,
            CreatedAt: now,
            UpdatedAt: now);

        var existing = await _profileStore.GetAsync(profileId);
        if (existing is null)
            await _profileStore.CreateAsync(runtimeProfile);
        else
            await _profileStore.UpdateAsync(runtimeProfile with { CreatedAt = existing.CreatedAt });

        // Clear the in-form model so it isn't echoed back via LoadProfileAsync/SaveAsync.
        // Suppress auto-save so the OnModelNameChanged debounce doesn't fire a
        // delayed SaveAsync that overwrites the sidebar's "Select a model" display.
        _suppressAutoSave = true;
        try { ModelName = string.Empty; }
        finally { _suppressAutoSave = false; }

        // Clear the user's previously-saved Model pref — the new provider
        // hasn't had a model chosen yet, and the old pref likely points to a
        // model the new provider does not offer.
        await _prefs.DeleteAsync(App.SovrantUserId, UserPreferenceKeys.Model);

        // Refresh the UI list so the new profile appears immediately.
        await LoadProfilesAsync();

        // Auto-switch to the newly added profile.
        var added = SavedProfiles.FirstOrDefault(p =>
            string.Equals(p.ProfileId, profileId, StringComparison.Ordinal));
        if (added is not null)
            await LoadProfileAsync(added);

        // Clear the form so the next add starts from a clean slate. Suppress
        // auto-save so OnApiKeyChanged/NewProfileNameChanged don't trigger a
        // delayed SaveAsync.
        _suppressAutoSave = true;
        try
        {
            NewProfileName = string.Empty;
            ApiKey = string.Empty;
        }
        finally { _suppressAutoSave = false; }

        // Update enabled_profile_ids for each selected workspace
        if (_wsSettings is not null)
        {
            foreach (var item in WorkspaceItems.Where(w => w.IsSelected))
            {
                if (item.WorkspaceId == PersonalDefaultSetId)
                {
                    // Every personal workspace, through the admin's default set.
                    var setRaw = await _wsSettings.GetGlobalAsync(WorkspaceSettingsKeys.PersonalDefaultProfileIds);
                    var set = new HashSet<string>(string.IsNullOrEmpty(setRaw)
                        ? []
                        : setRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.Ordinal) { profileId };
                    await _wsSettings.SetAsync(WorkspaceSettingsKeys.GlobalWorkspaceId, WorkspaceSettingsKeys.PersonalDefaultProfileIds, string.Join(',', set));
                    continue;
                }
                var existingRaw = await _wsSettings.GetAsync(item.WorkspaceId, WorkspaceSettingsKeys.EnabledProviderProfileIds);
                var ids = new HashSet<string>(string.IsNullOrEmpty(existingRaw)
                    ? []
                    : existingRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                ids.Add(profileId);
                await _wsSettings.SetAsync(item.WorkspaceId, WorkspaceSettingsKeys.EnabledProviderProfileIds, string.Join(',', ids));
            }
            foreach (var item in WorkspaceItems) item.IsSelected = false;
        }

        StatusMessage = $"Provider '{SelectedProvider}' added.";
        IsAddProviderOpen = false;
    }

    [RelayCommand]
    private async Task LoadProfileAsync(ProviderProfile profile)
    {
        // Connected, choosing what to talk to is the person's model pick, not this screen's.
        if (Server is not null) return;

        _suppressAutoSave = true;
        try
        {
            // Set everything from the saved profile exactly as stored. If the
            // profile has no DefaultModel, clear ModelName explicitly — leaving
            // the previous form value in place would cause SaveAsync to write
            // it to the user's Model preference, making the sidebar show a
            // model the user never picked for this provider.
            SelectedProvider = profile.Provider;
            ApiKey = profile.ApiKey;
            BaseUrl = profile.BaseUrl;
            ModelName = profile.Model ?? string.Empty;
            SelectedProfile = profile;
        }
        finally
        {
            _suppressAutoSave = false;
        }

        // Pin this profile id as the active one — boot path will pick it up next time.
        await _prefs.SetAsync(App.SovrantUserId, UserPreferenceKeys.ActiveProviderProfileId, profile.ProfileId);

        // Single save applies everything to runtime config + env vars.
        await SaveAsync();
        // Refresh sidebar dropdown to reflect changes.
        await _sidebar.LoadProviderProfilesAsync();
        StatusMessage = $"Switched to '{profile.Name}'.";
    }

    [RelayCommand]
    private async Task DeleteProfileAsync(ProviderProfile profile)
    {
        if (!_sidebar.CanManageProviders) { StatusMessage = "Only admins can remove providers."; return; }
        if (Server is { } server)
        {
            await server.DeleteAsync(profile.ProfileId);
            SavedProfiles.Remove(profile);
            StatusMessage = $"Profile '{profile.Name}' deleted.";
            return;
        }

        await _profileStore.DeleteAsync(profile.ProfileId);
        await _credentials.DeleteAsync(profile.CredentialId);
        SavedProfiles.Remove(profile);
        if (SelectedProfile == profile) SelectedProfile = null;

        // Clear the active-profile + model prefs if we just removed the active
        // one — otherwise the next boot would resurrect a model selection that
        // belongs to a profile that no longer exists.
        var activeProfileId = await _prefs.GetAsync(App.SovrantUserId, UserPreferenceKeys.ActiveProviderProfileId);
        if (string.Equals(activeProfileId, profile.ProfileId, StringComparison.Ordinal))
        {
            await _prefs.DeleteAsync(App.SovrantUserId, UserPreferenceKeys.ActiveProviderProfileId);
            await _prefs.DeleteAsync(App.SovrantUserId, UserPreferenceKeys.Model);
        }

        // Refresh the sidebar so the dropdown reflects the new state.
        await _sidebar.LoadProviderProfilesAsync();
        StatusMessage = $"Profile '{profile.Name}' deleted.";
    }

    private async Task LoadProfilesAsync()
    {
        var rows = Server is null ? await _profileStore.ListAsync(App.SovrantUserId) : [];
        var hydrated = new List<ProviderProfile>(rows.Count);
        if (Server is { } server)
        {
            // A member is refused, and sees none.
            foreach (var p in await server.ListAsync())
            {
                hydrated.Add(new ProviderProfile
                {
                    ProfileId = p.Id,
                    Name = p.Name,
                    Provider = p.Kind,
                    BaseUrl = p.BaseUrl,
                    HasKey = p.HasKey,
                    TeamWorkspaceIds = p.TeamWorkspaceIds,
                    InDefaultSet = p.InDefaultSet,
                });
            }
        }

        foreach (var row in rows)
        {
            var apiKey = await _credentials.RetrieveAsync(row.CredentialId) ?? string.Empty;
            hydrated.Add(new ProviderProfile
            {
                ProfileId = row.ProfileId,
                CredentialId = row.CredentialId,
                Name = row.Name,
                Provider = row.ProviderKind,
                Model = row.DefaultModel ?? string.Empty,
                ApiKey = apiKey,
                BaseUrl = row.BaseUrl,
                MaxTokens = row.MaxTokens ?? 32000,
            });
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            SavedProfiles.Clear();
            foreach (var p in hydrated)
                SavedProfiles.Add(p);
        });
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Globalization", "CA1308:Normalize strings to uppercase",
        Justification = "Profile ids are URL-style slugs and conventionally lowercase; never compared as security tokens.")]
    private static string MakeProfileId(string provider, string name)
    {
        var slug = $"{provider}-{name}".ToLowerInvariant();
        var sanitized = new string(slug.Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray());
        return sanitized.Trim('-');
    }
}
