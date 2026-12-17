using System.ComponentModel.DataAnnotations;
using My.Client.Helpers;
using My.Shared.Dtos.TrackedTask;
using My.Shared.Rules;

namespace My.Client.Models
{
    public class TrackedTask
    {
        public string TaskId { get; set; } = null!;

        [StringLength(My.Shared.Rules.TaskDetailsRules.MaxLength,
            ErrorMessage = My.Shared.Rules.TaskDetailsRules.MaxLengthMessage)]
        public string Details { get; set; } = "";

        [Required]
        public TimeSpan Duration { get; set; }

        public int DurationHours
        {
            get => (int)Duration.TotalHours;
            set => Duration = new TimeSpan(value, DurationMinutes, 0);
        }

        public int DurationMinutes
        {
            get => Duration.Minutes;
            set => Duration = new TimeSpan(DurationHours, value, 0);
        }

        [Required]
        public DateTime StartDate { get; set; }

        public DateTime? EndDate { get; set; }

        public bool IsAllDay { get; set; }

        /// <summary>
        /// The task's calendar date in the user's configured timezone. StartDate is already
        /// converted to user-local wall time below, so this just reads .Date off it — no
        /// further TimeZoneInfo lookup or UTC round-trip is needed to bucket a row by day.
        /// </summary>
        public DateTime UserDate { get; set; }

        public DateTime? StartDateNullable
        {
            get => StartDate;
            set { if (value.HasValue) StartDate = value.Value; }
        }

        public string? ProjectId { get; set; }

        public Project? Project { get; set; }

        public bool IsMonthSubmitted { get; set; }

        public bool IsLocked => IsMonthSubmitted;

        /// <summary>Active stopwatch session — stop before editing start/stop times.</summary>
        public bool IsRunning => !EndDate.HasValue && !IsAllDay;

        public string UserId { get; set; } = null!;

        /// <summary>Display name when the row belongs to another employee (Reports team view).</summary>
        public string? UserName { get; set; }

        /// <summary>When set, this row is a stopwatch session linked to a work item.</summary>
        public string? StopwatchItemId { get; set; }

        public bool IsManagerAdjusted { get; set; }

        public string? AdjustmentKind { get; set; }

        public ManagerAdjustmentDto? ManagerAdjustment { get; set; }

        public TrackedTask()
        {
        }

        /// <summary>
        /// Maps an API DTO into UI model times. Timed values are UTC in the database and
        /// are converted to <paramref name="userTimeZone"/> (from UserSettings.TimeZone).
        /// All-day entries stay date-only (no zone shift).
        /// </summary>
        public TrackedTask(TrackedTaskDto trackedTask, TimeZoneInfo? userTimeZone = null)
        {
            TaskId = trackedTask.TaskId;
                    Details = trackedTask.Details;
            StopwatchItemId = trackedTask.StopwatchItemId;
            Duration = trackedTask.Duration;
            IsAllDay = trackedTask.IsAllDay;

            if (IsAllDay)
            {
                // Date-only — converting would shift the calendar day west of UTC.
                StartDate = DateTime.SpecifyKind(trackedTask.StartDate.Date, DateTimeKind.Unspecified);
                EndDate = trackedTask.EndDate.HasValue
                    ? DateTime.SpecifyKind(trackedTask.EndDate.Value.Date, DateTimeKind.Unspecified)
                    : null;
            }
            else
            {
                var tz = userTimeZone ?? TimeZoneInfo.Utc;
                StartDate = DateTimeWire.ToUserTime(trackedTask.StartDate, tz);
                EndDate = DateTimeWire.ToUserTime(trackedTask.EndDate, tz);
            }
            UserDate = StartDate.Date;

            ProjectId = trackedTask.ProjectId;
            IsMonthSubmitted = trackedTask.IsMonthSubmitted;
            UserId = trackedTask.UserId;
            UserName = UserDisplayNameRules.Resolve(
                trackedTask.User?.FirstName, trackedTask.User?.LastName, trackedTask.User?.Username);

            if (trackedTask.Project != null)
            {
                Project = new Project(trackedTask.Project);
            }

            IsManagerAdjusted = trackedTask.IsManagerAdjusted;
            AdjustmentKind = trackedTask.AdjustmentKind;
            ManagerAdjustment = trackedTask.ManagerAdjustment;
        }
    }
}
