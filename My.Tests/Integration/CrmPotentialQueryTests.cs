using Microsoft.EntityFrameworkCore;
using My.DAL.Models;
using My.Functions.Helpers;
using My.Shared.Rules;
using Xunit;

namespace My.Tests.Integration;

/// <summary>
/// The CRM list's "Stale only" filter must translate to SQL and keep only open potentials with no
/// recent edit, status, discussion or attachment. Next action fields must round-trip.
/// </summary>
public class CrmPotentialQueryTests
{
    [SqlServerFact]
    public async Task Stale_filter_keeps_only_quiet_open_potentials_and_next_action_round_trips()
    {
        await using var db = IntegrationTestConnection.NewContext();
        var now = DateTimeOffset.UtcNow;
        var cutoff = CrmStaleRules.Cutoff(now);

        var stage = new CrmStage
        {
            CrmStageId = Guid.NewGuid().ToString(),
            Name = "Stale " + Guid.NewGuid().ToString("N")[..8],
            DefaultProbability = 10,
            Outcome = CrmStageRules.Open,
            SortOrder = 1001
        };
        Potential Make(string name, DateTimeOffset updated) => new()
        {
            PotentialId = Guid.NewGuid().ToString(),
            Name = name,
            CrmStageId = stage.CrmStageId,
            Probability = 10,
            NextAction = "Call back",
            NextActionDue = new DateTime(2026, 12, 1),
            CreatedAt = updated,
            UpdatedAt = updated
        };

        var quiet = Make("Quiet", now.AddDays(-30));
        var recentEdit = Make("Recent edit", now.AddDays(-1));
        var recentStatus = Make("Recent status", now.AddDays(-30));
        var ids = new[] { quiet.PotentialId, recentEdit.PotentialId, recentStatus.PotentialId };

        db.CrmStages.Add(stage);
        db.Potentials.AddRange(quiet, recentEdit, recentStatus);
        db.PotentialStatuses.Add(new PotentialStatus
        {
            PotentialStatusId = Guid.NewGuid().ToString(),
            PotentialId = recentStatus.PotentialId,
            CrmStageId = stage.CrmStageId,
            StatusDate = DateTime.Today,
            Body = "Spoke to buyer",
            CreatedAt = now.AddDays(-2)
        });

        try
        {
            await db.SaveChangesAsync();

            var staleIds = await db.Potentials.AsNoTracking()
                .Where(p => ids.Contains(p.PotentialId))
                .Where(CrmPotentialQueries.IsStale(cutoff))
                .Select(p => p.PotentialId)
                .ToListAsync();
            Assert.Equal([quiet.PotentialId], staleIds);

            var saved = await db.Potentials.AsNoTracking().SingleAsync(p => p.PotentialId == quiet.PotentialId);
            Assert.Equal("Call back", saved.NextAction);
            Assert.Equal(new DateTime(2026, 12, 1), saved.NextActionDue);
        }
        finally
        {
            db.ChangeTracker.Clear();
            await db.PotentialStatuses.Where(s => ids.Contains(s.PotentialId)).ExecuteDeleteAsync();
            await db.Potentials.Where(p => ids.Contains(p.PotentialId)).ExecuteDeleteAsync();
            await db.CrmStages.Where(s => s.CrmStageId == stage.CrmStageId).ExecuteDeleteAsync();
        }
    }

    [SqlServerFact]
    public async Task Source_and_lost_reason_round_trip_and_usage_counts_translate_to_sql()
    {
        await using var db = IntegrationTestConnection.NewContext();
        var now = DateTimeOffset.UtcNow;
        var tag = Guid.NewGuid().ToString("N")[..8];
        var stage = new CrmStage
        {
            CrmStageId = Guid.NewGuid().ToString(),
            Name = "Lost " + tag,
            DefaultProbability = 0,
            Outcome = CrmStageRules.ClosedLost,
            SortOrder = 1002
        };
        Potential Make(string name, string? source, string? lostReason) => new()
        {
            PotentialId = Guid.NewGuid().ToString(),
            Name = name,
            CrmStageId = stage.CrmStageId,
            Probability = 0,
            Source = source,
            LostReason = lostReason,
            CreatedAt = now,
            UpdatedAt = now
        };

        var first = Make("Lost A " + tag, "Referral-" + tag, "Price-" + tag);
        var second = Make("Lost B " + tag, "Referral-" + tag, "Price-" + tag);
        var third = Make("Lost C " + tag, null, null);
        var ids = new[] { first.PotentialId, second.PotentialId, third.PotentialId };

        db.CrmStages.Add(stage);
        db.Potentials.AddRange(first, second, third);

        try
        {
            await db.SaveChangesAsync();

            var saved = await db.Potentials.AsNoTracking().SingleAsync(p => p.PotentialId == first.PotentialId);
            Assert.Equal("Referral-" + tag, saved.Source);
            Assert.Equal("Price-" + tag, saved.LostReason);

            // Same shape the Settings save uses to count how many potentials use each name.
            var sourceUse = await db.Potentials.AsNoTracking()
                .Where(p => ids.Contains(p.PotentialId))
                .Select(p => p.Source)
                .Where(value => value != null && value != "")
                .GroupBy(value => value!)
                .Select(group => new { Name = group.Key, Count = group.Count() })
                .ToListAsync();
            var row = Assert.Single(sourceUse);
            Assert.Equal("Referral-" + tag, row.Name);
            Assert.Equal(2, row.Count);
        }
        finally
        {
            db.ChangeTracker.Clear();
            await db.Potentials.Where(p => ids.Contains(p.PotentialId)).ExecuteDeleteAsync();
            await db.CrmStages.Where(s => s.CrmStageId == stage.CrmStageId).ExecuteDeleteAsync();
        }
    }
}
