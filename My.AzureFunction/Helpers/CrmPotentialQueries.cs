using System.Linq.Expressions;
using My.DAL.Models;
using My.Shared.Rules;

namespace My.Functions.Helpers;

/// <summary>Potential filters that must translate to SQL. One definition for the list and the dashboard.</summary>
public static class CrmPotentialQueries
{
    /// <summary>
    /// An open potential with no edit, status, discussion post or attachment since its stage's
    /// effective stale cutoff (the stage's own override, or the module default).
    /// Matches <see cref="CrmStaleRules.IsStale"/> and <see cref="CrmStaleRules.EffectiveStaleDays"/>.
    /// </summary>
    public static Expression<Func<Potential, bool>> IsStale(DateTimeOffset now, int moduleDefaultDays) =>
        p => p.Stage!.Outcome == CrmStageRules.Open
            && p.UpdatedAt < now.AddDays(-(double)(p.Stage!.StaleDaysOverride ?? moduleDefaultDays))
            && !p.Statuses.Any(status => status.CreatedAt >= now.AddDays(-(double)(p.Stage!.StaleDaysOverride ?? moduleDefaultDays)))
            && !p.Discussions.Any(note => note.CreatedAt >= now.AddDays(-(double)(p.Stage!.StaleDaysOverride ?? moduleDefaultDays)))
            && !p.Attachments.Any(file => file.UploadedAt >= now.AddDays(-(double)(p.Stage!.StaleDaysOverride ?? moduleDefaultDays)));

    /// <summary>
    /// An open potential whose next action is due before <paramref name="today"/>.
    /// Matches <see cref="CrmNextActionRules.IsOverdue"/> (Open is the only outcome that is not closed).
    /// </summary>
    public static Expression<Func<Potential, bool>> IsOverdue(DateTime today) =>
        p => p.NextActionDue != null && p.NextActionDue < today && p.Stage!.Outcome == CrmStageRules.Open;

    /// <summary>A potential currently in the given stage. One definition for the outcome-change guard and its test.</summary>
    public static Expression<Func<Potential, bool>> InStage(string stageId) =>
        p => p.CrmStageId == stageId;
}
