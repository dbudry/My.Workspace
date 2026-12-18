using FluentValidation;
using Azure.Storage.Blobs;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using System.Security.Claims;
using System.Text.RegularExpressions;
using My.Functions.Helpers;
using My.Shared.Constants;
using My.Shared.Dtos.GoogleCalendar;
using My.Shared.Dtos.Query;
using My.Shared.Rules;
using My.Shared.Validation;
using My.DAL.Data;
using My.DAL.Models;
using My.DAL.Repository;
using My.Functions.Services;

namespace My.Functions
{
    public class GoogleCalendarFunction
    {
        // Google's reserved alias for the authenticated user's own primary calendar.
        // We bind every Tyme integration to this instead of creating a dedicated "Tyme"
        // sub-calendar — see docs/initiatives/personal-calendar-migration.md.
        private const string PrimaryCalendarId = "primary";

        /// <summary>
        /// Matches a bracketed project-slug tag anywhere in the event title, e.g. "[bw]".
        /// Single token; group 1 is the project slug. Case-insensitive.
        /// </summary>
        private static readonly Regex SlugTagPattern =
            new(@"\[\s*([a-z0-9]+)\s*\]", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static string? FirstSlugTag(string? summary)
        {
            if (string.IsNullOrWhiteSpace(summary)) return null;
            var match = SlugTagPattern.Match(summary);
            return match.Success ? match.Groups[1].Value : null;
        }

        private readonly IRepository<UserSettings> settingsRepository;
        private readonly IRepository<TrackedTask> taskRepository;
        private readonly IRepository<Project> projectRepository;
        private readonly IRepository<TimeSubmission> submissionRepository;
        private readonly ApplicationDbContext dbContext;
        private readonly GoogleCalendarService google;
        private readonly GoogleTokenEncryptor encryptor;
        private readonly TeamAvailabilityPublisher teamAvailabilityPublisher;
        private readonly GoogleCalendarImportQueue importQueue;
        private readonly BlobServiceClient blobService;
        private readonly IMemoryCache cache;
        private readonly ILogger<GoogleCalendarFunction> logger;
        private readonly RedirectUriQueryValidator redirectUriValidator;
        private readonly IValidator<GoogleCalendarCallbackDto> callbackValidator;
        private readonly IValidator<DateRangeQueryDto> dateRangeValidator;

        public GoogleCalendarFunction(
            IRepositoryFactory repositoryFactory,
            ApplicationDbContext dbContext,
            GoogleCalendarService google,
            GoogleTokenEncryptor encryptor,
            TeamAvailabilityPublisher teamAvailabilityPublisher,
            GoogleCalendarImportQueue importQueue,
            BlobServiceClient blobService,
            IMemoryCache cache,
            ILogger<GoogleCalendarFunction> logger,
            RedirectUriQueryValidator redirectUriValidator,
            IValidator<GoogleCalendarCallbackDto> callbackValidator,
            IValidator<DateRangeQueryDto> dateRangeValidator)
        {
            settingsRepository = repositoryFactory.GetRepository<UserSettings>();
            taskRepository = repositoryFactory.GetRepository<TrackedTask>();
            projectRepository = repositoryFactory.GetRepository<Project>();
            submissionRepository = repositoryFactory.GetRepository<TimeSubmission>();
            this.dbContext = dbContext;
            this.google = google;
            this.encryptor = encryptor;
            this.teamAvailabilityPublisher = teamAvailabilityPublisher;
            this.importQueue = importQueue;
            this.blobService = blobService;
            this.cache = cache;
            this.logger = logger;
            this.redirectUriValidator = redirectUriValidator;
            this.callbackValidator = callbackValidator;
            this.dateRangeValidator = dateRangeValidator;
        }

        private async Task<bool> IsMonthSubmittedAsync(string userId, int year, int month)
        {
            var rows = await submissionRepository.Get(s => s.UserId == userId && s.Year == year && s.Month == month);
            return rows.Any();
        }

        private async Task<double> GetWorkdayHoursAsync()
        {
            var row = await dbContext.AppSettings.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Key == Constants.SettingKeys.WorkdayHours);
            return AllDayEntryRules.ParseWorkdayHours(row?.Value);
        }

        /// <summary>
        /// Stores Google's instant as true UTC (Kind=Utc). Display maps UTC → UserSettings.TimeZone;
        /// <c>GoogleEventTimeRules.FormatForGoogle</c> converts back to wall clock + IANA zone.
        /// No actual conversion happens here — the value already comes in as a UTC instant from
        /// <c>CalendarEventDateRules.Parse</c>; this just guarantees the Kind is stamped correctly.
        /// </summary>
        private static DateTime StampAsUtc(DateTime utc) =>
            DateTime.SpecifyKind(utc, DateTimeKind.Utc);

        [Function("GetGoogleCalendarAuthUrl")]
        public async Task<IActionResult> GetAuthUrlAsync(
            [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "googlecalendar/authurl")] HttpRequestData req)
        {
            var principal = new ClaimsPrincipal(req.Identities);
            var userId = principal.FindFirstValue(Constants.Claims.UserId);
            if (string.IsNullOrEmpty(userId))
                return new UnauthorizedResult();

            if (!google.IsConfigured)
                return new ObjectResult("Google Calendar integration is not configured on the server.") { StatusCode = 503 };

            var redirectUri = req.Query["redirectUri"];
            if (RequestValidator.BadRequestIfInvalid(redirectUriValidator, redirectUri) is { } redirectError)
                return redirectError;

            // Calendar-only consent. Do not send login_hint: with prompt=consent it
            // 500s Google's consent page for some Workspace users. Optional hd hint
            // locks the chooser when the tenant policy has a single domain.
            // prompt=consent only when there is no stored token, or the client is
            // retrying after Google rejected that token.
            var domains = await AuthDomainSettingsLoader.ResolveAsync(dbContext, cache);
            var hostedDomain = GoogleIdentityRules.GetSingleHostedDomainHint(domains);
            var settings = (await settingsRepository.Get(s => s.UserId == userId)).FirstOrDefault();
            var hasToken = !string.IsNullOrEmpty(settings?.GoogleRefreshToken);
            var tokenRejected = string.Equals(req.Query["forceConsent"], "true", StringComparison.OrdinalIgnoreCase);
            var url = google.BuildAuthorizationUrl(
                redirectUri!,
                state: userId,
                hostedDomain,
                forceConsent: GoogleCalendarOAuthRules.ShouldForceConsent(hasToken, tokenRejected));
            return new OkObjectResult(new { url });
        }

        /// <summary>
        /// Restart the watch with the stored refresh token. Connect and Resume both
        /// call this first so a person who already granted Calendar never sees
        /// Google's consent page unless the token is missing or rejected.
        /// </summary>
        [Function("ResumeGoogleCalendarSync")]
        public async Task<IActionResult> ResumeAsync(
            [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "googlecalendar/resume")] HttpRequestData req)
        {
            var principal = new ClaimsPrincipal(req.Identities);
            var userId = principal.FindFirstValue(Constants.Claims.UserId);
            if (string.IsNullOrEmpty(userId))
                return new UnauthorizedResult();

            var settings = (await settingsRepository.Get(s => s.UserId == userId)).FirstOrDefault();
            if (settings == null || string.IsNullOrEmpty(settings.GoogleRefreshToken))
            {
                return new OkObjectResult(new GoogleCalendarResumeResultDto { NeedsConsent = true });
            }

            var reconnecting = string.IsNullOrEmpty(settings.GoogleCalendarId);
            var priorReconnect = CaptureReconnectFields(settings);
            var previousChannelId = settings.GoogleChannelId;
            var previousResourceId = settings.GoogleResourceId;
            if (reconnecting)
            {
                MarkReconnecting(settings);
                await settingsRepository.Update(settings);
            }

            var watchOutcome = await TryStartWatchAsync(settings, req);
            // A failed start must leave the previous channel. Localhost never reaches Google.
            if (GoogleCalendarOAuthRules.ShouldStopReplacedChannel(
                    watchOutcome == WatchStartOutcome.Started,
                    previousChannelId,
                    previousResourceId,
                    settings.GoogleChannelId))
            {
                await StopChannelAsync(settings.GoogleRefreshToken, previousChannelId, previousResourceId);
            }

            if (watchOutcome == WatchStartOutcome.TokenInvalid)
            {
                if (GoogleCalendarOAuthRules.ShouldRestoreReconnectSettings(reconnecting, tokenInvalid: true))
                {
                    RestoreReconnectFields(settings, priorReconnect);
                    await settingsRepository.Update(settings);
                }

                return new OkObjectResult(new GoogleCalendarResumeResultDto { NeedsConsent = true });
            }
            if (watchOutcome == WatchStartOutcome.Started)
                return new OkObjectResult(new GoogleCalendarResumeResultDto { Resumed = true });
            if (watchOutcome == WatchStartOutcome.NoWebhookConfigured)
            {
                return new OkObjectResult(new GoogleCalendarResumeResultDto
                {
                    Error = "Live import needs a public site. It cannot register from localhost."
                });
            }

            return new OkObjectResult(new GoogleCalendarResumeResultDto
            {
                Error = "Google Calendar sync could not be started. Try again in a moment."
            });
        }

        [Function("CompleteGoogleCalendarCallback")]
        public async Task<IActionResult> CompleteCallbackAsync(
            [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "googlecalendar/callback")] HttpRequestData req)
        {
            var principal = new ClaimsPrincipal(req.Identities);
            var userId = principal.FindFirstValue(Constants.Claims.UserId);
            if (string.IsNullOrEmpty(userId))
                return new UnauthorizedResult();

            // Not an app user yet: refuse before touching Google or creating a settings row.
            if (await ProvisionedUserGate.RequireAsync(dbContext, userId) is { } notProvisioned)
                return notProvisioned;

            var (body, validationError) = await RequestValidator.ReadJsonAndValidateAsync(req, callbackValidator);
            if (validationError != null)
                return validationError;

            string? refresh;
            string? email;
            try
            {
                (refresh, email) = await google.ExchangeCodeAsync(body!.Code!, body.RedirectUri!);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Google Calendar code exchange failed for {UserId}.", userId);
                return new BadRequestObjectResult(ApiErrorMessages.GoogleCalendarConnectFailed);
            }

            var settings = (await settingsRepository.Get(s => s.UserId == userId)).FirstOrDefault()
                           ?? await InsertNewSettingsAsync(userId);

            var hadExistingToken = !string.IsNullOrEmpty(settings.GoogleRefreshToken);
            if (!GoogleCalendarOAuthRules.CanCompleteConnect(refresh, hadExistingToken))
                return new BadRequestObjectResult(ApiErrorMessages.GoogleCalendarConnectFailed);

            var keptExistingToken = !GoogleCalendarOAuthRules.ShouldOverwriteCalendarRefreshToken(
                incomingRefreshToken: refresh,
                hasExistingToken: hadExistingToken,
                driveGranted: settings.GoogleDriveGranted);

            if (!keptExistingToken)
                settings.GoogleRefreshToken = encryptor.Encrypt(refresh!);

            settings.GoogleCalendarId = PrimaryCalendarId;
            if (!string.IsNullOrEmpty(email))
                settings.GoogleCalendarEmail = email;
            settings.PublishToGoogleCalendar = true;
            settings.ImportFromGoogleCalendar = true;
            settings.GoogleCalendarAutoConnectOptOut = false;
            await settingsRepository.Update(settings);

            var watchOutcome = WatchStartOutcome.Failed;
            var driveReconnectNeeded = false;
            var previousChannelId = settings.GoogleChannelId;
            var previousResourceId = settings.GoogleResourceId;
            try
            {
                watchOutcome = await TryStartWatchAsync(settings, req);
                if (GoogleCalendarOAuthRules.ShouldRetryWatchWithFreshToken(
                        watchStartFailed: watchOutcome == WatchStartOutcome.TokenInvalid,
                        keptExistingToken: keptExistingToken,
                        incomingRefreshToken: refresh))
                {
                    logger.LogWarning(
                        "Kept Google refresh token was rejected for {UserId}; " +
                        "replacing it with the token from this reconnect.",
                        userId);
                    settings.GoogleRefreshToken = encryptor.Encrypt(refresh!);
                    settings.GoogleDriveGranted = false;
                    await settingsRepository.Update(settings);
                    watchOutcome = await TryStartWatchAsync(settings, req);
                    driveReconnectNeeded = true;
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Google Calendar watch start failed after connect for {UserId}.", userId);
                watchOutcome = WatchStartOutcome.Failed;
            }

            if (GoogleCalendarOAuthRules.ShouldStopReplacedChannel(
                    watchOutcome == WatchStartOutcome.Started,
                    previousChannelId,
                    previousResourceId,
                    settings.GoogleChannelId))
            {
                await StopChannelAsync(settings.GoogleRefreshToken, previousChannelId, previousResourceId);
            }

            var syncNotStarted = watchOutcome is WatchStartOutcome.TokenInvalid or WatchStartOutcome.Failed;
            // Stored token was rejected and this visit did not bring a replacement.
            // One forced consent page. A return that was already that page stops here.
            var needsConsent = GoogleCalendarOAuthRules.NeedsAnotherConsent(
                tokenInvalid: watchOutcome == WatchStartOutcome.TokenInvalid,
                incomingRefreshTokenEmpty: string.IsNullOrEmpty(refresh),
                consentAlreadyForced: body.ConsentAlreadyForced);
            return new OkObjectResult(new GoogleCalendarConnectResultDto
            {
                Connected = true,
                Email = settings.GoogleCalendarEmail ?? email,
                DriveReconnectNeeded = driveReconnectNeeded,
                SyncNotStarted = syncNotStarted && !needsConsent,
                NeedsConsent = needsConsent
            });
        }

        [Function("DisconnectGoogleCalendar")]
        public async Task<IActionResult> DisconnectAsync(
            [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "googlecalendar/disconnect")] HttpRequestData req)
        {
            var principal = new ClaimsPrincipal(req.Identities);
            var userId = principal.FindFirstValue(Constants.Claims.UserId);
            if (string.IsNullOrEmpty(userId))
                return new UnauthorizedResult();

            var settings = (await settingsRepository.Get(s => s.UserId == userId)).FirstOrDefault();
            if (settings == null || string.IsNullOrEmpty(settings.GoogleRefreshToken))
                return new NoContentResult();

            await TryStopWatchAsync(settings);

            // Intentionally KEEP the GoogleEventId on each TrackedTask. Earlier we cleared it
            // here, but that caused a reconnect-with-the-same-account flow to duplicate every
            // event: the previously-published events were still on Google, and backfill saw
            // every task as never-synced and pushed a fresh copy. Leaving the linkage intact
            // means a same-account reconnect picks back up where it left off; a different-account
            // reconnect produces stale ids that will 404 on the next update, which
            // TryPushUpdateAsync handles by dropping the linkage and creating fresh.

            // Intentionally NOT calling /revoke on the refresh_token. Google's revoke endpoint
            // invalidates every access_token in the grant chain — including the SPA's sign-in
            // access_token when scopes overlap (we share openid+profile+email between OIDC
            // sign-in and the calendar OAuth flow under the same client_id). Revoking here
            // killed the user's session ~5 min later (after the AuthMiddleware tokeninfo cache
            // expired) and produced a redirect-loop they couldn't escape.
            // Keep the refresh token. Google often will not issue a new one on
            // reconnect even with prompt=consent. Clearing CalendarId is enough to
            // stop sync; Connect reuses the stored token. Full revoke is still
            // myaccount.google.com → Connections.
            settings.GoogleCalendarId = null;
            settings.GoogleChannelId = null;
            settings.GoogleChannelToken = null;
            settings.GoogleResourceId = null;
            settings.GoogleChannelExpiresAt = null;
            settings.GoogleSyncToken = null;
            settings.CalendarBackfillAcknowledgedUtc = null;
            settings.GoogleCalendarAutoConnectOptOut = true;
            await settingsRepository.Update(settings);

            return new NoContentResult();
        }

        [Function("AcknowledgeCalendarBackfillPrompt")]
        public async Task<IActionResult> AcknowledgeBackfillPromptAsync(
            [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "googlecalendar/backfill/acknowledge")] HttpRequestData req)
        {
            var principal = new ClaimsPrincipal(req.Identities);
            var userId = principal.FindFirstValue(Constants.Claims.UserId);
            if (string.IsNullOrEmpty(userId))
                return new UnauthorizedResult();

            // Not an app user yet: refuse before touching Google or creating a settings row.
            if (await ProvisionedUserGate.RequireAsync(dbContext, userId) is { } notProvisioned)
                return notProvisioned;

            var settings = (await settingsRepository.Get(s => s.UserId == userId)).FirstOrDefault()
                           ?? await InsertNewSettingsAsync(userId);

            settings.CalendarBackfillAcknowledgedUtc = DateTime.UtcNow;
            await settingsRepository.Update(settings);

            return new NoContentResult();
        }

        /// <summary>
        /// Push the user's existing tracked tasks in [from, to] onto their primary Google
        /// calendar so they can see their historical tracked time alongside their meetings.
        /// Idempotent — tasks already on the calendar (have GoogleEventId) are skipped, so
        /// the user can safely retry or call this with overlapping ranges.
        ///
        /// Synchronous on purpose: a 30-day window is typically &lt; 50s of wall time at
        /// Google's per-user write quota (~6/sec) and shows a progress snackbar in the
        /// SPA. If teams start using long lookbacks this should move to a background job.
        /// </summary>
        [Function("BackfillGoogleCalendar")]
        public async Task<IActionResult> BackfillAsync(
            [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "googlecalendar/backfill")] HttpRequestData req)
        {
            var principal = new ClaimsPrincipal(req.Identities);
            var userId = principal.FindFirstValue(Constants.Claims.UserId);
            if (string.IsNullOrEmpty(userId))
                return new UnauthorizedResult();

            var (dateRange, rangeError) = RequestValidator.ParseDateRangeQuery(req, dateRangeValidator);
            if (rangeError != null)
                return rangeError;

            var fromUtc = dateRange!.From.ToUniversalTime();
            var toUtc = dateRange.To.ToUniversalTime().AddDays(1).AddTicks(-1);

            var settings = (await settingsRepository.Get(s => s.UserId == userId)).FirstOrDefault();
            if (settings == null
                || string.IsNullOrEmpty(settings.GoogleRefreshToken)
                || string.IsNullOrEmpty(settings.GoogleCalendarId))
                return new BadRequestObjectResult("Google Calendar is not connected.");

            var tasks = (await taskRepository.Get(t =>
                    t.UserId == userId
                    && t.StartDate >= fromUtc
                    && t.StartDate <= toUtc))
                .ToList();

            // Batch the project lookups instead of one-per-task. Slug prefixes the event
            // title (`[slug] task name`) so inbound sync recognizes our own pushes via
            // tag rather than seeing them as untagged and flagging red.
            var projectIds = tasks
                .Where(t => !string.IsNullOrEmpty(t.ProjectId))
                .Select(t => t.ProjectId!)
                .Distinct()
                .ToList();
            var projectById = projectIds.Count == 0
                ? new Dictionary<string, Project>()
                : (await projectRepository.Get(p => projectIds.Contains(p.ProjectId)))
                    .ToDictionary(p => p.ProjectId);

            var result = new Shared.Dtos.GoogleCalendar.CalendarBackfillResultDto();

            foreach (var t in tasks)
            {
                if (!string.IsNullOrEmpty(t.GoogleEventId))
                {
                    result.Skipped++;
                    continue;
                }

                Project? project = null;
                if (!string.IsNullOrEmpty(t.ProjectId))
                    projectById.TryGetValue(t.ProjectId, out project);

                if (!GoogleCalendarAvailabilitySyncRules.ShouldPublishToPersonalCalendar(
                        settings.PublishToGoogleCalendar,
                        settings.GoogleCalendarAvailabilityOnly,
                        project?.IsSharedAvailability == true))
                {
                    result.Skipped++;
                    continue;
                }

                try
                {
                    var slug = project?.Slug;
                    var ev = await google.CreateEventAsync(settings.GoogleRefreshToken, settings.GoogleCalendarId, t, slug, settings.TimeZone, settings.TymeEventColorId, settings.TymeUnmatchedEventColorId);
                    GoogleCalendarService.RecordSyncedEvent(t, ev);
                    await taskRepository.Update(t);
                    result.Created++;
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Backfill failed for TrackedTask {TaskId}; continuing.", t.TaskId);
                    result.Failed++;
                }
            }

            logger.LogInformation(
                "Backfill complete for user {UserId}: created={Created}, skipped={Skipped}, failed={Failed}.",
                userId, result.Created, result.Skipped, result.Failed);

            return new OkObjectResult(result);
        }

        /// <summary>
        /// Pull missed events from the user's Google Calendar into Tyme. The fix-it path
        /// for webhook misses — when a push channel expired, a transient error swallowed
        /// a webhook delivery, or a user typed a `[slug]` event before their Google
        /// integration was reconnected.
        ///
        /// Self-service by default (uses the caller's calendar). Global Admin can target
        /// another user with <c>?userId=</c> to fix issues on behalf of a colleague.
        ///
        /// Mechanism: lists all events in the range via <c>EventsResource.List</c> (no
        /// sync token) and runs each through the same <see cref="TryImportEventAsync"/>
        /// helper the webhook uses — so the behavior is identical, just triggered on
        /// demand instead of by push.
        /// </summary>
        [Function("PullFromGoogleCalendar")]
        public async Task<IActionResult> PullFromGoogleAsync(
            [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "googlecalendar/pullfromgoogle")] HttpRequestData req)
        {
            var principal = new ClaimsPrincipal(req.Identities);
            var callerUserId = principal.FindFirstValue(Constants.Claims.UserId);
            if (string.IsNullOrEmpty(callerUserId))
                return new UnauthorizedResult();

            // Admin can target another user via ?userId=; absent or self → self-service.
            var targetUserId = req.Query["userId"];
            if (!string.IsNullOrEmpty(targetUserId) && targetUserId != callerUserId)
            {
                if (!Constants.Roles.IsGlobalAdmin(principal))
                    return new ObjectResult("Only global Admin can pull events for another user.") { StatusCode = 403 };
            }
            else
            {
                targetUserId = callerUserId;
            }

            var (dateRange, rangeError) = RequestValidator.ParseDateRangeQuery(req, dateRangeValidator);
            if (rangeError != null)
                return rangeError;

            var fromUtc = dateRange!.From.Date.ToUniversalTime();
            var toUtc = dateRange.To.Date.ToUniversalTime().AddDays(1).AddTicks(-1);

            var result = new My.Shared.Dtos.GoogleCalendar.CalendarPullResultDto();

            var settings = (await settingsRepository.Get(s => s.UserId == targetUserId)).FirstOrDefault();
            if (settings == null
                || string.IsNullOrEmpty(settings.GoogleRefreshToken)
                || string.IsNullOrEmpty(settings.GoogleCalendarId))
            {
                result.Error = "Google Calendar is not connected for this user.";
                return new OkObjectResult(result);
            }

            List<Google.Apis.Calendar.v3.Data.Event> events;
            try
            {
                using var listCts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                events = await google.ListEventsInRangeAsync(
                    settings.GoogleRefreshToken, settings.GoogleCalendarId, fromUtc, toUtc, listCts.Token);
            }
            catch (CalendarRangeTooLargeException ex)
            {
                // Friendly error: the user picked a too-broad window. Surfacing the
                // actionable hint (narrow the range) is more useful than a stack trace.
                logger.LogWarning(ex, "Pull-from-Google: range too large for user {UserId}.", targetUserId);
                result.Error = ex.Message;
                return new OkObjectResult(result);
            }
            catch (OperationCanceledException ex)
            {
                logger.LogWarning(ex, "Pull-from-Google timed out listing events for user {UserId}.", targetUserId);
                result.Error = "The pull timed out. The Function App may have been waking up — try again.";
                return new OkObjectResult(result);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Pull-from-Google failed to list events for user {UserId}.", targetUserId);
                result.Error = ApiErrorMessages.GoogleCalendarListFailed;
                return new OkObjectResult(result);
            }

            result.Scanned = events.Count;

            foreach (var ev in events)
            {
                try
                {
                    var outcome = await TryImportEventAsync(ev, settings, incrementalSync: false);
                    switch (outcome)
                    {
                        case EventImportOutcome.Created: result.Created++; break;
                        case EventImportOutcome.Updated: result.Updated++; break;
                        case EventImportOutcome.Cancelled: result.Cancelled++; break;
                        case EventImportOutcome.SkippedOurs: result.SkippedOurs++; break;
                        case EventImportOutcome.SkippedNoDates: result.SkippedNoDates++; break;
                        case EventImportOutcome.SkippedNoTag: result.SkippedNoTag++; break;
                        case EventImportOutcome.SkippedUnresolvedTag:
                            result.SkippedUnresolvedTag++;
                            if (result.UnresolvedTags.Count < CalendarPullResultRules.MaxUnresolvedNotes)
                            {
                                result.UnresolvedTags.Add(new CalendarPullSkipNoteDto
                                {
                                    Summary = string.IsNullOrWhiteSpace(ev.Summary) ? "(Untitled)" : ev.Summary,
                                    Tag = FirstSlugTag(ev.Summary) ?? ""
                                });
                            }
                            break;
                        case EventImportOutcome.SkippedDeclinedInvite: result.SkippedDeclinedInvite++; break;
                        case EventImportOutcome.SkippedMonthSubmitted: result.SkippedMonthSubmitted++; break;
                        case EventImportOutcome.SkippedAvailabilityOnly: result.SkippedAvailabilityOnly++; break;
                        case EventImportOutcome.SkippedBeyondLookahead: break;
                        case EventImportOutcome.SkippedUnchanged: break;
                    }
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex,
                        "Pull-from-Google: failed to import event {EventId} for user {UserId}; continuing.",
                        ev.Id, targetUserId);
                    result.Failed++;
                }
            }

            logger.LogInformation(
                "Pull-from-Google complete for user {UserId} ({CallerUserId}): scanned={Scanned}, created={Created}, updated={Updated}, cancelled={Cancelled}, failed={Failed}.",
                targetUserId, callerUserId, result.Scanned, result.Created, result.Updated, result.Cancelled, result.Failed);

            return new OkObjectResult(result);
        }

        /// <summary>
        /// Nightly self-heal: for every user with Google Calendar connected and import
        /// enabled, runs the same per-event import loop the webhook uses over a rolling
        /// [-7d, +7d] window. The pulled-by-hand endpoint above is the surgical version
        /// of this — the timer is what actually answers "no daily calls" by closing
        /// webhook gaps before anyone notices them.
        ///
        /// Schedule rationale: 07:00 UTC — one hour after <see cref="GoogleCalendarWatchRenewalFunction"/>
        /// (06:00 UTC) so a freshly-renewed channel doesn't go through this loop
        /// pointlessly. Watch renewal does NOT itself replay missed events, so the gap
        /// between channel expiry and next renewal is only closed by this pull.
        ///
        /// Window rationale: 7 days back covers webhook drops from missed deliveries
        /// and watch-channel gaps. Forward uses <see cref="CalendarImportRules.ImportLookahead"/>
        /// so a weekly tagged series is filled as each instance enters that horizon
        /// (next month, not 2040). Incremental sync will not re-send unchanged
        /// instances, so this timer is what creates next month after a cleanup.
        ///
        /// Per-user try/catch is mandatory: one user's revoked refresh token or quota
        /// hit must not break the loop for everyone else.
        /// </summary>
        [Function("PullMissedEventsNightly")]
        public async Task PullMissedEventsNightlyAsync([TimerTrigger("0 0 7 * * *")] TimerInfo timer)
        {
            var windowFromUtc = DateTime.UtcNow.Date.AddDays(-7);
            var windowToUtc = DateTime.UtcNow.Date.Add(CalendarImportRules.ImportLookahead).AddTicks(-1);

            var users = await settingsRepository.Get(s =>
                !string.IsNullOrEmpty(s.GoogleRefreshToken)
                && !string.IsNullOrEmpty(s.GoogleCalendarId)
                && s.ImportFromGoogleCalendar);

            int totalUsers = 0, succeeded = 0, failed = 0;
            int totalCreated = 0, totalUpdated = 0, totalCancelled = 0;

            foreach (var settings in users)
            {
                totalUsers++;
                try
                {
                    var events = await google.ListEventsInRangeAsync(
                        settings.GoogleRefreshToken!, settings.GoogleCalendarId!,
                        windowFromUtc, windowToUtc);

                    int created = 0, updated = 0, cancelled = 0;
                    foreach (var ev in events)
                    {
                        try
                        {
                            var outcome = await TryImportEventAsync(ev, settings, incrementalSync: false);
                            switch (outcome)
                            {
                                case EventImportOutcome.Created: created++; break;
                                case EventImportOutcome.Updated: updated++; break;
                                case EventImportOutcome.Cancelled: cancelled++; break;
                            }
                        }
                        catch (Exception ex)
                        {
                            // One event's failure shouldn't poison the rest of this user's loop.
                            logger.LogWarning(ex,
                                "Nightly self-heal: failed to import event {EventId} for user {UserId}; continuing.",
                                ev.Id, settings.UserId);
                        }
                    }

                    totalCreated += created;
                    totalUpdated += updated;
                    totalCancelled += cancelled;
                    succeeded++;

                    if (created + updated + cancelled > 0)
                    {
                        logger.LogInformation(
                            "Nightly self-heal for user {UserId}: created={Created}, updated={Updated}, cancelled={Cancelled} from {Total} events.",
                            settings.UserId, created, updated, cancelled, events.Count);
                    }
                }
                catch (CalendarRangeTooLargeException ex)
                {
                    // A 14-day window blowing past 5000 events means the user has an
                    // extreme recurring-event pattern. Log + skip — they'll have to use
                    // the manual surgical pull with a narrower range if they need it.
                    logger.LogWarning(ex,
                        "Nightly self-heal: range too large for user {UserId}; skipping.", settings.UserId);
                    failed++;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex,
                        "Nightly self-heal: failed for user {UserId}; continuing with next user.", settings.UserId);
                    failed++;
                }
            }

            logger.LogInformation(
                "Nightly self-heal complete: users={TotalUsers} (ok={Succeeded}, failed={Failed}); created={TotalCreated}, updated={TotalUpdated}, cancelled={TotalCancelled}.",
                totalUsers, succeeded, failed, totalCreated, totalUpdated, totalCancelled);
        }

        /// <summary>
        /// Webhook receiver. Google calls this (unauthenticated) whenever the user's
        /// primary calendar changes. Does not touch SQL: enqueue the channel id via
        /// QueueClient (explicit send, not an output binding) and return 200 so
        /// Consumption + paused SQL cannot drop the work or storm the pool.
        /// Enqueue failure is 500 so Google retries (Storage only).
        /// </summary>
        [Function("GoogleCalendarWebhook")]
        public async Task<IActionResult> WebhookAsync(
            [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "googlecalendar/webhook")] HttpRequestData req)
        {
            string? channelId = HeaderOrNull(req, "X-Goog-Channel-Id");
            string? channelToken = HeaderOrNull(req, "X-Goog-Channel-Token");
            string? resourceState = HeaderOrNull(req, "X-Goog-Resource-State");

            logger.LogInformation(
                GoogleCalendarLogEvents.WebhookReceived,
                "Google calendar webhook received. ChannelId={ChannelId} ResourceState={ResourceState}",
                channelId, resourceState);

            if (string.IsNullOrEmpty(channelId))
                return new BadRequestObjectResult("Missing X-Goog-Channel-Id.");

            if (!GoogleCalendarWebhookRules.ShouldEnqueue(channelId, resourceState))
            {
                logger.LogInformation(
                    GoogleCalendarLogEvents.WebhookHandshake,
                    "Google calendar webhook handshake or skip; not enqueued. ChannelId={ChannelId} ResourceState={ResourceState}",
                    channelId, resourceState);
                return new OkResult();
            }

            try
            {
                await importQueue.EnqueueAsync(
                    new GoogleCalendarImportQueueMessage
                    {
                        ChannelId = channelId,
                        ChannelToken = channelToken,
                        ResourceState = resourceState
                    },
                    CancellationToken.None);
                return new OkResult();
            }
            catch (Exception ex)
            {
                logger.LogError(
                    GoogleCalendarLogEvents.EnqueueFailed,
                    ex,
                    "Failed to enqueue Google calendar import for channel {ChannelId}. {Error}",
                    channelId, GoogleCalendarImportQueue.DescribeError(ex));
                return new StatusCodeResult(StatusCodes.Status500InternalServerError);
            }
        }

        /// <summary>
        /// Durable import. Storage keeps the message until this succeeds, so a paused
        /// SQL resume (EF retry) can take as long as the function timeout.
        /// </summary>
        [Function("GoogleCalendarImportFromQueue")]
        public async Task ImportFromQueueAsync(
            [QueueTrigger(Constants.API.GoogleCalendar.ImportQueue, Connection = "AzureWebJobsStorage")]
            string raw,
            int dequeueCount,
            CancellationToken cancellationToken)
        {
            if (GoogleCalendarWebhookRules.IsApproachingPoison(dequeueCount))
            {
                logger.LogError(
                    GoogleCalendarLogEvents.ApproachingPoison,
                    "Google calendar import is approaching the poison queue. DequeueCount={DequeueCount} MaxBeforePoison=8 Raw={Raw}",
                    dequeueCount, raw);
            }

            var message = GoogleCalendarImportQueue.TryParse(raw);
            if (message == null || string.IsNullOrEmpty(message.ChannelId))
            {
                logger.LogError(
                    GoogleCalendarLogEvents.QueueParseFailed,
                    "Google calendar import queue message missing ChannelId; dropping. DequeueCount={DequeueCount} Raw={Raw}",
                    dequeueCount, raw);
                return;
            }

            await ProcessQueuedWebhookAsync(message, dequeueCount, cancellationToken);
        }

        /// <summary>
        /// Maps a queued channel notification to the user and runs incremental import.
        /// Reloads settings so a stale snapshot cannot import after disconnect.
        /// </summary>
        internal async Task ProcessQueuedWebhookAsync(
            GoogleCalendarImportQueueMessage message,
            int dequeueCount,
            CancellationToken cancellationToken)
        {
            if (GoogleCalendarWebhookRules.IsProbeChannel(message.ChannelId))
            {
                logger.LogWarning(
                    GoogleCalendarLogEvents.ProbeOk,
                    "Google calendar import queue worker is running. DequeueCount={DequeueCount}",
                    dequeueCount);
                return;
            }

            var settings = (await settingsRepository.Get(s => s.GoogleChannelId == message.ChannelId))
                .FirstOrDefault();
            if (settings == null)
            {
                logger.LogWarning(
                    GoogleCalendarLogEvents.UnknownChannel,
                    "Google calendar import skipped: unknown channel {ChannelId} DequeueCount={DequeueCount}. Watch may have been renewed.",
                    message.ChannelId, dequeueCount);
                return;
            }

            if (!GoogleCalendarWebhookRules.IsChannelTokenValid(message.ChannelToken, settings.GoogleChannelToken))
            {
                logger.LogError(
                    GoogleCalendarLogEvents.InvalidChannelToken,
                    "Google calendar import skipped: invalid channel token for {ChannelId} user {UserId} DequeueCount={DequeueCount}.",
                    message.ChannelId, settings.UserId, dequeueCount);
                return;
            }

            if (!GoogleCalendarWebhookRules.ShouldImport(
                    message.ResourceState,
                    settings.ImportFromGoogleCalendar,
                    settings.GoogleRefreshToken,
                    settings.GoogleCalendarId))
            {
                logger.LogInformation(
                    GoogleCalendarLogEvents.ImportSkipped,
                    "Google calendar import skipped for user {UserId}. ImportEnabled={ImportEnabled} ResourceState={ResourceState} HasRefreshToken={HasRefreshToken} HasCalendarId={HasCalendarId}",
                    settings.UserId,
                    settings.ImportFromGoogleCalendar,
                    message.ResourceState,
                    !string.IsNullOrEmpty(settings.GoogleRefreshToken),
                    !string.IsNullOrEmpty(settings.GoogleCalendarId));
                return;
            }

            await using var importLock = await GoogleCalendarImportUserLock.TryAcquireAsync(
                blobService, settings.UserId, logger, cancellationToken);
            if (importLock is null)
            {
                // Another worker is already importing this user. Completing the
                // message avoids a 30-minute retry storm that starves HTTP (Pull).
                logger.LogInformation(
                    GoogleCalendarLogEvents.ImportLockBusy,
                    "Google calendar import skipped; another import is already running for user {UserId}.",
                    settings.UserId);
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();
            await ImportChangesAsync(settings, dequeueCount);
        }

        private async Task ImportChangesAsync(UserSettings settings, int dequeueCount = 0)
        {
            // A missing token means this is a first/reconnect window list (includes
            // ShowDeleted tombstones). Do not treat those as "delete the Tyme row."
            var hadToken = !string.IsNullOrEmpty(settings.GoogleSyncToken);
            var incrementalSync = hadToken;

            logger.LogInformation(
                GoogleCalendarLogEvents.ImportStarted,
                "Google calendar import started for user {UserId}. Incremental={Incremental} DequeueCount={DequeueCount}",
                settings.UserId, incrementalSync, dequeueCount);

            var (events, nextSync) = await google.SyncEventsAsync(
                settings.GoogleRefreshToken!, settings.GoogleCalendarId!, settings.GoogleSyncToken);

            if (GoogleCalendarWebhookRules.ShouldResyncWithoutToken(hadToken, nextSync))
            {
                logger.LogWarning(
                    GoogleCalendarLogEvents.SyncTokenInvalidated,
                    "Google sync token invalidated for user {UserId}; re-syncing without token. PriorEventCount={PriorEventCount}",
                    settings.UserId, events.Count);
                settings.GoogleSyncToken = null;
                await settingsRepository.Update(settings);
                incrementalSync = false;
                (events, nextSync) = await google.SyncEventsAsync(
                    settings.GoogleRefreshToken!, settings.GoogleCalendarId!, syncToken: null);
            }

            var created = 0;
            var updated = 0;
            var cancelled = 0;
            var skippedNoTag = 0;
            var skippedUnresolved = 0;
            var failed = 0;

            foreach (var ev in events)
            {
                try
                {
                    var outcome = await TryImportEventAsync(ev, settings, incrementalSync);
                    switch (outcome)
                    {
                        case EventImportOutcome.Created: created++; break;
                        case EventImportOutcome.Updated: updated++; break;
                        case EventImportOutcome.Cancelled: cancelled++; break;
                        case EventImportOutcome.SkippedNoTag: skippedNoTag++; break;
                        case EventImportOutcome.SkippedUnresolvedTag: skippedUnresolved++; break;
                        case EventImportOutcome.SkippedOurs:
                        case EventImportOutcome.SkippedNoDates:
                        case EventImportOutcome.SkippedDeclinedInvite:
                        case EventImportOutcome.SkippedMonthSubmitted:
                        case EventImportOutcome.SkippedAvailabilityOnly:
                        case EventImportOutcome.SkippedBeyondLookahead:
                        case EventImportOutcome.SkippedUnchanged:
                            break;
                    }
                }
                catch (Exception ex)
                {
                    failed++;
                    logger.LogError(
                        GoogleCalendarLogEvents.EventImportFailed,
                        ex,
                        "Failed to import Google event {EventId} for user {UserId}; continuing.",
                        ev.Id, settings.UserId);
                }
            }

            if (!string.IsNullOrEmpty(nextSync) && nextSync != settings.GoogleSyncToken)
            {
                settings.GoogleSyncToken = nextSync;
                await settingsRepository.Update(settings);
            }

            logger.LogInformation(
                GoogleCalendarLogEvents.ImportFinished,
                "Google calendar import finished for user {UserId}. Scanned={Scanned} Created={Created} Updated={Updated} Cancelled={Cancelled} SkippedNoTag={SkippedNoTag} SkippedUnresolvedTag={SkippedUnresolved} Failed={Failed} Incremental={Incremental}",
                settings.UserId, events.Count, created, updated, cancelled, skippedNoTag, skippedUnresolved, failed, incrementalSync);
        }

        /// <summary>
        /// Outcomes for a single Google → Tyme event import attempt. Returned so the
        /// "pull missed events" endpoint can roll up counters; the webhook path just
        /// ignores the return.
        /// </summary>
        private enum EventImportOutcome
        {
            Created,
            Updated,
            Cancelled,
            SkippedOurs,
            SkippedNoDates,
            SkippedNoTag,
            SkippedUnresolvedTag,
            SkippedDeclinedInvite,
            SkippedMonthSubmitted,
            SkippedAvailabilityOnly,
            SkippedBeyondLookahead,
            SkippedUnchanged,
        }

        /// <summary>
        /// The full per-event import decision tree, shared by the webhook (incremental
        /// sync) and the pull-missed-events endpoint (full range list). Pulled out so
        /// both entry points produce identical behavior — when a single event was
        /// missed by the webhook, an admin resync re-runs exactly the same logic
        /// rather than a parallel reimplementation.
        ///
        /// Returns the outcome so callers that want per-event counts can report them.
        /// The webhook path discards the return — it logs internally.
        /// </summary>
        private async Task<EventImportOutcome> TryImportEventAsync(
            Google.Apis.Calendar.v3.Data.Event ev, UserSettings settings, bool incrementalSync = false)
        {
            string? source = null;
            ev.ExtendedProperties?.Private__?.TryGetValue(GoogleCalendarService.ExtendedPropSource, out source);
            var isOurs = string.Equals(source, GoogleCalendarService.ExtendedPropSourceValue, StringComparison.Ordinal);

            // Incremental webhook: deleting the Google copy while still connected
            // still removes the Tyme row (see personal-calendar-migration.md 2026-05-15).
            // Initial connect, reconnect, pull-missed, and nightly range lists include
            // cancelled tombstones from "I disconnected and cleaned my calendar" — that
            // must not wipe Tyme. Unlink GoogleEventId so a later backfill can republish.
            if (string.Equals(ev.Status, "cancelled", StringComparison.OrdinalIgnoreCase))
            {
                var cancelledId = ev.Id;
                var recurringId = ev.RecurringEventId;
                var cancelledPrefix = string.IsNullOrEmpty(cancelledId) ? null : cancelledId + "_";
                var recurringPrefix = string.IsNullOrEmpty(recurringId) ? null : recurringId + "_";
                var linkedRows = (await taskRepository.Get(t =>
                    t.UserId == settings.UserId
                    && t.GoogleEventId != null
                    && (t.GoogleEventId == cancelledId
                        || t.GoogleEventId == recurringId
                        || (cancelledPrefix != null && t.GoogleEventId.StartsWith(cancelledPrefix))
                        || (recurringPrefix != null && t.GoogleEventId.StartsWith(recurringPrefix))))).ToList();

                foreach (var linked in linkedRows)
                {
                    if (await IsMonthSubmittedAsync(settings.UserId, linked.StartDate.Year, linked.StartDate.Month))
                        continue;

                    // Always remove the Team Availability sister when Google cancelled
                    // the primary. Non-incremental scans must not delete the Tyme row
                    // (stale tombstones after disconnect), but the sister event should
                    // not stay on the team calendar after the user deleted the OOO.
                    await teamAvailabilityPublisher.DeleteSisterEventAsync(linked, settings);

                    // Availability-only may have excluded this project after the event was
                    // published — that leftover Google copy being cancelled must not wipe or
                    // affect Tyme's copy of a task that "stays in Tyme" per that guarantee.
                    var linkedProject = string.IsNullOrEmpty(linked.ProjectId)
                        ? null
                        : await projectRepository.GetById(linked.ProjectId);
                    var stillEligibleForPersonalSync = GoogleCalendarAvailabilitySyncRules.AllowsPersonalSync(
                        settings.GoogleCalendarAvailabilityOnly, linkedProject?.IsSharedAvailability == true);

                    if (CalendarImportRules.ShouldDeleteTrackedTaskOnGoogleCancel(incrementalSync, stillEligibleForPersonalSync))
                    {
                        await taskRepository.Delete(linked.TaskId);
                        logger.LogInformation(
                            "Deleted TrackedTask {TaskId} for user {UserId} after Google cancelled event {EventId}.",
                            linked.TaskId, settings.UserId, ev.Id);
                    }
                    else
                    {
                        GoogleCalendarService.ClearSyncedEvent(linked);
                        linked.TeamAvailabilityEventId = null;
                        await taskRepository.Update(linked);
                        logger.LogInformation(
                            stillEligibleForPersonalSync
                                ? "Unlinked TrackedTask {TaskId} for user {UserId} from cancelled Google event {EventId} without deleting Tyme."
                                : "Unlinked TrackedTask {TaskId} for user {UserId} from cancelled Google event {EventId} " +
                                  "(Availability-only now excludes its project) without deleting Tyme.",
                            linked.TaskId, settings.UserId, ev.Id);
                    }
                }
                return EventImportOutcome.Cancelled;
            }

            // Echoes of a Tyme → Google push: skip when the TrackedTask is still here AND
            // Google's updated timestamp isn't meaningfully newer than what we last wrote
            // (GoogleEventUpdatedUtc, captured on every push in TrackedTaskFunction /
            // StopwatchItemFunction / the backfill helper below). A blanket "isOurs → skip"
            // meant a genuine edit made directly in Google to a Tyme-originated event could
            // never come back — the user's own edits were silently discarded. The 5s
            // tolerance absorbs clock skew between our push completing and Google's
            // `updated` field landing on the very next poll, so we don't treat our own echo
            // as a foreign edit.
            var existing = (await taskRepository.Get(
                t => t.UserId == settings.UserId && t.GoogleEventId == ev.Id)).FirstOrDefault();
            var googleUpdated = ev.UpdatedDateTimeOffset?.UtcDateTime;

            // Linked event that has not changed in Google since Tyme last synced it: nothing
            // to do. Full-range scans (nightly self-heal, Pull from Google) list every event
            // in the window, and without this an invite the user does not organize had its
            // Google times re-applied every night — wiping a duration corrected in Tyme.
            if (existing != null
                && CalendarImportRules.IsUnchangedSinceLastSync(googleUpdated, existing.GoogleEventUpdatedUtc))
                return EventImportOutcome.SkippedUnchanged;

            // Parse start/end via the pure CalendarEventDateRules helper so the logic
            // can be unit-tested without the Google SDK. Returns null when neither shape
            // (timed datetime or all-day date strings) was usable — log and skip.
            var parsed = CalendarEventDateRules.Parse(
                ev.Start?.DateTimeDateTimeOffset?.UtcDateTime,
                ev.End?.DateTimeDateTimeOffset?.UtcDateTime,
                ev.Start?.Date,
                ev.End?.Date);
            if (parsed == null)
            {
                logger.LogInformation(
                    "Skipping Google event {EventId} for user {UserId}: no usable start/end " +
                    "(summary='{Summary}').",
                    ev.Id, settings.UserId, ev.Summary);
                return EventImportOutcome.SkippedNoDates;
            }

            DateTime startDate = parsed.StartDate;
            DateTime endDate = parsed.EndDate;
            bool isAllDay = parsed.IsAllDay;

            if (!CalendarImportRules.ShouldImportByStart(startDate, DateTime.UtcNow))
            {
                logger.LogInformation(
                    "Skipping Google event {EventId} for user {UserId}: start {Start} is beyond the {Days}-day import lookahead (summary='{Summary}').",
                    ev.Id, settings.UserId, startDate, (int)CalendarImportRules.ImportLookahead.TotalDays, ev.Summary);
                return EventImportOutcome.SkippedBeyondLookahead;
            }

            // Timed events arrive as Google's real-UTC truth; dialog-created TrackedTasks
            // store wall-clock-tagged-Kind=Utc (intentional, so GoogleEventTimeRules can
            // rebroadcast with the user's IANA zone). Convert here so the conventions match
            // — without this, a 10am ET inbound shows as 2pm on the team calendar (4h shift).
            // All-day stays untouched: it's date-only, no zone math.
            if (!isAllDay)
            {
                startDate = StampAsUtc(startDate);
                endDate = StampAsUtc(endDate);
            }

            var rawSummary = ev.Summary ?? string.Empty;
            var (matchedProjectId, cleanSummary, tagHandling, isSharedAvailability, countsAsTime) =
                await ResolveSlugTagAsync(rawSummary, settings.UserId);

            // Primary-calendar rules (see docs/initiatives/personal-calendar-migration.md):
            //   - Untagged event → never imported. The primary calendar holds personal events;
            //     persisting them would be a privacy violation.
            //   - Unresolved slug `[xyz]` where no project has slug "xyz" → not imported either,
            //     but logged so the user can spot typos in their calendar copy.
            //   - Matched slug → import (create or update), unless the user opted into
            //     Availability-only personal sync (work slugs stay on Google only).
            if (tagHandling != TagHandling.MatchedTag)
            {
                if (tagHandling == TagHandling.UnresolvedTag)
                {
                    logger.LogInformation(
                        "Skipping Google event {EventId} for user {UserId}: slug present but did not resolve to any active project (summary='{Summary}').",
                        ev.Id, settings.UserId, rawSummary);
                    return EventImportOutcome.SkippedUnresolvedTag;
                }
                // If we previously imported this event and the user has since removed/changed
                // its slug, leave the existing task alone — we don't want to delete data the
                // user already committed to. They can delete it from Tyme directly.
                return EventImportOutcome.SkippedNoTag;
            }

            if (!GoogleCalendarAvailabilitySyncRules.AllowsPersonalSync(
                    settings.GoogleCalendarAvailabilityOnly, isSharedAvailability))
            {
                logger.LogInformation(
                    "Skipping Google event {EventId} for user {UserId}: availability-only sync (summary='{Summary}').",
                    ev.Id, settings.UserId, rawSummary);
                return EventImportOutcome.SkippedAvailabilityOnly;
            }

            existing ??= await FindRelinkCandidateAsync(
                settings.UserId, ev, startDate, isAllDay, matchedProjectId, cleanSummary);

            if (CalendarImportRules.ShouldSkipUnlinkedTymeExport(isOurs, existing != null))
                return EventImportOutcome.SkippedOurs;

            if (isOurs && existing != null
                && !CalendarImportRules.IsGenuineExternalEdit(googleUpdated, existing.GoogleEventUpdatedUtc))
                return EventImportOutcome.SkippedOurs;

            // Invite policy lives in CalendarImportRules.EvaluateInvite — pure helper
            // so it can be unit-tested without the Google SDK. Google marks the calendar
            // owner's attendee row with Self=true (more reliable than email matching
            // when aliases are involved); a missing Self row means the event is
            // self-organized or has no attendees and always imports.
            var selfAttendee = ev.Attendees?.FirstOrDefault(a => a.Self == true);
            var isOrganizer = ev.Organizer?.Self == true || ev.Creator?.Self == true;
            var inviteDecision = CalendarImportRules.EvaluateInvite(selfAttendee?.ResponseStatus, isOrganizer);
            if (inviteDecision == CalendarImportRules.InviteImportDecision.Skip)
            {
                if (existing != null
                    && !await IsMonthSubmittedAsync(settings.UserId, existing.StartDate.Year, existing.StartDate.Month))
                {
                    // Same hazard as the cancelled-event branch above: a full resync
                    // (reconnect/pull-missed/nightly) can surface a stale "declined" that
                    // predates this connection just as easily as a stale "cancelled" can.
                    // Only delete on a genuine incremental delta; otherwise unlink so a
                    // later backfill can republish instead of leaving a dead 404 link.
                    await teamAvailabilityPublisher.DeleteSisterEventAsync(existing, settings);
                    // stillEligibleForPersonalSync is always true here — this branch only runs
                    // after the AllowsPersonalSync gate above already passed for this event.
                    if (CalendarImportRules.ShouldDeleteTrackedTaskOnGoogleCancel(incrementalSync, stillEligibleForPersonalSync: true))
                    {
                        await taskRepository.Delete(existing.TaskId);
                    }
                    else
                    {
                        GoogleCalendarService.ClearSyncedEvent(existing);
                        existing.TeamAvailabilityEventId = null;
                        await taskRepository.Update(existing);
                        logger.LogInformation(
                            "Unlinked TrackedTask {TaskId} for user {UserId} from declined-invite Google event {EventId} without deleting Tyme.",
                            existing.TaskId, settings.UserId, ev.Id);
                    }
                }
                logger.LogInformation(
                    "Skipping Google event {EventId} for user {UserId}: invite responseStatus='{Status}' (declined).",
                    ev.Id, settings.UserId, selfAttendee?.ResponseStatus);
                return EventImportOutcome.SkippedDeclinedInvite;
            }

            var finalName = string.IsNullOrWhiteSpace(cleanSummary) ? "(Untitled)" : cleanSummary;

            // Duration: workday-derived for all-day, raw elapsed for timed. Matches what
            // a manual save through TrackedTaskFunction produces, so reports look the same
            // whether the entry came from the in-app dialog or from a Google event.
            var derivedDuration = isAllDay
                ? (TeamAvailabilityHoursRules.CountsTowardTyme(countsAsTime)
                    ? AllDayEntryRules.DurationFor(startDate, endDate, await GetWorkdayHoursAsync())
                    : TimeSpan.Zero)
                : endDate - startDate;

            TrackedTask saved;
            EventImportOutcome outcome;
            if (existing != null)
            {
                if (await IsMonthSubmittedAsync(settings.UserId, existing.StartDate.Year, existing.StartDate.Month))
                    return EventImportOutcome.SkippedMonthSubmitted;

                // Google changed something, but only a move of Google's own start/end may
                // overwrite Tyme's times. An organizer edit to the description, attendees or
                // title keeps a time the user corrected in Tyme.
                var timesMoved = CalendarImportRules.GoogleTimesMoved(
                    existing.GoogleEventStartUtc, existing.GoogleEventEndUtc, existing.IsAllDay,
                    startDate, endDate, isAllDay);
                var projectChanged = !string.Equals(existing.ProjectId, matchedProjectId, StringComparison.Ordinal);
                if (timesMoved)
                {
                    existing.StartDate = startDate;
                    existing.EndDate = endDate;
                    existing.IsAllDay = isAllDay;
                    existing.Duration = DurationStorageRules.ForSqlTimeColumn(derivedDuration);
                }
                else
                {
                    // All-day duration depends on the project (CountsAsTime).
                    if (isAllDay && projectChanged)
                        existing.Duration = DurationStorageRules.ForSqlTimeColumn(derivedDuration);
                    logger.LogInformation(
                        "Google event {EventId} changed for user {UserId} but its times did not move; kept Tyme times on TrackedTask {TaskId}.",
                        ev.Id, settings.UserId, existing.TaskId);
                }
                existing.Details = finalName;
                existing.ProjectId = matchedProjectId;
                existing.IsBillable = await TrackedTaskBillableResolver.ResolveAsync(dbContext, matchedProjectId);
                existing.GoogleEventId = ev.Id;
                existing.GoogleEventUpdatedUtc = googleUpdated;
                existing.GoogleEventStartUtc = startDate;
                existing.GoogleEventEndUtc = endDate;
                await taskRepository.Update(existing);
                saved = existing;
                outcome = EventImportOutcome.Updated;
            }
            else
            {
                saved = new TrackedTask {
                    UserId = settings.UserId,
                    Details = finalName,
                    StartDate = startDate,
                    EndDate = endDate,
                    Duration = DurationStorageRules.ForSqlTimeColumn(derivedDuration),
                    IsAllDay = isAllDay,
                    ProjectId = matchedProjectId,
                    GoogleEventId = ev.Id,
                    GoogleEventUpdatedUtc = googleUpdated,
                    GoogleEventStartUtc = startDate,
                    GoogleEventEndUtc = endDate,
                    IsBillable = await TrackedTaskBillableResolver.ResolveAsync(dbContext, matchedProjectId)
                };
                await taskRepository.Insert(saved);
                outcome = EventImportOutcome.Created;
            }

            // Dual-publish to the workspace Team Availability calendar if the matched
            // project has IsSharedAvailability=true. Without this call, a [ooo] event
            // typed into the primary calendar imports into Tyme but never reaches the
            // shared calendar — the team's view goes stale.
            await teamAvailabilityPublisher.PublishAsync(saved, settings);
            return outcome;
        }

        /// <summary>
        /// Organizer updates often cancel an instance and create a new Google id.
        /// Pull-missed leaves the old Tyme row unlinked; without this we'd insert a
        /// second task on the same day (e.g. stacked PN5 Check-In).
        /// </summary>
        private async Task<TrackedTask?> FindRelinkCandidateAsync(
            string userId,
            Google.Apis.Calendar.v3.Data.Event ev,
            DateTime startDate,
            bool isAllDay,
            string? projectId,
            string googleCleanName)
        {
            string? tymeTaskId = null;
            ev.ExtendedProperties?.Private__?.TryGetValue(GoogleCalendarService.ExtendedPropTymeTaskId, out tymeTaskId);
            if (!string.IsNullOrEmpty(tymeTaskId))
            {
                var byTyme = await taskRepository.GetById(tymeTaskId);
                if (byTyme != null && byTyme.UserId == userId)
                    return byTyme;
            }

            if (!string.IsNullOrEmpty(ev.RecurringEventId))
            {
                var series = ev.RecurringEventId;
                var inSeries = (await taskRepository.Get(t =>
                    t.UserId == userId
                    && t.GoogleEventId != null
                    && (t.GoogleEventId == series || t.GoogleEventId.StartsWith(series + "_")))).ToList();
                var seriesHit = inSeries.FirstOrDefault(t =>
                    CalendarImportRules.IsSameOccurrence(t.StartDate, startDate, isAllDay));
                if (seriesHit != null)
                    return seriesHit;
            }

            if (string.IsNullOrEmpty(projectId) || string.IsNullOrEmpty(ev.RecurringEventId))
                return null;

            var sameProject = (await taskRepository.Get(t =>
                t.UserId == userId && t.ProjectId == projectId)).ToList();
            return sameProject.FirstOrDefault(t =>
                CalendarImportRules.IsSameOccurrence(t.StartDate, startDate, isAllDay)
                && CalendarImportRules.CanRelinkUnlinkedSeriesInstance(
                    isRecurringInstance: true,
                    unlinkedGoogleEventId: t.GoogleEventId,
                    taskName: t.Details,
                    googleCleanName: googleCleanName));
        }

        private enum TagHandling { NoTag, MatchedTag, UnresolvedTag }

        /// <summary>
        /// Looks for a [slug] tag in the event title. The slug is workspace-unique, so it
        /// routes to a single project regardless of which user owns the calendar. If the
        /// tag is present but doesn't resolve, returns null projectId and leaves the tag
        /// in place so the user can see what they typed.
        ///
        /// A title can carry more than one bracketed token (e.g. "[admin] [itsup] Flight
        /// out" — a personal label plus the real project tag). We check every bracketed
        /// token left-to-right and use the first one that matches an active project,
        /// instead of only ever looking at the first bracket. Otherwise a non-project
        /// label placed before the real tag silently kills the import as "unresolved"
        /// even though a valid tag is right next to it.
        /// </summary>
        private async Task<(string? projectId, string cleanedSummary, TagHandling handling, bool isSharedAvailability, bool countsAsTime)> ResolveSlugTagAsync(string summary, string userId)
        {
            var matches = SlugTagPattern.Matches(summary);
            if (matches.Count == 0)
                return (null, summary.Trim(), TagHandling.NoTag, false, true);

            foreach (Match match in matches)
            {
                var projectSlug = match.Groups[1].Value.ToLowerInvariant();

                var candidates = await projectRepository.Get(
                    p => p.Slug == projectSlug
                         && !p.IsArchived
                         && p.IsActive);
                var project = candidates.FirstOrDefault();

                if (project != null)
                {
                    var cleaned = SlugTagPattern.Replace(summary, string.Empty).Trim();
                    return (project.ProjectId, cleaned, TagHandling.MatchedTag, project.IsSharedAvailability, project.CountsAsTime);
                }
            }

            // None of the bracketed tokens resolved to an active project.
            return (null, summary.Trim(), TagHandling.UnresolvedTag, false, true);
        }

        /// <summary>
        /// Outcome of a watch-start attempt. <see cref="NotConfigured"/> means the settings
        /// row has no token/calendar to watch yet — not a rejection, so callers must not treat
        /// it as evidence the token is bad. <see cref="NoWebhookConfigured"/> is likewise a
        /// server configuration gap unrelated to the user's token. <see cref="TokenInvalid"/>
        /// means Google itself rejected the refresh token (invalid_grant / 401) — the token is
        /// actually dead, so replacing it is safe. <see cref="Failed"/> is everything else that
        /// threw (network blip, Google 5xx, a bug in our own settings update) — the token may
        /// well still be good, so callers must not treat this as proof it needs replacing.
        /// </summary>
        private enum WatchStartOutcome { Started, NoWebhookConfigured, NotConfigured, TokenInvalid, Failed }

        internal readonly record struct ReconnectFieldSnapshot(
            string? CalendarId,
            bool PublishToGoogleCalendar,
            bool ImportFromGoogleCalendar,
            bool AutoConnectOptOut);

        internal static ReconnectFieldSnapshot CaptureReconnectFields(UserSettings settings) =>
            new(
                settings.GoogleCalendarId,
                settings.PublishToGoogleCalendar,
                settings.ImportFromGoogleCalendar,
                settings.GoogleCalendarAutoConnectOptOut);

        internal static void MarkReconnecting(UserSettings settings)
        {
            settings.GoogleCalendarId = PrimaryCalendarId;
            settings.PublishToGoogleCalendar = true;
            settings.ImportFromGoogleCalendar = true;
            settings.GoogleCalendarAutoConnectOptOut = false;
        }

        internal static void RestoreReconnectFields(UserSettings settings, ReconnectFieldSnapshot prior)
        {
            settings.GoogleCalendarId = prior.CalendarId;
            settings.PublishToGoogleCalendar = prior.PublishToGoogleCalendar;
            settings.ImportFromGoogleCalendar = prior.ImportFromGoogleCalendar;
            settings.GoogleCalendarAutoConnectOptOut = prior.AutoConnectOptOut;
        }

        private async Task<WatchStartOutcome> TryStartWatchAsync(UserSettings settings, HttpRequestData req)
        {
            if (string.IsNullOrEmpty(settings.GoogleRefreshToken) || string.IsNullOrEmpty(settings.GoogleCalendarId))
                return WatchStartOutcome.NotConfigured;

            var webhookUrl = ResolveWebhookUrl(req);
            if (string.IsNullOrEmpty(webhookUrl)
                || !GoogleCalendarWebhookUrlRules.IsReachableByGoogle(webhookUrl))
            {
                logger.LogWarning(
                    "No public webhook URL (got '{WebhookUrl}'); push channel will not be registered.",
                    webhookUrl);
                return WatchStartOutcome.NoWebhookConfigured;
            }

            var channelId = Guid.NewGuid().ToString("N");
            var channelToken = Guid.NewGuid().ToString("N");

            try
            {
                var ch = await google.StartWatchAsync(
                    settings.GoogleRefreshToken, settings.GoogleCalendarId,
                    channelId, channelToken, webhookUrl);

                settings.GoogleChannelId = ch.Id ?? channelId;
                settings.GoogleChannelToken = channelToken;
                settings.GoogleResourceId = ch.ResourceId;
                settings.GoogleChannelExpiresAt = ch.Expiration.HasValue
                    ? DateTimeOffset.FromUnixTimeMilliseconds(ch.Expiration.Value).UtcDateTime
                    : null;
                settings.GoogleSyncToken = null;
                await settingsRepository.Update(settings);

                // Never import inside this HTTP call. Connect, resume, and the OAuth
                // callback all wait on this method. The import can take minutes and
                // the host then returns a backend failure. The queue worker does that
                // work with its own timeout.
                await EnqueueInitialImportAsync(settings.GoogleChannelId, channelToken, settings.UserId);

                return WatchStartOutcome.Started;
            }
            catch (Google.Apis.Auth.OAuth2.Responses.TokenResponseException ex)
            {
                logger.LogWarning(
                    ex, "StartWatch token refresh rejected for user {UserId} ({Error}).",
                    settings.UserId, ex.Error?.Error);
                return GoogleCalendarOAuthRules.IsRevokedTokenError(ex.Error?.Error)
                    ? WatchStartOutcome.TokenInvalid
                    : WatchStartOutcome.Failed;
            }
            catch (Google.GoogleApiException ex) when (ex.HttpStatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                logger.LogWarning(ex, "StartWatch unauthorized for user {UserId} — token likely revoked.", settings.UserId);
                return WatchStartOutcome.TokenInvalid;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "StartWatch failed for user {UserId} — inbound sync disabled until next connect.", settings.UserId);
                return WatchStartOutcome.Failed;
            }
        }

        /// <summary>
        /// Hands the first import to the queue. A failure here must not fail the
        /// HTTP call: the watch is already registered, and Google will send
        /// <c>exists</c> later.
        /// </summary>
        private async Task EnqueueInitialImportAsync(string? channelId, string channelToken, string userId)
        {
            if (string.IsNullOrEmpty(channelId))
                return;

            try
            {
                await importQueue.EnqueueAsync(
                    new GoogleCalendarImportQueueMessage
                    {
                        ChannelId = channelId,
                        ChannelToken = channelToken,
                        ResourceState = GoogleCalendarWebhookRules.ExistsResourceState
                    },
                    CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    ex,
                    "Watch started for user {UserId} but the initial import was not queued. ChannelId={ChannelId}",
                    userId, channelId);
            }
        }

        private Task TryStopWatchAsync(UserSettings settings) =>
            StopChannelAsync(settings.GoogleRefreshToken, settings.GoogleChannelId, settings.GoogleResourceId);

        private async Task StopChannelAsync(string? refreshToken, string? channelId, string? resourceId)
        {
            if (string.IsNullOrEmpty(refreshToken)
                || string.IsNullOrEmpty(channelId)
                || string.IsNullOrEmpty(resourceId))
                return;

            try
            {
                await google.StopWatchAsync(refreshToken, channelId, resourceId);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "StopWatch failed for channel {ChannelId}.", channelId);
            }
        }

        private static string? ResolveWebhookUrl(HttpRequestData req)
        {
            return GoogleCalendarWebhookUrlRules.ResolveFromHttp(
                Environment.GetEnvironmentVariable("Google__WebhookUrl"),
                HeaderOrNull(req, "X-Forwarded-Host") ?? req.Url.Host,
                HeaderOrNull(req, "X-Forwarded-Proto") ?? "https",
                Environment.GetEnvironmentVariable("WEBSITE_HOSTNAME"));
        }

        private static string? HeaderOrNull(HttpRequestData req, string name)
        {
            if (req.Headers.TryGetValues(name, out var vals))
            {
                var first = vals.FirstOrDefault();
                if (!string.IsNullOrEmpty(first)) return first;
            }
            return null;
        }

        private async Task<UserSettings> InsertNewSettingsAsync(string userId)
        {
            var s = new UserSettings { UserId = userId };
            try
            {
                await settingsRepository.Insert(s);
            }
            catch (DbUpdateException)
            {
                // Concurrent creation race – reload the one that won
                var reloaded = await settingsRepository.Get(x => x.UserId == userId);
                s = reloaded.FirstOrDefault() ?? s;
            }
            return s;
        }

    }
}
