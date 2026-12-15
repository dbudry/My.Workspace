using Microsoft.EntityFrameworkCore;
using My.DAL.Models;
using My.Functions.Helpers;
using My.Shared.Rules;
using Xunit;

namespace My.Tests.Integration;

/// <summary>A potential in a Billable stage must stay ready. Runs the real query against the local database.</summary>
public class BillingLockTests
{
    private sealed record Seeded(CrmStage Stage, Potential Potential, BillingProfile Profile, BillingDocument Agreement, BillingDocument Po);

    private static async Task<Seeded> SeedAsync(My.DAL.Data.ApplicationDbContext db, string outcome, bool withPoDocument = true)
    {
        var stage = new CrmStage
        {
            CrmStageId = Guid.NewGuid().ToString(),
            Name = "Lock " + Guid.NewGuid().ToString("N")[..8],
            DefaultProbability = 100,
            Outcome = outcome,
            SortOrder = 1100
        };
        var potential = new Potential
        {
            PotentialId = Guid.NewGuid().ToString(),
            Name = "Lock deal",
            CrmStageId = stage.CrmStageId,
            Probability = 100,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        var profile = new BillingProfile
        {
            BillingProfileId = Guid.NewGuid().ToString(),
            PotentialId = potential.PotentialId,
            PoNumber = "PO-1",
            InvoicingMethod = "Postal mail",
            BillableContactName = "Ann",
            BillableContactEmail = "ann@example.com",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        BillingDocument Doc(string kind) => new()
        {
            BillingDocumentId = Guid.NewGuid().ToString(),
            BillingProfileId = profile.BillingProfileId,
            Kind = kind,
            OriginalFileName = kind + ".pdf",
            MimeType = "application/pdf",
            DriveFileId = "test-" + Guid.NewGuid().ToString("N"),
            UploadedByUserId = "test-user",
            UploadedAt = DateTimeOffset.UtcNow
        };
        var agreement = Doc(BillingReadinessRules.KindAgreement);
        var po = Doc(BillingReadinessRules.KindPurchaseOrder);
        db.CrmStages.Add(stage);
        db.Potentials.Add(potential);
        db.BillingProfiles.Add(profile);
        db.BillingDocuments.Add(agreement);
        if (withPoDocument)
            db.BillingDocuments.Add(po);
        await db.SaveChangesAsync();
        return new Seeded(stage, potential, profile, agreement, po);
    }

    private static async Task CleanAsync(My.DAL.Data.ApplicationDbContext db, Seeded seeded)
    {
        db.ChangeTracker.Clear();
        await db.BillingDocuments.Where(d => d.BillingProfileId == seeded.Profile.BillingProfileId).ExecuteDeleteAsync();
        await db.BillingProfiles.Where(p => p.BillingProfileId == seeded.Profile.BillingProfileId).ExecuteDeleteAsync();
        await db.Potentials.Where(p => p.PotentialId == seeded.Potential.PotentialId).ExecuteDeleteAsync();
        await db.CrmStages.Where(s => s.CrmStageId == seeded.Stage.CrmStageId).ExecuteDeleteAsync();
    }

    [SqlServerFact]
    public async Task Billable_potential_cannot_lose_its_last_po_document_or_a_required_detail()
    {
        await using var db = IntegrationTestConnection.NewContext();
        var seeded = await SeedAsync(db, CrmStageRules.Billable);
        try
        {
            var id = seeded.Potential.PotentialId;
            // Deleting the last purchase order document would leave it not ready.
            Assert.NotNull(await BillingLock.ProblemAsync(db, id, null, seeded.Po.BillingDocumentId));
            // Deleting a document that is not the last of its kind is fine: here the agreement is also the only one.
            Assert.NotNull(await BillingLock.ProblemAsync(db, id, null, seeded.Agreement.BillingDocumentId));
            // Clearing the PO number leaves it not ready.
            Assert.NotNull(await BillingLock.ProblemAsync(db, id, (null, "Postal mail", "Ann", "ann@example.com"), null));
            // Saving the same details, or a changed phone-only edit, keeps it ready.
            Assert.Null(await BillingLock.ProblemAsync(db, id, ("PO-2", "Postal mail", "Ann", "ann@example.com"), null));
            Assert.Null(await BillingLock.ProblemAsync(db, id, null, null));
        }
        finally
        {
            await CleanAsync(db, seeded);
        }
    }

    [SqlServerFact]
    public async Task A_second_document_of_the_same_kind_lets_one_be_deleted()
    {
        await using var db = IntegrationTestConnection.NewContext();
        var seeded = await SeedAsync(db, CrmStageRules.Billable);
        try
        {
            var second = new BillingDocument
            {
                BillingDocumentId = Guid.NewGuid().ToString(),
                BillingProfileId = seeded.Profile.BillingProfileId,
                Kind = BillingReadinessRules.KindPurchaseOrder,
                OriginalFileName = "po2.pdf",
                MimeType = "application/pdf",
                DriveFileId = "test-" + Guid.NewGuid().ToString("N"),
                UploadedByUserId = "test-user",
                UploadedAt = DateTimeOffset.UtcNow
            };
            db.BillingDocuments.Add(second);
            await db.SaveChangesAsync();

            Assert.Null(await BillingLock.ProblemAsync(db, seeded.Potential.PotentialId, null, seeded.Po.BillingDocumentId));
        }
        finally
        {
            await CleanAsync(db, seeded);
        }
    }

    [SqlServerFact]
    public async Task An_override_keeps_a_billable_potential_free_to_change_until_it_is_removed()
    {
        await using var db = IntegrationTestConnection.NewContext();
        var seeded = await SeedAsync(db, CrmStageRules.Billable);
        try
        {
            var id = seeded.Potential.PotentialId;
            await db.BillingProfiles.Where(p => p.BillingProfileId == seeded.Profile.BillingProfileId)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.ReadinessOverride, true).SetProperty(p => p.PoNumber, (string?)null));

            // The override counts as ready, so a change is allowed.
            Assert.Null(await BillingLock.ProblemAsync(db, id, (null, null, null, null), null));
            // Removing the override on a potential that is not ready is refused.
            Assert.NotNull(await BillingLock.ProblemAsync(db, id, null, null, ignoreOverride: true));
        }
        finally
        {
            await CleanAsync(db, seeded);
        }
    }

    [SqlServerFact]
    public async Task A_potential_outside_a_billable_stage_is_never_locked()
    {
        await using var db = IntegrationTestConnection.NewContext();
        var seeded = await SeedAsync(db, CrmStageRules.ClosedWon);
        try
        {
            Assert.Null(await BillingLock.ProblemAsync(db, seeded.Potential.PotentialId, (null, null, null, null), seeded.Po.BillingDocumentId));
        }
        finally
        {
            await CleanAsync(db, seeded);
        }
    }
}
