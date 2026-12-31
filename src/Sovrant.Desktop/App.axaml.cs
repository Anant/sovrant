using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Sovrant.Agents;
using Sovrant.Api.Auth;
using Sovrant.Client.Remote;
using Sovrant.Commands;
using Sovrant.Desktop.Adapters;
using Sovrant.Desktop.Auth;
using Sovrant.Desktop.ViewModels;
using Sovrant.Desktop.Views;
using Sovrant.Runtime;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Logging;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Storage;
using Sovrant.Storage.Postgres;
using Sovrant.Tools;
using Sovrant.Tools.Extended;

namespace Sovrant.Desktop;

public partial class App : Application
{
    private ServiceProvider? _serviceProvider;

    /// <summary>Whether this app uses a Sovrant server instead of its own runtime and database.</summary>
    internal static bool IsConnectedToServer { get; private set; }

    /// <summary>
    /// The authenticated user's ID after login.
    /// Falls back to the OS identity for embedded/dev runs without a login flow.
    /// </summary>
    internal static string SovrantUserId { get; private set; } =
        Environment.GetEnvironmentVariable("SOVRANT_USER_ID") ?? Environment.UserName;

    public static IServiceProvider Services { get; private set; } = null!;
    public static Window? MainWindow { get; private set; }

    /// <summary>Signals when runtime initialization (DB, model metadata) is complete.</summary>
    public static TaskCompletionSource RuntimeReady { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override async void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            base.OnFrameworkInitializationCompleted();
            return;
        }

        // Desktop uses Fixed routing — the configured provider is used directly.
        Environment.SetEnvironmentVariable("ROUTER_MODE", "Fixed");

        // Build DI first; ApplyUserPreferencesAsync (Phase 88-C) runs inside
        // InitializeRuntimeAsync and hydrates SovrantConfig from the DB +
        // credential store, so we can't decide whether to show the setup
        // wizard until that step has run. ConfigLoader.Load() only reads
        // env vars / .env file — never per-user settings — so its
        // ApiKey is empty for everyone except the env-var bootstrap path.
        var config = ConfigLoader.Load();


        try
        {
            await BuildAppAsync(config, desktop).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"BuildApp FATAL: {ex}");
            throw;
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async Task BuildAppAsync(SovrantConfig config, IClassicDesktopStyleApplicationLifetime desktop)
    {
        // Prevent Avalonia from auto-exiting when a transient window (login, setup wizard)
        // closes before the main window is assigned. We switch to OnMainWindowClose at the
        // point we set desktop.MainWindow.
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

        var bootstrap = BootstrapConfigLoader.Load();

        // ── Phase 1: detect runtime mode ──────────────────────────────────────
        // Build a minimal storage container to read the stored mode before committing
        // to either the embedded runtime or the remote client stack.
        var isRemote = false;
        string? remoteServerUrl = Environment.GetEnvironmentVariable("SOVRANT_SERVER_URL");
        string? remoteApiToken = null;

        string? dbBackend = null;
        string? supabaseUrl = null;
        string? supabaseKey = null;

        if (string.IsNullOrEmpty(remoteServerUrl))
        {
            var minSvc = new ServiceCollection();
            minSvc.AddSovrantStorage(bootstrap);
            await using var minSp = minSvc.BuildServiceProvider();
            var minStorage = minSp.GetRequiredService<IStorageProvider>();
            await minStorage.InitializeAsync().ConfigureAwait(true);
            var minStore = minSp.GetRequiredService<ICredentialStore>();
            var mode = await minStore.RetrieveAsync(CredentialKeys.RuntimeMode).ConfigureAwait(true);
            if (string.Equals(mode, "remote", StringComparison.OrdinalIgnoreCase))
            {
                remoteServerUrl = await minStore.RetrieveAsync(CredentialKeys.RemoteServerUrl).ConfigureAwait(true);
                remoteApiToken  = await minStore.RetrieveAsync(CredentialKeys.RemoteApiToken).ConfigureAwait(true);
            }
            dbBackend   = await minStore.RetrieveAsync(CredentialKeys.DatabaseBackend).ConfigureAwait(true);
            supabaseUrl = await minStore.RetrieveAsync(CredentialKeys.SupabaseProjectUrl).ConfigureAwait(true);
            supabaseKey = await minStore.RetrieveAsync(CredentialKeys.SupabaseServiceRoleKey).ConfigureAwait(true);
        }
        else
        {
            remoteApiToken = Environment.GetEnvironmentVariable("SOVRANT_API_TOKEN");
        }

        isRemote = !string.IsNullOrEmpty(remoteServerUrl);
        IsConnectedToServer = isRemote;

        // ── Phase 2: build full DI container ─────────────────────────────────
        var services = new ServiceCollection();

        services.AddLogging(b => b.AddSovrantLogging(
            consoleMinOverride: LogLevel.Warning,
            logFileOverride: bootstrap.LogFile));

        // IPrincipalAccessor — populated after login.
        var principalAccessor = new DesktopPrincipalAccessor();
        services.AddSingleton<IPrincipalAccessor>(principalAccessor);
        services.AddSingleton(principalAccessor);

        // Desktop-specific overrides.
        var mutableAuth = new MutableAuthProvider(config.ApiKey ?? string.Empty);
        var permissionPolicy = new MutableCliPermissionPolicy(config.PermissionMode);
        services.AddSingleton<IPermissionPolicy>(permissionPolicy);
        services.AddSingleton<IPermissionModeAccessor>(permissionPolicy);
        services.AddSingleton(config);
        var confirmationHandler = new DesktopConfirmationHandler();
        services.AddSingleton<IToolConfirmationHandler>(confirmationHandler);
        services.AddSingleton(confirmationHandler);
        services.AddSingleton<IUserInputProvider, DesktopUserInputProvider>();

        services.AddEmbeddedRuntime(config, bootstrap, confirmationHandler);
        services.AddHttpClient("ProviderProbe", client =>
        {
            client.Timeout = TimeSpan.FromSeconds(10);
        });

        if (isRemote)
        {
            services.ConnectToServer(new SovrantRemoteOptions { Url = remoteServerUrl, ApiToken = remoteApiToken });
        }
        else
        {
            // Switch to Postgres if configured (Phase 40C).
            // Registered AFTER AddSovrantRuntime so it overrides ISessionStore and ICredentialStore.
            if (string.Equals(dbBackend, "supabase", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrEmpty(supabaseUrl) && !string.IsNullOrEmpty(supabaseKey))
            {
                var connStr = Sovrant.Storage.Postgres.ServiceCollectionExtensions.BuildSupabaseConnectionString(supabaseUrl, supabaseKey);
                services.AddSovrantPostgresStorage(connStr, bootstrap.KeystorePath);
            }
        }

        // Register mutableAuth AFTER AddSovrantRuntime so it wins as the final IAuthProvider.
        // AddSovrantRuntime registers CredentialStoreAuthProvider (Bucket-C) which would otherwise
        // override this — and CredentialStoreAuthProvider doesn't implement IBaseUrlOverride,
        // causing OpenAiCompatProvider to fall back to its hardcoded HttpClient.BaseAddress.
        services.AddSingleton<IAuthProvider>(mutableAuth);
        services.AddSingleton(mutableAuth);

        // ViewModels.
        services.AddSingleton<ActiveContextViewModel>();
        services.AddSingleton<ActiveSessionsViewModel>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<SidebarViewModel>();
        services.AddSingleton<Sovrant.Rendering.Forms.FormDrafts>();
        services.AddSingleton<Sovrant.Voice.VoiceInput>();
        services.AddSingleton<Sovrant.Desktop.Voice.IMicrophone, Sovrant.Desktop.Voice.SdlMicrophone>();
        services.AddTransient<ChatViewModel>();
        services.AddTransient<SettingsViewModel>();
        services.AddTransient<DiagnosticsViewModel>();
        services.AddTransient<IntegrationsViewModel>();
        services.AddTransient<ArtifactsViewModel>();
        services.AddTransient<HistoryViewModel>();
        services.AddTransient<SkillsViewModel>();
        services.AddTransient<MemoryViewModel>();
        services.AddTransient<LibraryViewModel>();
        services.AddTransient<GovernanceViewModel>();
        services.AddTransient<TrustBoundaryViewModel>();
        services.AddTransient<ProjectsViewModel>();
        services.AddTransient<WorkspacesViewModel>();
        services.AddTransient<AgentsViewModel>();
        services.AddTransient<AutomationsViewModel>();
        services.AddTransient<OrchestrationViewModel>();
        services.AddTransient<WorkflowsViewModel>();
        // Singleton: MainViewModel subscribes to RowSelected once at startup.
        services.AddSingleton<CommandCenterViewModel>();
        services.AddSingleton<UserDashboardViewModel>();
        services.AddSingleton<CommandPaletteViewModel>();
        services.AddTransient<LoginViewModel>();
        services.AddSingleton<HomeGuideViewModel>();
        services.AddTransient<AdminViewModel>();
        services.AddTransient<SystemIntegrationsViewModel>();

        _serviceProvider = services.BuildServiceProvider();
        Services = _serviceProvider;

        // ── Phase 3: initialize runtime ───────────────────────────────────────
        if (!isRemote)
        {
            _serviceProvider.GetRequiredService<ToolRegistrar>().RegisterAll();

            // Run DB migrations + the legacy migrator + ApplyUserPreferencesAsync
            // synchronously so SovrantConfig.ApiKey is hydrated from the DB before
            // we decide whether to show the setup wizard.
            await _serviceProvider.InitializeRuntimeAsync().ConfigureAwait(true);
        }
        else
        {
            // Remote mode: initialize the local store, which keeps the token.
            var remoteStorage = _serviceProvider.GetRequiredService<IStorageProvider>();
            await remoteStorage.InitializeAsync().ConfigureAwait(true);
        }

        // ── Login / token validation ─────────────────────────────────────
        string? authenticatedUserId;
        if (isRemote)
        {
            // Remote mode: check credential store for stored token, validate against server.
            authenticatedUserId = await TryRestoreRemoteSessionAsync(_serviceProvider, principalAccessor).ConfigureAwait(true);
        }
        else
        {
            authenticatedUserId = await TryRestoreSessionAsync(_serviceProvider, principalAccessor).ConfigureAwait(true);
        }

        if (authenticatedUserId is null)
        {
            authenticatedUserId = await RunLoginWindowAsync(desktop, _serviceProvider, principalAccessor).ConfigureAwait(true);
        }
        SovrantUserId = authenticatedUserId;
        await Sovrant.Desktop.Adapters.ThemePreference.ApplySavedAsync(_serviceProvider, authenticatedUserId).ConfigureAwait(true); // the saved light or dark choice

        await ShowCurrentUserAsync().ConfigureAwait(true);

        // Re-apply preferences for the authenticated user. InitializeRuntimeAsync ran
        // earlier using the OS identity (SOVRANT_USER_ID env var), which may differ from
        // the token-authenticated userId. This second pass loads the correct model/provider.
        if (!isRemote)
            await _serviceProvider.ApplyUserPreferencesForUserAsync(authenticatedUserId).ConfigureAwait(true);

        // ── API key / setup wizard ────────────────────────────────────────────
        // Skip setup wizard in remote mode — the server handles LLM credentials.
        // "Set up" = a key, or a keyless local provider's base URL (Phase 138).
        if (!isRemote && string.IsNullOrWhiteSpace(config.ApiKey) && config.BaseUrl is null)
        {
            await RunSetupWizardAsync(desktop, _serviceProvider).ConfigureAwait(true);
            // Wizard hot-swapped config; refresh sidebar so it shows the new provider
            // instead of "No model / Add a provider" on first run.
            var sidebar = _serviceProvider.GetRequiredService<SidebarViewModel>();
            sidebar.LoadFromConfig(config);
            _ = sidebar.LoadProviderProfilesAsync();
            mutableAuth.BaseUrl = config.BaseUrl;
        }

        // Refresh the auth provider's key and base URL (local mode only). The base URL is applied
        // even without a key: local providers (LM Studio, Ollama) need none (Phase 138).
        if (!isRemote)
        {
            if (!string.IsNullOrWhiteSpace(config.ApiKey))
                mutableAuth.ApiKey = config.ApiKey!;
            mutableAuth.BaseUrl = config.BaseUrl;

            // Every profile is served by the router's primary provider at its own base URL.
            var router = _serviceProvider.GetService<Sovrant.Api.Routing.ISmartRouter>();
            if (router is not null)
                await Sovrant.Api.Routing.ActiveProfileRouting.PinActiveProfileAsync(router).ConfigureAwait(true);
        }

        // ── 401 monitoring in remote mode ─────────────────────────────────────
        if (isRemote)
        {
            // Pages ask the server from events nobody waits for, so without this one missed answer would close the app.
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                if (e.Exception is not (System.Net.Http.HttpRequestException or TaskCanceledException)) return;
                e.Handled = true;
                _serviceProvider.GetRequiredService<ILogger<App>>().LogWarning(e.Exception, "The server did not answer");
                _serviceProvider.GetRequiredService<MainViewModel>().ShowServerUnreachable();
            };

            var connectionState = _serviceProvider.GetRequiredService<RemoteConnectionState>();
            connectionState.StatusChanged += async (_, status) =>
            {
                // A server that is only out of reach comes back by itself; signing in is for a token it refuses.
                if (status != ConnectionStatus.Disconnected || _signingIn || !await IsTokenRefusedAsync(_serviceProvider).ConfigureAwait(true)) return;
                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    if (_signingIn) return;
                    var principal = _serviceProvider.GetRequiredService<DesktopPrincipalAccessor>();
                    var previousUser = principal.UserId;
                    MainWindow?.Hide();
                    var userId = await RunLoginWindowAsync(desktop, _serviceProvider, principal).ConfigureAwait(true);
                    SovrantUserId = userId;
                    await Sovrant.Desktop.Adapters.ThemePreference.ApplySavedAsync(_serviceProvider, userId).ConfigureAwait(true);
                    // Phase 141: a different user starts on Home; the same user re-authenticating keeps their place.
                    if (!string.Equals(previousUser, userId, StringComparison.Ordinal))
                        _serviceProvider.GetRequiredService<MainViewModel>().GoHome();
                    // Persist and hot-swap the new token.
                    var store = _serviceProvider.GetRequiredService<ICredentialStore>();
                    var remoteOpts = _serviceProvider.GetRequiredService<SovrantRemoteOptions>();
                    var newToken = await store.RetrieveAsync(StoredTokenKey).ConfigureAwait(true);
                    if (!string.IsNullOrEmpty(newToken))
                        remoteOpts.ApiToken = newToken;
                    MainWindow?.Show();
                });
            };
        }

        var mainVm = _serviceProvider.GetRequiredService<MainViewModel>();
        var window = new MainWindow { DataContext = mainVm };
        desktop.MainWindow = window;
        desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
        desktop.ShutdownRequested += (_, _) => ExitApp();
        window.Closed += (_, _) => ExitApp();
        MainWindow = window;
        window.Show();
        // Phase 141: always start on Home, and load it now that someone is signed in rather than on its 30 s timer.
        mainVm.GoHome();
        _ = _serviceProvider.GetRequiredService<UserDashboardViewModel>().RefreshCommand.ExecuteAsync(null);

        if (isRemote)
        {
            // Connect now that someone is signed in; before that the server refuses the token.
            _ = Task.Run(async () =>
            {
                try
                {
                    await _serviceProvider.GetRequiredService<SignalRStreamingClient>().EnsureConnectedAsync().ConfigureAwait(false);
                    await _serviceProvider.GetRequiredService<RemoteToolRegistry>().RefreshAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _serviceProvider.GetRequiredService<ILogger<App>>().LogError(ex, "Could not connect to the server");
                }
                finally
                {
                    RuntimeReady.TrySetResult();
                }
            });
        }
        else
        {
            // Background user/workspace seeding (local mode only — server handles this in remote mode).
            _ = Task.Run(async () =>
            {
                try
                {
                    var userService = _serviceProvider.GetRequiredService<Sovrant.Runtime.Users.IUserService>();
                    var user = await userService.GetAsync(SovrantUserId).ConfigureAwait(false);
                    if (user is null)
                        await userService.CreateAsync(userId: SovrantUserId).ConfigureAwait(false);

                    var workspaceService = _serviceProvider.GetRequiredService<Sovrant.Runtime.Workspaces.IWorkspaceService>();
                    var personal = await workspaceService.GetPersonalAsync(SovrantUserId).ConfigureAwait(false);
                    if (personal is null)
                        await workspaceService.CreatePersonalWorkspaceAsync(SovrantUserId).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    var logger = _serviceProvider.GetRequiredService<ILogger<App>>();
                    logger.LogError(ex, "User/workspace seeding failed");
                }
                finally
                {
                    RuntimeReady.TrySetResult();
                }
            });
        }
    }

    private const string StoredTokenKey = "sovrant.desktop.auth_token";

    private static int s_exiting;

    /// <summary>
    /// Ends the process exactly once. Several events can ask to quit (main window Closed,
    /// ShutdownRequested, the sign-in window), and Environment.Exit isn't safe to call twice.
    /// A background watchdog ends the process if a clean exit stalls, so closing the app never
    /// leaves a windowless process behind.
    /// </summary>
    internal static void ExitApp()
    {
        if (Interlocked.Exchange(ref s_exiting, 1) != 0)
            return;
        var watchdog = new Thread(() =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(5));
            System.Diagnostics.Process.GetCurrentProcess().Kill();
        }) { IsBackground = true, Name = "exit-watchdog" };
        watchdog.Start();
        Environment.Exit(0);
    }

    /// <summary>Phase 158: puts the signed-in person's chosen name, else their email's, on the sidebar chip and their messages.</summary>
    internal static async Task ShowCurrentUserAsync()
    {
        if (Services is null) return;
        var emailOrId = Services.GetRequiredService<DesktopPrincipalAccessor>().Email ?? SovrantUserId;
        // Connected to a server, this app's own preferences are not the person's.
        var name = IsConnectedToServer
            ? null
            : await Sovrant.Runtime.Preferences.PersonName.GetChosenAsync(
                Services.GetRequiredService<Sovrant.Runtime.Preferences.IUserPreferenceStore>(), SovrantUserId).ConfigureAwait(true);
        Services.GetRequiredService<SidebarViewModel>().SetCurrentUser(emailOrId, name);
        Services.GetRequiredService<ActiveContextViewModel>().SetCurrentUser(emailOrId, name);
    }

    /// <summary>
    /// Clears the stored session, hides the main window, re-runs the login flow,
    /// and shows the main window again. Called from Settings → Sign out, and after a password change with
    /// a <paramref name="notice"/> for the sign-in window.
    /// </summary>
    internal static async Task LogoutAsync(string? notice = null)
    {
        if (Services is null) return;

        var store = Services.GetRequiredService<ICredentialStore>();
        await store.DeleteAsync(StoredTokenKey).ConfigureAwait(true);

        var principal = Services.GetRequiredService<DesktopPrincipalAccessor>();
        principal.UserId = null;
        principal.Role = null;
        principal.Email = null;

        if (Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;

        MainWindow?.Hide();

        var authenticatedUserId = await RunLoginWindowAsync(desktop, Services, principal, notice).ConfigureAwait(true);
        SovrantUserId = authenticatedUserId;
        await Sovrant.Desktop.Adapters.ThemePreference.ApplySavedAsync(Services, authenticatedUserId).ConfigureAwait(true);

        await ShowCurrentUserAsync().ConfigureAwait(true);

        // Flush all stale per-user state in the singleton MainViewModel so the new
        // user's role and nav state are applied before the window becomes visible.
        Services.GetRequiredService<MainViewModel>().ResetForUser();

        // Re-apply preferences so the new user's model/provider is loaded. A server uses its own.
        if (!IsConnectedToServer)
            await Services.ApplyUserPreferencesForUserAsync(authenticatedUserId).ConfigureAwait(true);

        // Reload provider profiles in every singleton that caches them so the
        // new user never sees the previous user's providers.
        var sidebar = Services.GetRequiredService<SidebarViewModel>();
        await sidebar.LoadProviderProfilesAsync().ConfigureAwait(true);
        await Services.GetRequiredService<SettingsViewModel>().HydrateFromStoresAsync().ConfigureAwait(true);

        MainWindow?.Show();
        // Phase 141: the next user gets their own greeting and first-visit state on Home.
        Services.GetRequiredService<HomeGuideViewModel>().Reset();
        _ = Services.GetRequiredService<UserDashboardViewModel>().RefreshCommand.ExecuteAsync(null);
    }

    /// <summary>
    /// In remote mode: checks the credential store for a stored bearer token,
    /// validates it against the server's /v1/auth/me endpoint.
    /// Returns the user ID on success, null if login is needed.
    /// </summary>
    private static async Task<string?> TryRestoreRemoteSessionAsync(
        IServiceProvider services, DesktopPrincipalAccessor principal)
    {
        var store = services.GetRequiredService<ICredentialStore>();
        var token = await store.RetrieveAsync(StoredTokenKey).ConfigureAwait(true)
            ?? services.GetRequiredService<SovrantRemoteOptions>().ApiToken;
        if (string.IsNullOrEmpty(token)) return null;

        var remoteOpts = services.GetRequiredService<SovrantRemoteOptions>();
        using var http = new System.Net.Http.HttpClient
        {
            BaseAddress = new Uri(remoteOpts.Url!.TrimEnd('/'))
        };
        http.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        try
        {
            var resp = await http.GetAsync(new Uri("/v1/auth/me", UriKind.Relative)).ConfigureAwait(true);
            if (!resp.IsSuccessStatusCode) return null;

            var json = await resp.Content.ReadAsStringAsync().ConfigureAwait(true);
            var doc = System.Text.Json.JsonDocument.Parse(json);
            var userId = doc.RootElement.TryGetProperty("user_id", out var u) ? u.GetString() : null;
            var role = doc.RootElement.TryGetProperty("role", out var r) ? r.GetString() : "user";
            var email = doc.RootElement.TryGetProperty("email", out var e) ? e.GetString() : null;
            if (userId is null) return null;

            // Hot-swap the stored token into the running options.
            remoteOpts.ApiToken = token;
            principal.UserId = userId;
            principal.Role = role;
            principal.Email = email;
            return userId;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Whether the server answers and says the stored sign-in no longer works.</summary>
    private static async Task<bool> IsTokenRefusedAsync(IServiceProvider services)
    {
        try
        {
            using var http = services.GetRequiredService<System.Net.Http.IHttpClientFactory>().CreateClient("SovrantApi");
            using var response = await http.GetAsync(new Uri("/v1/auth/me", UriKind.Relative)).ConfigureAwait(true);
            return response.StatusCode == System.Net.HttpStatusCode.Unauthorized;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// Checks the credential store for a valid session token.
    /// Returns the user ID if the token resolves successfully, otherwise null.
    /// </summary>
    private static async Task<string?> TryRestoreSessionAsync(
        IServiceProvider services, DesktopPrincipalAccessor principal)
    {
        var store = services.GetRequiredService<ICredentialStore>();
        var plaintext = await store.RetrieveAsync(StoredTokenKey).ConfigureAwait(true);
        if (string.IsNullOrEmpty(plaintext)) return null;

        var tokens = services.GetRequiredService<ITokenService>();
        var resolved = await tokens.ResolveAsync(plaintext).ConfigureAwait(true);
        if (resolved is null) return null;

        principal.UserId = resolved.Token.UserId;
        principal.Role = resolved.Role;

        var userService = services.GetRequiredService<Sovrant.Runtime.Users.IUserService>();
        var user = await userService.GetAsync(resolved.Token.UserId).ConfigureAwait(true);
        principal.Email = user?.Email;

        return resolved.Token.UserId;
    }

    /// <summary>
    /// Shows the login window and waits for the user to authenticate.
    /// Returns the authenticated user ID.
    /// </summary>
    private static async Task<string> RunLoginWindowAsync(
        IClassicDesktopStyleApplicationLifetime desktop, IServiceProvider services,
        DesktopPrincipalAccessor principal, string? notice = null)
    {
        _signingIn = true;
        try { return await SignInAsync(services, principal, notice).ConfigureAwait(true); }
        finally { _signingIn = false; }
    }

    // True while the sign-in window is open, so a server that refuses the old token doesn't open a second one.
    private static bool _signingIn;

    private static async Task<string> SignInAsync(IServiceProvider services, DesktopPrincipalAccessor principal, string? notice)
    {
        var loginVm = services.GetRequiredService<LoginViewModel>();
        await loginVm.InitializeAsync().ConfigureAwait(true);
        loginVm.InfoMessage = notice ?? string.Empty;

        var tcs = new TaskCompletionSource<(string userId, string role, string email)>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        loginVm.LoginSucceeded += (userId, role, email) => tcs.TrySetResult((userId, role, email));

        var loginWindow = new LoginWindow { DataContext = loginVm };

        // Closing the sign-in window without signing in quits the app. This used to call
        // desktop.Shutdown() from Closing, which closes every window, including this one, so
        // Closing fired again and recursed until the process crashed with a stack overflow.
        loginWindow.Closed += (_, _) =>
        {
            if (!tcs.Task.IsCompleted)
                ExitApp();
        };

        loginWindow.Show();

        var (userId, role, email) = await tcs.Task.ConfigureAwait(true);
        loginWindow.Close();

        principal.UserId = userId;
        principal.Role = role;
        principal.Email = email;
        return userId;
    }

    /// <summary>
    /// Shows the setup wizard as a modal dialog before the main app loads.
    /// The wizard writes credentials/preferences/profile rows to the DB +
    /// credential store via DI services and hot-swaps the running
    /// <see cref="SovrantConfig"/>; no on-disk JSON file is touched.
    /// </summary>
    private static async Task RunSetupWizardAsync(
        IClassicDesktopStyleApplicationLifetime desktop, IServiceProvider services)
    {
        var setupVm = ActivatorUtilities.CreateInstance<SetupWizardViewModel>(services);

        var wizardWindow = new Window
        {
            Title = "Sovrant — Setup",
            Width = 540,
            Height = 620,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            CanResize = false,
            Content = new SetupWizardOverlay { DataContext = setupVm },
        };

        // Close the window when the wizard finishes.
        setupVm.SetupCompleted += () =>
            Dispatcher.UIThread.Post(() => wizardWindow.Close());

        // Closing the wizard without completing setup quits the app. Done from Closed, not Closing:
        // desktop.Shutdown() inside Closing re-closed this window and recursed into a stack overflow.
        wizardWindow.Closed += (_, _) =>
        {
            if (setupVm.IsVisible)
                ExitApp();
        };

        wizardWindow.Show();

        // Wait for the window to close (either wizard completed or user closed it).
        var tcs = new TaskCompletionSource();
        wizardWindow.Closed += (_, _) => tcs.TrySetResult();
        await tcs.Task;
    }
}
