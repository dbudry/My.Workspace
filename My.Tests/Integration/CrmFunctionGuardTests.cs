using Microsoft.EntityFrameworkCore;
using My.DAL.Models;
using My.Functions.Helpers;
using My.Shared.Rules;
using Xunit;

namespace My.Tests.Integration;

public class CrmFunctionGuardTests
{
    /// <summary>
    /// Calls the real <see cref="CrmPotentialQueries.InStage"/> query (against this real DB row)
    /// and the real <see cref="CrmStageRules.OutcomeChangeBlocked"/> decision, so changing what
    /// either one returns for these inputs is caught here. It does not cover the function wiring:
    /// <c>outcomeChanged</c> is still computed as a local, so removing the call to
    /// <c>OutcomeChangeBlocked</c> from <c>CrmFunction.Stages.cs</c> would not fail this test — no
    /// HttpRequestData/ClaimsPrincipal test harness exists in this repo to close that gap.
    /// </summary>
    [SqlServerFact]
    public async Task Stage_outcome_change_is_blocked_while_a_potential_is_in_it()
    {
        await using var db = IntegrationTestConnection.NewContext();
        var stage = new CrmStage
        {
            CrmStageId = Guid.NewGuid().ToString(),
            Name = "Guard " + Guid.NewGuid().ToString("N")[..8],
            DefaultProbability = 10,
            Outcome = CrmStageRules.Open,
            SortOrder = 1003
        };
        var potential = new Potential
        {
            PotentialId = Guid.NewGuid().ToString(),
            Name = "In stage",
            CrmStageId = stage.CrmStageId,
            Probability = 10,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        db.CrmStages.Add(stage);
        db.Potentials.Add(potential);
        await db.SaveChangesAsync();

        try
        {
            var outcomeChanged = !string.Equals(stage.Outcome, CrmStageRules.ClosedWon, StringComparison.Ordinal);
            var inUse = await db.Potentials.AnyAsync(CrmPotentialQueries.InStage(stage.CrmStageId));
            Assert.True(CrmStageRules.OutcomeChangeBlocked(outcomeChanged, inUse));

            await db.Potentials.Where(row => row.PotentialId == potential.PotentialId).ExecuteDeleteAsync();
            var inUseAfterMove = await db.Potentials.AnyAsync(CrmPotentialQueries.InStage(stage.CrmStageId));
            Assert.False(CrmStageRules.OutcomeChangeBlocked(outcomeChanged, inUseAfterMove));
        }
        finally
        {
            db.ChangeTracker.Clear();
            await db.Potentials.Where(row => row.PotentialId == potential.PotentialId).ExecuteDeleteAsync();
            await db.CrmStages.Where(row => row.CrmStageId == stage.CrmStageId).ExecuteDeleteAsync();
        }
    }

    /// <summary>
    /// <c>CrmFunction.cs:235-236</c> blocks the update on a single field with nothing to extract
    /// beyond restating it. This only confirms <c>IsArchived</c> round-trips through the DB as
    /// expected; it would still pass if the check were removed from <c>UpdatePotentialAsync</c>.
    /// Same limitation as TrackedTaskStopwatchLinkOwnershipTests.cs — no HttpRequestData/
    /// ClaimsPrincipal test harness exists in this repo to test the function itself.
    /// </summary>
    [SqlServerFact]
    public async Task An_archived_potential_blocks_the_update_guard()
    {
        await using var db = IntegrationTestConnection.NewContext();
        var stage = new CrmStage
        {
            CrmStageId = Guid.NewGuid().ToString(),
            Name = "Archived " + Guid.NewGuid().ToString("N")[..8],
            DefaultProbability = 10,
            Outcome = CrmStageRules.Open,
            SortOrder = 1004
        };
        var archived = new Potential
        {
            PotentialId = Guid.NewGuid().ToString(),
            Name = "Archived deal",
            CrmStageId = stage.CrmStageId,
            Probability = 10,
            IsArchived = true,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        var active = new Potential
        {
            PotentialId = Guid.NewGuid().ToString(),
            Name = "Active deal",
            CrmStageId = stage.CrmStageId,
            Probability = 10,
            IsArchived = false,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        db.CrmStages.Add(stage);
        db.Potentials.AddRange(archived, active);
        await db.SaveChangesAsync();

        try
        {
            var loadedArchived = await db.Potentials.AsNoTracking()
                .SingleAsync(row => row.PotentialId == archived.PotentialId);
            var loadedActive = await db.Potentials.AsNoTracking()
                .SingleAsync(row => row.PotentialId == active.PotentialId);

            Assert.True(loadedArchived.IsArchived);
            Assert.False(loadedActive.IsArchived);
        }
        finally
        {
            db.ChangeTracker.Clear();
            await db.Potentials.Where(row => row.PotentialId == archived.PotentialId || row.PotentialId == active.PotentialId)
                .ExecuteDeleteAsync();
            await db.CrmStages.Where(row => row.CrmStageId == stage.CrmStageId).ExecuteDeleteAsync();
        }
    }
}
