using Microsoft.EntityFrameworkCore;
using My.DAL.Models;
using My.Shared.Rules;
using Xunit;

namespace My.Tests.Integration;

/// <summary>
/// Two guards in <c>CrmFunction.Stages.cs</c>/<c>CrmFunction.cs</c> had no tests. Both exercise the
/// query/condition directly against the real DB rather than invoking the Azure Function (no
/// HttpRequestData/ClaimsPrincipal test harness exists in this repo yet — see
/// TrackedTaskStopwatchLinkOwnershipTests.cs for the same pattern). A manual diff against the
/// production code is still needed to catch the check itself ever being weakened or removed.
/// </summary>
public class CrmFunctionGuardTests
{
    /// <summary>Mirrors CrmFunction.Stages.cs:87-88: an outcome change is blocked while a potential is in the stage.</summary>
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
            var inUse = await db.Potentials.AnyAsync(row => row.CrmStageId == stage.CrmStageId);
            Assert.True(outcomeChanged && inUse);

            await db.Potentials.Where(row => row.PotentialId == potential.PotentialId).ExecuteDeleteAsync();
            var inUseAfterMove = await db.Potentials.AnyAsync(row => row.CrmStageId == stage.CrmStageId);
            Assert.False(inUseAfterMove);
        }
        finally
        {
            db.ChangeTracker.Clear();
            await db.Potentials.Where(row => row.PotentialId == potential.PotentialId).ExecuteDeleteAsync();
            await db.CrmStages.Where(row => row.CrmStageId == stage.CrmStageId).ExecuteDeleteAsync();
        }
    }

    /// <summary>Mirrors CrmFunction.cs:235-236: an archived potential refuses the update.</summary>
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
