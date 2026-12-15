using My.Shared.Rules;

namespace My.Shared.Dtos.UserSettings
{
    public class UpdateUserSettingsDto
    {
        public bool Use24HourTime { get; set; }

        /// <summary>
        /// Default start time for new timed entries, minutes past midnight in the user's zone (0–1439).
        /// </summary>
        public int DefaultStartTimeMinutes { get; set; } = Rules.DefaultStartTimeRules.DefaultMinutesPastMidnight;

        /// <summary>IANA timezone ID (e.g. "America/New_York"). Null = not yet set.</summary>
        public string? TimeZone { get; set; }

        public bool PublishToGoogleCalendar { get; set; }
        public bool ImportFromGoogleCalendar { get; set; }

        /// <summary>
        /// When true, personal Google import/export only sync Availability projects.
        /// </summary>
        public bool GoogleCalendarAvailabilityOnly { get; set; }

        /// <summary>
        /// When a project stops being eligible for personal Google sync, also delete the
        /// already-published Google event instead of leaving it. Default off.
        /// </summary>
        public bool GoogleCalendarRemoveExcludedEvents { get; set; }

        /// <summary>Google color id ("1"-"11") for matched Tyme events. Null = calendar default.</summary>
        public string? TymeEventColorId { get; set; }
        /// <summary>Google color id ("1"-"11") for unmatched Tyme events. Null = calendar default.</summary>
        public string? TymeUnmatchedEventColorId { get; set; }

        /// <summary>How project rows/chart segments pick up a color across the app.</summary>
        public ProjectColorSource ProjectColorSource { get; set; }

        /// <summary>
        /// PageIds the user wants to favorite on their Intranet dashboard.
        /// Sent as part of settings for convenience; dedicated favorite toggle endpoints
        /// also exist under the Intranet module.
        /// </summary>
        public List<string> FavoriteIntranetPageIds { get; set; } = new();

        /// <summary>Home address for Form 87-43. Street, then city/state/ZIP on the next line.</summary>
        public string? ExpenseHomeAddress { get; set; }

        public string? ExpenseDefaultCurrencyCode { get; set; }
        public string ExpenseEditorView { get; set; } = "Detail";
        public string ExpenseCurrencyLayout { get; set; } = "Mixed";

        /// <summary>Null = inherit the system CRM follow default.</summary>
        public bool? CrmFollowPersonalDefault { get; set; }

        /// <summary>When true (default), email this user about discussion posts on potentials they follow.</summary>
        public bool CrmNotifyOnFollowedActivity { get; set; } = true;
    }
}
