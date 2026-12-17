using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;
using MudBlazor;
using System.Net.Http.Json;
using My.Client.Extensions;
using My.Client.Services;
using My.Client.Theme;
using My.Shared.Constants;
using My.Shared.Dtos.Expenses;
using My.Shared.Dtos.GoogleCalendar;
using My.Shared.Dtos.UserSettings;
using My.Shared.Rules;

namespace My.Client.Pages.Settings
{
    public partial class Settings : IDisposable
    {
        private static readonly List<string> AllTimeZones =
            UserTimeZoneRules.GetSelectableTimeZoneIds().ToList();

        private static string EventColorSelectStyle(string? colorId)
        {
            var hex = GoogleEventColors.HexFor(colorId) ?? "#9e9e9e";
            return $"--event-color-swatch:{hex}";
        }

        private bool isLoading = true;
        private int activeTab;
        private bool preferencesReady;
        private int persistGeneration;
        private CancellationTokenSource? persistCts;
        private readonly SemaphoreSlim persistLock = new(1, 1);
        private bool use24HourTime;
        private TimeSpan? defaultStartTime = DefaultStartTimeRules.DefaultTimeOfDay;
        private string? selectedTimeZone;

        private bool isGoogleConnected;
        private bool isGoogleLiveSyncActive = true;
        private string? googleEmail;
        private bool publishToGoogle;
        private bool importFromGoogle;
        private bool availabilityOnlySync;
        private bool removeExcludedEvents;
        private string? matchedColorId;
        private string? unmatchedColorId;
        private ProjectColorSource projectColorSource;
        private bool isGoogleBusy;
        private string? googleError;
        private bool hasExpensesAccess;
        private bool hasCrmAccess;
        private bool? crmFollowPersonalDefault;
        private bool crmNotifyOnFollowedActivity = true;
        private bool hasExpenseSignature;
        private string expenseHomeStreet = "";
        private string expenseHomeCityLine = "";
        private string expenseHomeCountry = "";
        private string expenseDefaultCurrency = "";
        private string expenseEditorView = ExpenseCurrencyRules.EditorDetail;
        private string expenseCurrencyLayout = ExpenseCurrencyRules.LayoutMixed;
        private List<ExpenseCurrencyDto> profileCurrencies = [];

        // "Pull missed events from Google" state — date range defaults to last 30 days.
        private DateTime? pullFromDate = DateTime.Today.AddDays(-30);
        private DateTime? pullToDate = DateTime.Today;
        private bool isPullingFromGoogle;
        private CalendarPullResultDto? pullResult;

        [CascadingParameter]
        private Task<AuthenticationState> AuthenticationStateTask { get; set; } = null!;

        [CascadingParameter(Name = "SetPageTitle")]
        private Action<string>? SetPageTitle { get; set; }

        [Inject]
        private UserSettingsService SettingsService { get; set; } = null!;

        [Inject]
        private NavigationManager Navigation { get; set; } = null!;

        [Inject]
        private IHttpClientFactory ClientFactory { get; set; } = null!;

        [Inject]
        private ISnackbar Snackbar { get; set; } = null!;

        [Inject]
        private IDialogService DialogService { get; set; } = null!;

        [Inject]
        private ThemeService Theme { get; set; } = null!;

        [Inject]
        private AppSettingsCache AppSettingsCache { get; set; } = null!;

        [Inject]
        private IJSRuntime JS { get; set; } = null!;

        protected override async Task OnInitializedAsync()
        {
            var authState = await AuthenticationStateTask;
            if (authState.User.Identity is not { IsAuthenticated: true })
            {
                Navigation.NavigateTo($"{Navigation.BaseUri}auth/login", true);
                return;
            }

            SetPageTitle?.Invoke("Settings");
            hasExpensesAccess = Constants.Roles.HasScopedAccess(
                authState.User, Constants.Scopes.Expenses);
            hasCrmAccess = Constants.Roles.HasCrmRead(authState.User);

            await Theme.InitAsync();
            Theme.Changed += OnThemeChanged;

            await RestoreGoogleConnectErrorFromSessionAsync();
            await HandleGoogleRedirectIfPresent();
            await LoadSettings();

            isLoading = false;
        }

        private async Task SetTheme(ThemeMode mode) => await Theme.SetAsync(mode);

        private void OnThemeChanged() => InvokeAsync(StateHasChanged);

        public void Dispose()
        {
            Theme.Changed -= OnThemeChanged;
            persistCts?.Cancel();
            persistCts?.Dispose();
        }

        private async Task LoadSettings()
        {
            preferencesReady = false;
            try
            {
                SettingsService.InvalidateCache();
                var settings = await SettingsService.GetSettingsAsync();
                ApplySettingsToUi(settings);
                await LoadExpenseCurrenciesAsync();
                if (TryInferCurrency())
                    await PersistNow();
                preferencesReady = true;
            }
            catch (Exception ex)
            {
                Snackbar.AddApiError(ex, "Couldn't load your settings.");
            }
        }

        private void ApplySettingsToUi(UserSettingsDto settings)
        {
            if (settings.IsGoogleCalendarConnected
                && googleError != null
                && googleError.Contains("Could not complete Google Calendar connection", StringComparison.OrdinalIgnoreCase))
                googleError = null;

            use24HourTime = settings.Use24HourTime;
            defaultStartTime = DefaultStartTimeRules.Resolve(settings.DefaultStartTimeMinutes);
            selectedTimeZone = settings.TimeZone;
            isGoogleConnected = settings.IsGoogleCalendarConnected;
            isGoogleLiveSyncActive = settings.IsGoogleCalendarLiveSyncActive;
            googleEmail = settings.GoogleCalendarEmail;
            publishToGoogle = settings.PublishToGoogleCalendar;
            importFromGoogle = settings.ImportFromGoogleCalendar;
            availabilityOnlySync = settings.GoogleCalendarAvailabilityOnly;
            removeExcludedEvents = settings.GoogleCalendarRemoveExcludedEvents;
            matchedColorId = settings.TymeEventColorId;
            unmatchedColorId = settings.TymeUnmatchedEventColorId;
            projectColorSource = settings.ProjectColorSource;
            hasExpenseSignature = settings.HasExpenseSignature;
            (expenseHomeStreet, expenseHomeCityLine, expenseHomeCountry) = ExpenseReportRules.SplitHomeAddress(settings.ExpenseHomeAddress);
            expenseDefaultCurrency = ExpenseCurrencyRules.OptionalCode(settings.ExpenseDefaultCurrencyCode) ?? "";
            expenseEditorView = ExpenseCurrencyRules.NormalizeView(settings.ExpenseEditorView);
            expenseCurrencyLayout = ExpenseCurrencyRules.NormalizeLayout(settings.ExpenseCurrencyLayout);
            crmFollowPersonalDefault = settings.CrmFollowPersonalDefault;
            crmNotifyOnFollowedActivity = settings.CrmNotifyOnFollowedActivity;
        }

        private async Task LoadExpenseCurrenciesAsync()
        {
            if (!hasExpensesAccess)
                return;
            try
            {
                var client = ClientFactory.CreateClient(Constants.API.ClientName);
                var context = await client.GetFromJsonAsync<ExpenseContextDto>(Constants.API.Expenses.Context);
                profileCurrencies = context?.Currencies?.ToList() ?? [];
            }
            catch (Exception ex)
            {
                Snackbar.AddApiError(ex, "Couldn't load currencies.");
            }
        }

        private IEnumerable<ExpenseCurrencyDto> ProfileCurrencyOptions
        {
            get
            {
                if (string.IsNullOrEmpty(expenseDefaultCurrency) || profileCurrencies.Any(row =>
                        string.Equals(row.Code, expenseDefaultCurrency, StringComparison.Ordinal)))
                    return profileCurrencies;
                return profileCurrencies.Append(new ExpenseCurrencyDto
                {
                    Code = expenseDefaultCurrency,
                    Name = expenseDefaultCurrency
                });
            }
        }

        private Task SetExpenseDefaultCurrency(string? value)
        {
            expenseDefaultCurrency = ExpenseCurrencyRules.OptionalCode(value) ?? "";
            if (expenseDefaultCurrency.Length == 0)
                TryInferCurrency();
            return PersistNow();
        }

        private Task SetHomeCountryAsync(string? value)
        {
            expenseHomeCountry = value?.Trim() ?? "";
            TryInferCurrency();
            return PersistDebounced();
        }

        private Task<IEnumerable<string>> SearchCountries(string? value, CancellationToken token)
        {
            var names = ExpenseAddressCurrencyRules.CountryNames;
            if (string.IsNullOrWhiteSpace(value))
                return Task.FromResult<IEnumerable<string>>(names);
            var matches = names.Where(name => name.Contains(value.Trim(), StringComparison.OrdinalIgnoreCase));
            return Task.FromResult<IEnumerable<string>>(matches);
        }

        /// <summary>
        /// Fills a blank default currency from the home country when that currency is in the catalog.
        /// A currency the person already chose is left alone. An unknown country stays blank.
        /// </summary>
        private bool TryInferCurrency()
        {
            if (!string.IsNullOrEmpty(expenseDefaultCurrency))
                return false;
            var code = ExpenseAddressCurrencyRules.CurrencyForCountry(expenseHomeCountry);
            if (code == null || !profileCurrencies.Any(row =>
                    row.IsActive
                    && string.Equals(row.Code, code, StringComparison.Ordinal)))
                return false;
            expenseDefaultCurrency = code;
            return true;
        }

        private Task PersistNow()
        {
            if (!publishToGoogle && !importFromGoogle)
                availabilityOnlySync = false;
            return PersistPreferenceAsync(debounce: false);
        }

        private Task OnAvailabilityOnlyChanged(bool value)
        {
            availabilityOnlySync = value;
            return PersistNow();
        }

        private Task PersistDebounced() => PersistPreferenceAsync(debounce: true);

        private string CrmFollowPersonalDefaultOption => crmFollowPersonalDefault switch
        {
            true => "follow",
            false => "unfollow",
            null => "inherit"
        };

        private Task SetCrmFollowPersonalDefaultOption(string value)
        {
            crmFollowPersonalDefault = value switch
            {
                "follow" => true,
                "unfollow" => false,
                _ => null
            };
            return PersistNow();
        }

        private Task SetCrmNotifyOnFollowedActivity(bool value)
        {
            crmNotifyOnFollowedActivity = value;
            return PersistNow();
        }

        private Task PersistTimeZone()
        {
            if (!IsSelectableTimeZone(selectedTimeZone))
                return Task.CompletedTask;
            return PersistPreferenceAsync(debounce: true);
        }

        private static bool IsSelectableTimeZone(string? timeZone) =>
            !string.IsNullOrWhiteSpace(timeZone)
            && AllTimeZones.Contains(timeZone, StringComparer.OrdinalIgnoreCase);

        private async Task PersistPreferenceAsync(bool debounce)
        {
            if (!preferencesReady)
                return;

            var generation = Interlocked.Increment(ref persistGeneration);
            persistCts?.Cancel();
            persistCts?.Dispose();
            persistCts = new CancellationTokenSource();
            var token = persistCts.Token;

            if (debounce)
            {
                try
                {
                    await Task.Delay(400, token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }

            await persistLock.WaitAsync();
            try
            {
                if (generation != persistGeneration || token.IsCancellationRequested)
                    return;

                await SettingsService.UpdateSettingsAsync(BuildUpdateDto());
            }
            catch (OperationCanceledException)
            {
                // Replaced by a newer change.
            }
            catch (Exception ex)
            {
                Snackbar.AddApiError(ex, "Couldn't save settings.");
                try
                {
                    ApplySettingsToUi(await SettingsService.GetSettingsAsync());
                    await InvokeAsync(StateHasChanged);
                }
                catch
                {
                    // Cache still has the last successful values; UI already reverted if Apply ran.
                }
            }
            finally
            {
                persistLock.Release();
            }
        }

        private UpdateUserSettingsDto BuildUpdateDto()
        {
            var timeZone = IsSelectableTimeZone(selectedTimeZone)
                ? selectedTimeZone
                : SettingsService.TimeZone;

            return new UpdateUserSettingsDto
            {
                Use24HourTime = use24HourTime,
                DefaultStartTimeMinutes = DefaultStartTimeRules.FromTimeSpan(
                    defaultStartTime ?? DefaultStartTimeRules.DefaultTimeOfDay),
                TimeZone = timeZone,
                PublishToGoogleCalendar = publishToGoogle,
                ImportFromGoogleCalendar = importFromGoogle,
                GoogleCalendarAvailabilityOnly = (publishToGoogle || importFromGoogle) && availabilityOnlySync,
                GoogleCalendarRemoveExcludedEvents = removeExcludedEvents,
                TymeEventColorId = matchedColorId,
                TymeUnmatchedEventColorId = unmatchedColorId,
                ProjectColorSource = projectColorSource,
                FavoriteIntranetPageIds = SettingsService.FavoriteIntranetPageIds,
                ExpenseHomeAddress = ExpenseReportRules.CombineHomeAddress(expenseHomeStreet, expenseHomeCityLine, expenseHomeCountry),
                ExpenseDefaultCurrencyCode = ExpenseCurrencyRules.OptionalCode(expenseDefaultCurrency),
                ExpenseEditorView = expenseEditorView,
                ExpenseCurrencyLayout = expenseCurrencyLayout,
                CrmFollowPersonalDefault = crmFollowPersonalDefault,
                CrmNotifyOnFollowedActivity = crmNotifyOnFollowedActivity
            };
        }

        private Task<IEnumerable<string>> SearchTimeZones(string? value, CancellationToken token)
        {
            if (string.IsNullOrWhiteSpace(value))
                return Task.FromResult(AllTimeZones.AsEnumerable());

            var results = AllTimeZones
                .Where(tz => tz.Contains(value, StringComparison.OrdinalIgnoreCase));
            return Task.FromResult(results);
        }

        private string BuildRedirectUri() => $"{Navigation.BaseUri.TrimEnd('/')}/settings";

        private async Task ConnectGoogle()
        {
            isGoogleBusy = true;
            googleError = null;
            try
            {
                // Stored token: restart the watch here. Google's consent page is only
                // opened when there is no token, or Google has rejected it.
                var client = ClientFactory.CreateClient(Constants.API.ClientName);
                var resp = await client.PostAsync(Constants.API.GoogleCalendar.Resume, null);
                if (!resp.IsSuccessStatusCode)
                {
                    googleError = await resp.Content.ReadAsStringAsync();
                    if (string.IsNullOrWhiteSpace(googleError))
                        googleError = "Couldn't start Google Calendar sync.";
                    Snackbar.Add(googleError, Severity.Error);
                    isGoogleBusy = false;
                    return;
                }

                var resume = await resp.Content.ReadFromJsonAsync<GoogleCalendarResumeResultDto>();
                if (resume?.NeedsConsent == true)
                {
                    await SettingsService.InitiateGoogleConnectAsync(Navigation.Uri, forceConsent: true);
                    return;
                }

                if (!string.IsNullOrWhiteSpace(resume?.Error))
                {
                    googleError = resume.Error;
                    Snackbar.Add(resume.Error, Severity.Warning);
                    isGoogleBusy = false;
                    return;
                }

                SettingsService.InvalidateCache();
                Snackbar.Add("Google Calendar sync is running.", Severity.Success);
                await LoadSettings();
                isGoogleBusy = false;
            }
            catch (Exception ex)
            {
                googleError = ex.Message;
                Snackbar.Add(ex.Message, Severity.Error);
                isGoogleBusy = false;
                await SettingsService.ConsumeGoogleCalendarConsentForcedAsync();
            }
        }

        private async Task DisconnectGoogle()
        {
            var parameters = new DialogParameters<DisconnectGoogleDialog>();
            var dialog = await DialogService.ShowAsync<DisconnectGoogleDialog>("Stop Calendar sync", parameters,
                new DialogOptions { MaxWidth = MaxWidth.ExtraSmall, FullWidth = true });
            var result = await dialog.Result;
            if (result is null || result.Canceled)
                return;

            isGoogleBusy = true;
            googleError = null;
            try
            {
                var client = ClientFactory.CreateClient(Constants.API.ClientName);
                var resp = await client.PostAsync(Constants.API.GoogleCalendar.Disconnect, null);
                if (!resp.IsSuccessStatusCode)
                {
                    googleError = await resp.Content.ReadAsStringAsync();
                    if (string.IsNullOrWhiteSpace(googleError))
                        googleError = "Couldn't stop Calendar sync.";
                    Snackbar.Add(googleError, Severity.Error);
                }
                else
                {
                    // Do not clear this flag — clearing it made Index auto-reconnect
                    // on the next page load, which re-ran import over deleted Google
                    // copies and wiped Tyme. Manual Connect from this page still works.
                    await SettingsService.MarkGoogleCalendarDisconnectedAsync();
                    SettingsService.InvalidateCache();
                    Snackbar.Add("Calendar sync stopped.", Severity.Success);
                    await LoadSettings();
                }
            }
            catch (Exception ex)
            {
                googleError = ex.Message;
                Snackbar.Add(ex.Message, Severity.Error);
            }
            isGoogleBusy = false;
        }

        /// <summary>
        /// Self-service "fix-it" path: re-scan the user's primary Google calendar over a
        /// date range and import any slug-tagged events Tyme missed (typically because
        /// a webhook delivery was lost). Idempotent — already-imported events are
        /// updated in place. The endpoint defaults to the caller, so no userId param.
        /// </summary>
        private async Task PullFromGoogle()
        {
            if (pullFromDate is null || pullToDate is null) return;
            if (pullToDate.Value.Date < pullFromDate.Value.Date)
            {
                Snackbar.Add("'To' must be on or after 'From'.", Severity.Warning);
                return;
            }

            isPullingFromGoogle = true;
            pullResult = null;
            StateHasChanged();

            try
            {
                var client = ClientFactory.CreateClient(Constants.API.ClientName);
                var url = Constants.API.GoogleCalendar.ConstructPullFromGoogle(pullFromDate.Value, pullToDate.Value);
                var resp = await client.PostAsync(url, null);
                if (resp.IsSuccessStatusCode)
                {
                    pullResult = await resp.Content.ReadFromJsonAsync<CalendarPullResultDto>();
                }
                else
                {
                    pullResult = new CalendarPullResultDto
                    {
                        Error = await resp.Content.ReadAsStringAsync()
                    };
                }
            }
            catch (Exception ex)
            {
                Snackbar.AddApiError(ex, "Couldn't pull missed events.");
            }
            isPullingFromGoogle = false;
        }

        private async Task HandleGoogleRedirectIfPresent()
        {
            var code = GetQueryParam("code");
            if (string.IsNullOrEmpty(code))
            {
                var oauthMsg = GoogleCalendarConnectRules.ExplainOauthRedirectError(
                    GetQueryParam("error"), GetQueryParam("error_description"));
                if (oauthMsg == null)
                    return;
                // A cancelled consent page must not leave the one-shot flag set.
                await SettingsService.ConsumeGoogleCalendarConsentForcedAsync();
                activeTab = 1;
                googleError = oauthMsg;
                try
                {
                    await JS.InvokeVoidAsync("sessionStorage.setItem", "googleConnectError", googleError);
                }
                catch { /* non-fatal */ }
                Navigation.NavigateTo($"{Navigation.BaseUri.TrimEnd('/')}/settings", replace: true);
                return;
            }

            activeTab = 1;
            bool navigateToSettings = true;
            var isDrive = false;
            var isAppDrive = false;
            try
            {
                var kind = await JS.InvokeAsync<string?>("localStorage.getItem", GoogleOAuthConnectKindRules.LocalStorageKey);
                isDrive = GoogleOAuthConnectKindRules.IsDrive(kind);
                isAppDrive = GoogleOAuthConnectKindRules.IsAppDrive(kind);
                await JS.InvokeVoidAsync("localStorage.removeItem", GoogleOAuthConnectKindRules.LocalStorageKey);
            }
            catch { /* prerender / blocked storage — treat as Calendar */ }

            try
            {
                var client = ClientFactory.CreateClient(Constants.API.ClientName);
                var callback = isAppDrive
                    ? Constants.API.AppDrive.Callback
                    : isDrive
                        ? Constants.API.GoogleDrive.Callback
                        : Constants.API.GoogleCalendar.Callback;
                var consentAlreadyForced = !isDrive && !isAppDrive
                    && await SettingsService.ConsumeGoogleCalendarConsentForcedAsync();
                var resp = await client.PostAsJsonAsync(callback, new
                {
                    code,
                    redirectUri = BuildRedirectUri(),
                    consentAlreadyForced
                });

                if (resp.IsSuccessStatusCode)
                {
                    if (isAppDrive)
                    {
                        Snackbar.Add("App Drive connected.", Severity.Success);
                    }
                    else if (isDrive)
                    {
                        Snackbar.Add("Google Drive connected.", Severity.Success);
                        SettingsService.InvalidateCache();
                    }
                    else
                    {
                        var result = await resp.Content.ReadFromJsonAsync<GoogleCalendarConnectResultDto>();
                        SettingsService.InvalidateCache();
                        if (result?.NeedsConsent == true)
                        {
                            await SettingsService.InitiateGoogleConnectAsync(Navigation.Uri, forceConsent: true);
                            return;
                        }

                        var driveReconnectNeeded = result?.DriveReconnectNeeded == true;
                        var syncNotStarted = result?.SyncNotStarted == true;
                        if (syncNotStarted)
                        {
                            Snackbar.Add(
                                driveReconnectNeeded
                                    ? "Google Calendar reconnected, but live sync still isn't working and " +
                                      "Intranet Drive needs to be reconnected. Try reconnecting Calendar again in a few minutes."
                                    : "Google Calendar connected, but live sync could not be started. " +
                                      "Try reconnecting again in a few minutes.",
                                Severity.Warning);
                        }
                        else
                        {
                            Snackbar.Add("Google Calendar connected.", Severity.Success);
                            if (driveReconnectNeeded)
                            {
                                Snackbar.Add(
                                    "Calendar sync is back, but the connection had to be replaced — " +
                                    "Intranet Drive needs to be reconnected.",
                                    Severity.Warning);
                            }
                        }
                        await RunBackfillIfConfiguredAsync(client);
                    }

                    // Route 2: return to dashboard / Intranet / App Settings instead of stranding here.
                    try
                    {
                        var returnUrl = await JS.InvokeAsync<string?>("localStorage.getItem", "postGoogleConnectReturnUrl");
                        if (!string.IsNullOrWhiteSpace(returnUrl))
                        {
                            await JS.InvokeVoidAsync("localStorage.removeItem", "postGoogleConnectReturnUrl");
                            navigateToSettings = false;
                            Navigation.NavigateTo(returnUrl, replace: true);
                        }
                        else if (isAppDrive)
                        {
                            navigateToSettings = false;
                            Navigation.NavigateTo("/admin/appsettings", replace: true);
                        }
                    }
                    catch { /* ignore, fall through to normal settings landing */ }
                }
                else
                {
                    googleError = await resp.Content.ReadAsStringAsync();
                }
            }
            catch (Exception ex)
            {
                googleError = ex.Message;
            }
            finally
            {
                if (navigateToSettings)
                {
                    // Strip OAuth params so a refresh doesn't re-submit them. Persist any
                    // error first — this navigation recreates the component and would
                    // otherwise drop googleError before the user sees it.
                    if (!string.IsNullOrEmpty(googleError))
                    {
                        try
                        {
                            await JS.InvokeVoidAsync("sessionStorage.setItem", "googleConnectError", googleError);
                        }
                        catch { /* non-fatal */ }
                    }

                    Navigation.NavigateTo($"{Navigation.BaseUri.TrimEnd('/')}/settings", replace: true);
                }
            }
        }

        private async Task RestoreGoogleConnectErrorFromSessionAsync()
        {
            try
            {
                var stored = await JS.InvokeAsync<string?>("sessionStorage.getItem", "googleConnectError");
                if (!string.IsNullOrWhiteSpace(stored))
                {
                    googleError = stored;
                    activeTab = 1;
                    await JS.InvokeVoidAsync("sessionStorage.removeItem", "googleConnectError");
                }
            }
            catch { /* JS interop may not be ready during prerender */ }
        }

        /// <summary>
        /// Reads the workspace AppSettings (TymeCalendarBackfillDefaultDays + …PromptUser).
        /// If prompt is enabled, asks the user for a date range; if disabled, runs the
        /// backfill silently with the default lookback. A 0-day default skips backfill
        /// entirely. Failures are surfaced as a snackbar but never block the connect.
        /// </summary>
        private async Task RunBackfillIfConfiguredAsync(HttpClient client)
        {
            SettingsService.InvalidateCache();
            var acknowledged = false;
            try
            {
                var userSettings = await SettingsService.GetSettingsAsync();
                acknowledged = userSettings.CalendarBackfillPromptAcknowledged;
            }
            catch
            {
                // Settings load can fail on Function cold start. The connect already
                // succeeded — still ask about sync rather than skipping the dialog.
            }
            if (acknowledged)
                return;

            int defaultDays = 30;
            bool promptUser = true;
            try
            {
                var settings = await AppSettingsCache.GetAsync();
                var daysSetting = settings.FirstOrDefault(s => s.Key == Constants.SettingKeys.TymeCalendarBackfillDefaultDays);
                if (daysSetting != null && int.TryParse(daysSetting.Value, out var d) && d >= 0) defaultDays = d;

                var promptSetting = settings.FirstOrDefault(s => s.Key == Constants.SettingKeys.TymeCalendarBackfillPromptUser);
                if (promptSetting != null && bool.TryParse(promptSetting.Value, out var p)) promptUser = p;
            }
            catch
            {
                // If AppSettings fail to load, fall through to defaults — backfill should
                // be a courtesy, never a connect blocker.
            }

            if (defaultDays <= 0 && !promptUser) return;

            DateTime fromDate;
            DateTime toDate;
            if (promptUser)
            {
                var parameters = new DialogParameters<CalendarBackfillDialog>
                {
                    { x => x.DefaultDays, defaultDays }
                };
                // "Sync your tasks?" also surfaces the two ongoing sync toggles (Publish/Import),
                // not just the one-time historical backfill — both default to true server-side,
                // so without asking here they'd start syncing silently the moment the user
                // connects. See CalendarBackfillDialog's class-level comment for the full why.
                var dialog = await DialogService.ShowAsync<CalendarBackfillDialog>("Sync your tasks?", parameters,
                    new DialogOptions { MaxWidth = MaxWidth.ExtraSmall, FullWidth = true });
                var result = await dialog.Result;
                if (result is null || result.Canceled || result.Data is not CalendarBackfillDialog.BackfillChoice choice)
                    return;

                // Persist the toggle choice regardless of whether a backfill range follows —
                // a user who turns off both switches and hits "Save preferences" still needs
                // that decision saved, not silently discarded.
                await SettingsService.UpdateGoogleCalendarSyncPreferencesAsync(
                    choice.PublishToGoogle, choice.ImportFromGoogle, choice.AvailabilityOnly);

                if (choice.Range is null)
                {
                    await AcknowledgeBackfillPromptAsync(client);
                    return;
                }

                fromDate = choice.Range.From;
                toDate = choice.Range.To;
            }
            else
            {
                fromDate = DateTime.Today.AddDays(-defaultDays);
                toDate = DateTime.Today;
            }

            var snackbarKey = Snackbar.Add("Pushing your tracked tasks to your Google calendar…", Severity.Info,
                cfg => { cfg.RequireInteraction = true; cfg.HideTransitionDuration = 0; });
            try
            {
                var url = $"{Constants.API.GoogleCalendar.Backfill}?from={fromDate:yyyy-MM-dd}&to={toDate:yyyy-MM-dd}";
                var resp = await client.PostAsync(url, null);
                if (snackbarKey != null) Snackbar.Remove(snackbarKey);
                if (resp.IsSuccessStatusCode)
                {
                    var summary = await resp.Content.ReadFromJsonAsync<CalendarBackfillResultDto>();
                    if (summary != null)
                    {
                        var msg = summary.Failed > 0
                            ? $"Synced {summary.Created} tasks (skipped {summary.Skipped}, {summary.Failed} failed)."
                            : $"Synced {summary.Created} tasks (skipped {summary.Skipped}).";
                        Snackbar.Add(msg, summary.Failed > 0 ? Severity.Warning : Severity.Success);
                    }

                    await AcknowledgeBackfillPromptAsync(client);
                }
                else
                {
                    Snackbar.Add("Calendar backfill failed: " + await resp.Content.ReadAsStringAsync(), Severity.Warning);
                }
            }
            catch (Exception ex)
            {
                if (snackbarKey != null) Snackbar.Remove(snackbarKey);
                Snackbar.AddApiError(ex, "Calendar backfill failed.");
            }
        }

        private async Task AcknowledgeBackfillPromptAsync(HttpClient client)
        {
            try
            {
                var resp = await client.PostAsync(Constants.API.GoogleCalendar.AcknowledgeBackfillPrompt, null);
                resp.EnsureSuccessStatusCode();
                SettingsService.InvalidateCache();
            }
            catch
            {
                // Non-fatal — worst case the user sees the prompt again on a future reconnect.
            }
        }

        private string? GetQueryParam(string key)
        {
            var uri = Navigation.ToAbsoluteUri(Navigation.Uri);
            if (string.IsNullOrEmpty(uri.Query)) return null;
            foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var idx = pair.IndexOf('=');
                var k = idx > 0 ? pair.Substring(0, idx) : pair;
                if (string.Equals(k, key, StringComparison.Ordinal))
                    return idx > 0 ? Uri.UnescapeDataString(pair.Substring(idx + 1)) : string.Empty;
            }
            return null;
        }

        private class AuthUrlResponse
        {
            public string? Url { get; set; }
        }

        private static string ProjectColorSourceCaption(ProjectColorSource source) => source switch
        {
            ProjectColorSource.GroupThenOrganization =>
                "Use the project group's color. Falls back to the organization's color when the project has no group.",
            ProjectColorSource.Organization =>
                "Always use the organization's color, regardless of project group.",
            ProjectColorSource.ProjectGroup =>
                "Always use the project group's color. Ungrouped projects get no color.",
            ProjectColorSource.None =>
                "Hide project color indicators everywhere.",
            _ => string.Empty,
        };
    }
}
