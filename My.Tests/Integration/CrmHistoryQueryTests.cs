using Microsoft.EntityFrameworkCore;
using My.DAL.Models;
using My.Shared.Rules;
using Xunit;

namespace My.Tests.Integration;

/// <summary>
/// The dashboard metrics projection must translate to SQL, and stage changes must save and
/// disappear with their potential.
/// </summary>
public class CrmHistoryQueryTests
{
    [SqlServerFact]
    public async Task Metrics_projection_translates_and_stage_changes_cascade_with_the_potential()
    {
        await using var db = IntegrationTestConnection.NewContext();
        var now = DateTimeOffset.UtcNow;
        var tag = Guid.NewGuid().ToString("N")[..8];

        var stage = new CrmStage
        {
            CrmStageId = Guid.NewGuid().ToString(),
            Name = "Hist " + tag,
            DefaultProbability = 10,
            Outcome = CrmStageRules.Open,
            SortOrder = 1003
        };
        var potential = new Potential
        {
            PotentialId = Guid.NewGuid().ToString(),
            Name = "History " + tag,
            CrmStageId = stage.CrmStageId,
            Probability = 10,
            Amount = 1000m,
            CreatedAt = now.AddDays(-30),
            UpdatedAt = now.AddDays(-30)
        };
        var statusAt = now.AddDays(-3);
        var noteAt = now.AddDays(-1);

        db.CrmStages.Add(stage);
        db.Potentials.Add(potential);
        db.PotentialStatuses.Add(new PotentialStatus
        {
            PotentialStatusId = Guid.NewGuid().ToString(),
            PotentialId = potential.PotentialId,
            CrmStageId = stage.CrmStageId,
            StatusDate = DateTime.Today,
            Body = "Checked in",
            CreatedAt = statusAt
        });
        db.CrmDiscussions.Add(new CrmDiscussion
        {
            CrmDiscussionId = Guid.NewGuid().ToString(),
            PotentialId = potential.PotentialId,
            CrmStageId = stage.CrmStageId,
            AuthorUserId = "history-test",
            CreatedAt = noteAt,
            Message = "Hello"
        });
        db.PotentialStageChanges.Add(new PotentialStageChange
        {
            PotentialStageChangeId = Guid.NewGuid().ToString(),
            PotentialId = potential.PotentialId,
            FromStageName = null,
            ToStageName = stage.Name,
            ChangedAt = now.AddDays(-30)
        });

        try
        {
            await db.SaveChangesAsync();

            // Same shape the dashboard function uses.
            var row = await db.Potentials.AsNoTracking()
                .Where(p => p.PotentialId == potential.PotentialId)
                .Select(p => new
                {
                    Outcome = p.Stage!.Outcome,
                    p.Amount,
                    LastEdit = p.UpdatedAt,
                    LastStatus = p.Statuses.Max(status => (DateTimeOffset?)status.CreatedAt),
                    LastNote = p.Discussions.Max(note => (DateTimeOffset?)note.CreatedAt),
                    LastFile = p.Attachments.Max(file => (DateTimeOffset?)file.UploadedAt)
                })
                .SingleAsync();
            Assert.Equal(CrmStageRules.Open, row.Outcome);
            Assert.Null(row.LastFile);
            var last = CrmStaleRules.LastActivity(row.LastEdit, row.LastStatus, row.LastNote, row.LastFile);
            Assert.Equal(noteAt.UtcDateTime, last!.Value.UtcDateTime, TimeSpan.FromSeconds(1));

            var changes = await db.PotentialStageChanges.AsNoTracking()
                .Where(c => c.PotentialId == potential.PotentialId)
                .ToListAsync();
            Assert.Single(changes);
            Assert.Null(changes[0].FromStageName);

            // Removing the potential removes its history.
            db.ChangeTracker.Clear();
            await db.PotentialStatuses.Where(s => s.PotentialId == potential.PotentialId).ExecuteDeleteAsync();
            await db.CrmDiscussions.Where(d => d.PotentialId == potential.PotentialId).ExecuteDeleteAsync();
            await db.Potentials.Where(p => p.PotentialId == potential.PotentialId).ExecuteDeleteAsync();
            Assert.False(await db.PotentialStageChanges.AnyAsync(c => c.PotentialId == potential.PotentialId));
        }
        finally
        {
            db.ChangeTracker.Clear();
            await db.PotentialStageChanges.Where(c => c.PotentialId == potential.PotentialId).ExecuteDeleteAsync();
            await db.PotentialStatuses.Where(s => s.PotentialId == potential.PotentialId).ExecuteDeleteAsync();
            await db.CrmDiscussions.Where(d => d.PotentialId == potential.PotentialId).ExecuteDeleteAsync();
            await db.Potentials.Where(p => p.PotentialId == potential.PotentialId).ExecuteDeleteAsync();
            await db.CrmStages.Where(s => s.CrmStageId == stage.CrmStageId).ExecuteDeleteAsync();
        }
    }
}
