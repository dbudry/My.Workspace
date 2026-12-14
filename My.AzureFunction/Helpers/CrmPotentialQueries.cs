using System.Linq.Expressions;
using My.DAL.Models;
using My.Shared.Rules;

namespace My.Functions.Helpers;

/// <summary>Potential filters that must translate to SQL. One definition for the list and the dashboard.</summary>
public static class CrmPotentialQueries
{
    /// <summary>
    /// An open potential with no edit, status, discussion post or attachment since the cutoff.
    /// Matches <see cref="CrmStaleRules.IsStale"/>.
    /// </summary>
    public static Expression<Func<Potential, bool>> IsStale(DateTimeOffset cutoff) =>
        p => p.Stage!.Outcome == CrmStageRules.Open
            && p.UpdatedAt < cutoff
            && !p.Statuses.Any(status => status.CreatedAt >= cutoff)
            && !p.Discussions.Any(note => note.CreatedAt >= cutoff)
            && !p.Attachments.Any(file => file.UploadedAt >= cutoff);
}
