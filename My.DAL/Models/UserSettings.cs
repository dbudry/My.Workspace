using System.ComponentModel.DataAnnotations;

namespace My.DAL.Models
{
    public class UserSettings
    {
        public string UserSettingsId { get; set; } = null!;

        public string UserId { get; set; } = null!;

        public bool Use24HourTime { get; set; }

        /// <summary>
        /// Default start time of day for new timed Tyme entries, as minutes past midnight
        /// in the user's timezone (0–1439). Default 480 = 08:00.
        /// </summary>
        public int DefaultStartTimeMinutes { get; set; } = 480;

        /// <summary>IANA timezone ID (e.g. "America/New_York"). Null = not yet set.</summary>
        public string? TimeZone { get; set; }

        /// <summary>Encrypted Google OAuth refresh token. Null = not connected.</summary>
        public string? GoogleRefreshToken { get; set; }

        /// <summary>
        /// True after Intranet Drive consent (or a legacy combined Calendar+Drive grant).
        /// Calendar Connect no longer requests Drive.
        /// </summary>
        public bool GoogleDriveGranted { get; set; }

        /// <summary>The calendarId of the user's "Tyme" sub-calendar in Google.</summary>
        public string? GoogleCalendarId { get; set; }

        /// <summary>The Google account email the user connected with (display only).</summary>
        public string? GoogleCalendarEmail { get; set; }

        /// <summary>If true, Tyme tasks are pushed to the user's primary Google calendar.</summary>
        public bool PublishToGoogleCalendar { get; set; } = true;

        /// <summary>If true, slug-tagged events on the user's primary Google calendar are imported as Tyme tasks.</summary>
        public bool ImportFromGoogleCalendar { get; set; } = true;

        /// <summary>
        /// When true, personal Google import and export only apply to projects with
        /// <c>IsSharedAvailability</c> (OOO/PTO). Work projects stay in Tyme. Default off.
        /// </summary>
        public bool GoogleCalendarAvailabilityOnly { get; set; }

        /// <summary>
        /// When a project stops being eligible for personal Google sync (Availability-only
        /// turned on, or the project's Share-availability flag changed), also delete the
        /// already-published Google event instead of just leaving it and unlinking. Default
        /// off — the Google event is left alone unless the user opts in.
        /// </summary>
        public bool GoogleCalendarRemoveExcludedEvents { get; set; }

        /// <summary>Our UUID that identifies this user's push channel on Google's side.</summary>
        public string? GoogleChannelId { get; set; }

        /// <summary>
        /// Secret echoed by Google as <c>X-Goog-Channel-Token</c> on webhook calls.
        /// Stored separately from <see cref="GoogleChannelId"/> so channel-id lookup alone is not enough.
        /// </summary>
        public string? GoogleChannelToken { get; set; }

        /// <summary>Google's resource id for the active watch; needed to stop the channel.</summary>
        public string? GoogleResourceId { get; set; }

        /// <summary>UTC expiry of the push channel. Google caps at ~1 week; we renew before then.</summary>
        public DateTime? GoogleChannelExpiresAt { get; set; }

        /// <summary>Opaque token used for incremental event sync.</summary>
        public string? GoogleSyncToken { get; set; }

        /// <summary>
        /// Google Calendar event color id ("1"-"11") applied to outbound Tyme events whose
        /// project slug resolves cleanly. Null = use the calendar's default color.
        /// </summary>
        public string? TymeEventColorId { get; set; }

        /// <summary>
        /// Google Calendar event color id applied to outbound Tyme events without a resolvable
        /// project slug — flagged so the user can spot "needs a project" entries at a glance.
        /// Defaults to "11" (Tomato red) for new users.
        /// </summary>
        public string? TymeUnmatchedEventColorId { get; set; } = "11";

        /// <summary>
        /// Which color a project picks up in lists, charts, and the calendar — the project's
        /// group color (with org fallback), the org color, the group color only, or none.
        /// Default = GroupThenOrganization (0), matching ProjectManager's historical behavior.
        /// </summary>
        public int ProjectColorSource { get; set; }

        /// <summary>
        /// JSON-serialized array of IntranetPageId strings that this (Intranet-scoped) user
        /// has favorited / bookmarked. Rendered as quick-access links on their personal dashboard.
        /// </summary>
        public string? FavoriteIntranetPageIdsJson { get; set; }

        /// <summary>
        /// Set when the user completes or skips the one-time calendar backfill prompt after
        /// connecting Google. Prevents re-prompting on reconnect or a new browser session.
        /// </summary>
        public DateTime? CalendarBackfillAcknowledgedUtc { get; set; }

        /// <summary>
        /// True after an explicit Disconnect in Settings. Login must not auto-start
        /// Google Calendar OAuth. Cleared when the user connects again from Settings.
        /// </summary>
        public bool GoogleCalendarAutoConnectOptOut { get; set; }

        /// <summary>
        /// Home address for Form 87-43. Street on the first line, city/state/ZIP on the second.
        /// Copied onto each new expense report as AddressSnapshot.
        /// </summary>
        [MaxLength(255)]
        public string? ExpenseHomeAddress { get; set; }

        /// <summary>Currency new expense lines start in. Blank until the person or their home country sets it.</summary>
        [MaxLength(8)]
        public string? ExpenseDefaultCurrencyCode { get; set; }

        /// <summary>Detail or Form. Detail is the field editor. Form is the statement row.</summary>
        [MaxLength(16)]
        public string ExpenseEditorView { get; set; } = "Detail";

        /// <summary>Mixed puts the currency on each line. Grouped uses one tab per currency.</summary>
        [MaxLength(16)]
        public string ExpenseCurrencyLayout { get; set; } = "Mixed";

        /// <summary>PNG/JPEG of the employee's Form 87-43 signature. Reused on every packet.</summary>
        public byte[]? ExpenseSignature { get; set; }

        [MaxLength(64)]
        public string? ExpenseSignatureMime { get; set; }

        /// <summary>
        /// This user's own override of the system-wide CRM follow default. Null = inherit the
        /// system default. Only usable (and shown in the UI) when <c>CrmFollowOverrideAllowed</c>
        /// is on. See <c>CrmFollowRules.EffectiveFollow</c>.
        /// </summary>
        public bool? CrmFollowPersonalDefault { get; set; }

        /// <summary>When true (default), email this user about discussion posts on potentials they follow.</summary>
        public bool CrmNotifyOnFollowedActivity { get; set; } = true;

        public ApplicationUser User { get; set; } = null!;
    }
}
