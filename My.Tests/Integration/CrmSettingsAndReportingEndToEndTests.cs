using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using My.Shared.Constants;
using My.Shared.Dtos.Contact;
using My.Shared.Dtos.Crm;
using My.Shared.Dtos.Paging;
using My.Shared.Rules;
using Xunit;

namespace My.Tests.Integration;

/// <summary>
/// CRM Settings, stages, pick lists, the dashboard, the Reporting page and its exports, archiving and the
/// user list, as described in Help → CRM and docs/initiatives/crm.md, through the real endpoints.
/// </summary>
[Collection(CrmEndToEndCollection.Name)]
public class CrmSettingsAndReportingEndToEndTests
{
    private static string Swatch => CrmStageColorRules.Palette[0].Hex;

    private static async Task<CrmStageDto> CreateStageAsync(CrmWorld world, string name, string outcome = "Open", int? staleDays = null, string? color = null)
    {
        var created = await world.Harness.CrmAsync("CreateCrmStage", world.Manager, "POST", "/api/crmstages",
            new CreateCrmStageDto { Name = name, DefaultProbability = 20, Outcome = outcome, StaleDaysOverride = staleDays, ColorHex = color });
        return created.As<CrmStageDto>();
    }

    private static Task<EndpointHarness.EndpointResult> DeleteStageAsync(CrmWorld world, string stageId) =>
        world.Harness.CrmAsync("DeleteCrmStage", world.Manager, "DELETE", $"/api/crmstages/{stageId}", null, stageId);

    [SqlServerFact]
    public async Task A_manager_manages_stages_and_the_rules_protect_stages_that_are_in_use()
    {
        await using var world = await CrmWorld.CreateAsync();
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var name = "Test stage " + suffix;
        CrmStageDto? stage = null;
        try
        {
            Assert.Equal(403, (await world.Harness.CrmAsync("CreateCrmStage", world.Editor, "POST", "/api/crmstages",
                new CreateCrmStageDto { Name = name, DefaultProbability = 20, Outcome = "Open" })).Status);

            stage = await CreateStageAsync(world, name, staleDays: 5, color: Swatch);
            Assert.Equal(5, stage.StaleDaysOverride);
            Assert.Equal(Swatch, stage.ColorHex);

            // Every role that can read CRM sees it.
            var readerView = (await world.Harness.CrmAsync("GetCrmStages", world.Reader, "GET", "/api/crmstages")).As<List<CrmStageDto>>();
            Assert.Contains(readerView, s => s.CrmStageId == stage.CrmStageId);

            // Checks on the new stage: a repeated name, an unknown outcome, a colour that is not a swatch, a stale override out of range.
            Assert.Equal(400, (await world.Harness.CrmAsync("CreateCrmStage", world.Manager, "POST", "/api/crmstages",
                new CreateCrmStageDto { Name = name.ToUpperInvariant(), DefaultProbability = 20, Outcome = "Open" })).Status);
            Assert.Equal(400, (await world.Harness.CrmAsync("CreateCrmStage", world.Manager, "POST", "/api/crmstages",
                new CreateCrmStageDto { Name = name + " b", DefaultProbability = 20, Outcome = "Sideways" })).Status);
            Assert.Equal(400, (await world.Harness.CrmAsync("CreateCrmStage", world.Manager, "POST", "/api/crmstages",
                new CreateCrmStageDto { Name = name + " c", DefaultProbability = 20, Outcome = "Open", ColorHex = "#123456" })).Status);
            Assert.Equal(400, (await world.Harness.CrmAsync("CreateCrmStage", world.Manager, "POST", "/api/crmstages",
                new CreateCrmStageDto { Name = name + " d", DefaultProbability = 20, Outcome = "Open", StaleDaysOverride = 0 })).Status);
            Assert.Equal(400, (await world.Harness.CrmAsync("CreateCrmStage", world.Manager, "POST", "/api/crmstages",
                new CreateCrmStageDto { Name = name + " e", DefaultProbability = 20, Outcome = "Open", StaleDaysOverride = 366 })).Status);

            // A potential in the stage: its outcome cannot change and it cannot be removed.
            var inStage = await world.CreatePotentialAsync(world.Editor, "In the new stage", stageId: stage.CrmStageId);
            var changeOutcome = await world.Harness.CrmAsync("UpdateCrmStage", world.Manager, "PUT", "/api/crmstages",
                new UpdateCrmStageDto { CrmStageId = stage.CrmStageId, Name = name, DefaultProbability = 20, Outcome = "Closed Won" });
            Assert.Equal(409, changeOutcome.Status);
            Assert.Equal(409, (await DeleteStageAsync(world, stage.CrmStageId)).Status);

            // Renaming and recolouring is fine while in use.
            var renamed = await world.Harness.CrmAsync("UpdateCrmStage", world.Manager, "PUT", "/api/crmstages",
                new UpdateCrmStageDto { CrmStageId = stage.CrmStageId, Name = name + " renamed", DefaultProbability = 25, Outcome = "Open", ColorHex = CrmStageColorRules.Palette[1].Hex });
            Assert.Equal(200, renamed.Status);
            Assert.Equal(CrmStageColorRules.Palette[1].Hex, renamed.As<CrmStageDto>().ColorHex);

            // Moved away, the stage can go.
            await world.MoveAsync(world.Editor, inStage.PotentialId, world.Lead.CrmStageId);
            Assert.Equal(204, (await DeleteStageAsync(world, stage.CrmStageId)).Status);
            stage = null;
        }
        finally
        {
            if (stage != null)
            {
                await using var db = world.Harness.NewDb();
                await db.Potentials.Where(p => p.CrmStageId == stage.CrmStageId).ExecuteDeleteAsync();
                await db.CrmStages.Where(s => s.CrmStageId == stage.CrmStageId).ExecuteDeleteAsync();
            }
        }
    }

    [SqlServerFact]
    public async Task Billable_is_an_accepted_stage_outcome()
    {
        await using var world = await CrmWorld.CreateAsync();
        var result = await world.Harness.CrmAsync("CreateCrmStage", world.Manager, "POST", "/api/crmstages",
            new CreateCrmStageDto { Name = "Billable test " + Guid.NewGuid().ToString("N")[..6], DefaultProbability = 100, Outcome = "Billable" });
        try
        {
            Assert.Equal(200, result.Status);
            Assert.Equal(CrmStageRules.Billable, result.As<CrmStageDto>().Outcome);
        }
        finally
        {
            if (result.Status == 200)
                await DeleteStageAsync(world, result.As<CrmStageDto>().CrmStageId);
        }
    }

    [SqlServerFact]
    public async Task Stale_days_are_a_manager_setting_and_a_stage_can_override_them()
    {
        await using var world = await CrmWorld.CreateAsync();
        await world.SetSettingAsync(Constants.SettingKeys.CrmStaleDays, "14");

        Assert.Equal(14, (await world.Harness.CrmAsync("GetCrmStaleDays", world.Reader, "GET", "/api/crmstaledays")).As<CrmStaleSettingsDto>().Days);
        Assert.Equal(403, (await world.Harness.CrmAsync("SaveCrmStaleDays", world.Editor, "PUT", "/api/crmstaledays", new CrmStaleSettingsDto { Days = 30 })).Status);
        Assert.Equal(400, (await world.Harness.CrmAsync("SaveCrmStaleDays", world.Manager, "PUT", "/api/crmstaledays", new CrmStaleSettingsDto { Days = 0 })).Status);
        Assert.Equal(400, (await world.Harness.CrmAsync("SaveCrmStaleDays", world.Manager, "PUT", "/api/crmstaledays", new CrmStaleSettingsDto { Days = 366 })).Status);

        // Three days quiet is not stale at 14 days, but is in a stage that overrides it to 1.
        var quickStage = await CreateStageAsync(world, "Quick stale " + Guid.NewGuid().ToString("N")[..6], staleDays: 1);
        var inLead = await world.CreatePotentialAsync(world.Editor, "Quiet in Lead");
        var inQuick = await world.CreatePotentialAsync(world.Editor, "Quiet in quick stage", stageId: quickStage.CrmStageId);
        try
        {
            await using (var db = world.Harness.NewDb())
            {
                var old = DateTimeOffset.UtcNow.AddDays(-3);
                await db.Potentials.Where(p => p.PotentialId == inLead.PotentialId || p.PotentialId == inQuick.PotentialId)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.CreatedAt, old).SetProperty(p => p.UpdatedAt, old));
            }

            var stale = await world.ListAsync(world.Editor, "stale=true&mine=true");
            Assert.DoesNotContain(stale, item => item.PotentialId == inLead.PotentialId);
            Assert.Contains(stale, item => item.PotentialId == inQuick.PotentialId);

            // Lowering the module default to 2 days catches the Lead one too.
            Assert.Equal(200, (await world.Harness.CrmAsync("SaveCrmStaleDays", world.Manager, "PUT", "/api/crmstaledays", new CrmStaleSettingsDto { Days = 2 })).Status);
            var lowered = await world.ListAsync(world.Editor, "stale=true&mine=true");
            Assert.Contains(lowered, item => item.PotentialId == inLead.PotentialId);
        }
        finally
        {
            await using var db = world.Harness.NewDb();
            await db.Potentials.Where(p => p.PotentialId == inQuick.PotentialId).ExecuteDeleteAsync();
            await db.CrmStages.Where(s => s.CrmStageId == quickStage.CrmStageId).ExecuteDeleteAsync();
        }
    }

    [SqlServerFact]
    public async Task Lost_reasons_and_sources_come_from_manager_pick_lists_that_a_used_entry_protects()
    {
        await using var world = await CrmWorld.CreateAsync();
        await world.SetSettingAsync(Constants.SettingKeys.CrmSources, "[\"Referral\",\"Website\"]");
        await world.SetSettingAsync(Constants.SettingKeys.CrmLostReasons, "[\"Price\",\"Timing\"]");

        Assert.Equal(["Price", "Timing"], (await world.Harness.CrmAsync("GetCrmLostReasons", world.Reader, "GET", "/api/crmlostreasons")).As<IReadOnlyList<string>>().ToArray());
        Assert.Equal(403, (await world.Harness.CrmAsync("SaveCrmSources", world.Editor, "PUT", "/api/crmsources", new SaveCrmPickListDto { Items = ["Referral"] })).Status);

        // A source is optional but must be on the list; capitalisation is tidied to the list's spelling.
        Assert.Equal(400, (await world.Harness.CrmAsync("CreateCrmPotential", world.Editor, "POST", "/api/crmpotentials",
            new CreatePotentialDto
            {
                Name = "Bad source", CrmStageId = world.Lead.CrmStageId, OrganizationId = world.Account.OrganizationId,
                ContactId = world.PrimaryContact.ContactId, Source = "Smoke signal"
            })).Status);
        var withSource = await world.CreatePotentialAsync(world.Editor, "Has source", dto => dto.Source = "referral");
        Assert.Equal("Referral", withSource.Source);

        // A source in use cannot be removed or renamed.
        var dropUsed = await world.Harness.CrmAsync("SaveCrmSources", world.Manager, "PUT", "/api/crmsources", new SaveCrmPickListDto { Items = ["Website"] });
        Assert.Equal(400, dropUsed.Status);
        Assert.Contains("Referral", dropUsed.ToString());
        Assert.Equal(200, (await world.Harness.CrmAsync("SaveCrmSources", world.Manager, "PUT", "/api/crmsources",
            new SaveCrmPickListDto { Items = ["Referral", "Website", "Trade show"] })).Status);

        // A lost reason may be given on creation in a Closed Lost stage, and the reason must be on the list.
        var lostBad = await world.Harness.CrmAsync("CreateCrmPotential", world.Editor, "POST", "/api/crmpotentials",
            new CreatePotentialDto
            {
                Name = "Born lost", CrmStageId = world.ClosedLost.CrmStageId, OrganizationId = world.Account.OrganizationId,
                ContactId = world.PrimaryContact.ContactId, LostReason = "Because"
            });
        Assert.Equal(400, lostBad.Status);
    }

    [SqlServerFact]
    public async Task The_dashboard_counts_follow_what_is_created_and_closed()
    {
        await using var world = await CrmWorld.CreateAsync();
        async Task<CrmDashboardDto> DashAsync() =>
            (await world.Harness.CrmAsync("GetCrmDashboard", world.Reader, "GET", $"/api/crmdashboard?today={DateTime.Today:yyyy-MM-dd}")).As<CrmDashboardDto>();

        var before = await DashAsync();
        var open = await world.CreatePotentialAsync(world.Editor, "Dash open", dto => { dto.Amount = 1000m; dto.Probability = 50; });
        var other = await world.CreatePotentialAsync(world.Editor, "Dash to win", dto => { dto.Amount = 400m; dto.Probability = 50; });

        var added = await DashAsync();
        Assert.Equal(before.OpenCount + 2, added.OpenCount);
        Assert.Equal(before.OpenForecastRevenue + 1400m, added.OpenForecastRevenue);

        await world.MoveAsync(world.Editor, other.PotentialId, world.ClosedWon.CrmStageId);
        var won = await DashAsync();
        Assert.Equal(before.OpenCount + 1, won.OpenCount);
        Assert.Equal(before.WonCount + 1, won.WonCount);
        Assert.NotNull(won.WinRatePercent);

        // An overdue next action adds to Overdue, on the day the browser says it is.
        await world.Harness.CrmAsync("SetCrmPotentialNextAction", world.Editor, "POST", $"/api/crmpotentials/{open.PotentialId}/next-action",
            new SetNextActionDto { NextAction = "Chase", NextActionDue = DateTime.Today.AddDays(-1) }, open.PotentialId);
        Assert.Equal(before.OverdueCount + 1, (await DashAsync()).OverdueCount);

        Assert.Equal(401, (await world.Harness.CrmAsync("GetCrmDashboard", null, "GET", "/api/crmdashboard")).Status);
    }

    [SqlServerFact]
    public async Task The_reporting_page_filters_sorts_and_exports_Excel_and_PDF_for_any_reader()
    {
        await using var world = await CrmWorld.CreateAsync();
        var marker = "Reportable " + Guid.NewGuid().ToString("N")[..6];
        var one = await world.CreatePotentialAsync(world.Editor, marker + " A", dto => { dto.Amount = 2000m; dto.Probability = 10; dto.ExpectedCloseDate = new DateTime(2031, 6, 1); });
        var two = await world.CreatePotentialAsync(world.Editor, marker + " B", dto => { dto.Amount = 500m; dto.Probability = 10; dto.ExpectedCloseDate = new DateTime(2031, 9, 1); });

        var report = (await world.Harness.CrmAsync("GetCrmReport", world.Reader, "GET",
            $"/api/crmreport?PageNumber=1&PageSize=50&Search={Uri.EscapeDataString(marker)}")).As<PagedResponse<CrmReportRowDto>>();
        Assert.Equal(2, report.TotalCount);
        var rows = report.Items.ToList();
        Assert.All(rows, row => Assert.Equal(world.Account.Name, row.AccountName));
        Assert.Equal(200m, rows.Single(r => r.PotentialId == one.PotentialId).ExpectedRevenue);

        // The closing-date filter on the report.
        var june = (await world.Harness.CrmAsync("GetCrmReport", world.Reader, "GET",
            $"/api/crmreport?PageNumber=1&PageSize=50&Search={Uri.EscapeDataString(marker)}&from=2031-06-01&to=2031-06-30")).As<PagedResponse<CrmReportRowDto>>();
        Assert.Equal([one.PotentialId], june.Items.Select(r => r.PotentialId).ToArray());
        var backwards = await world.Harness.CrmAsync("GetCrmReport", world.Reader, "GET", "/api/crmreport?from=2031-06-30&to=2031-06-01");
        Assert.Equal(400, backwards.Status);

        // Excel and PDF carry the same rows. A CSV is built in the browser, so the server refuses it.
        var xlsx = Assert.IsType<FileContentResult>((await world.Harness.CrmAsync("GetCrmReportExport", world.Reader, "GET",
            $"/api/crmreportexport?format=xlsx&Search={Uri.EscapeDataString(marker)}&highlight=true")).Raw);
        Assert.StartsWith("application/vnd.openxmlformats", xlsx.ContentType);
        Assert.Equal((byte)'P', xlsx.FileContents[0]); // a zip package
        using (var workbook = new ClosedXML.Excel.XLWorkbook(new MemoryStream(xlsx.FileContents)))
        {
            var text = string.Join("|", workbook.Worksheets.First().CellsUsed().Select(c => c.GetString()));
            Assert.Contains(marker + " A", text);
            Assert.Contains(marker + " B", text);
        }

        QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community; // set at startup in the real host
        var pdf = Assert.IsType<FileContentResult>((await world.Harness.CrmAsync("GetCrmReportExport", world.Reader, "GET",
            $"/api/crmreportexport?format=pdf&Search={Uri.EscapeDataString(marker)}")).Raw);
        Assert.Equal("application/pdf", pdf.ContentType);
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(pdf.FileContents, 0, 4));

        Assert.Equal(400, (await world.Harness.CrmAsync("GetCrmReportExport", world.Reader, "GET", "/api/crmreportexport?format=csv")).Status);
        Assert.Equal(401, (await world.Harness.CrmAsync("GetCrmReportExport", null, "GET", "/api/crmreportexport?format=xlsx")).Status);
        Assert.Equal(403, (await world.Harness.CrmAsync("GetCrmReportExport", await world.Harness.CreateUserAsync("Nobody"), "GET", "/api/crmreportexport?format=xlsx")).Status);
    }

    [SqlServerFact]
    public async Task An_archived_potential_leaves_the_list_cannot_be_edited_and_a_manager_can_restore_it()
    {
        await using var world = await CrmWorld.CreateAsync();
        var potential = await world.CreatePotentialAsync(world.Editor, "To archive");
        Assert.Equal(200, (await world.Harness.CrmAsync("ArchiveCrmPotential", world.Manager, "POST",
            $"/api/crmpotentials/{potential.PotentialId}/archive", new SetPotentialArchivedDto { IsArchived = true }, potential.PotentialId)).Status);

        Assert.DoesNotContain(await world.ListAsync(world.Editor, "mine=true"), item => item.PotentialId == potential.PotentialId);
        Assert.Contains(await world.ListAsync(world.Editor, "mine=true&includeArchived=true"), item => item.PotentialId == potential.PotentialId);

        var edit = await world.Harness.CrmAsync("UpdateCrmPotential", world.Editor, "PUT", "/api/crmpotentials",
            new UpdatePotentialDto
            {
                PotentialId = potential.PotentialId, Name = "Changed", CrmStageId = potential.CrmStageId, Probability = potential.Probability,
                OrganizationId = world.Account.OrganizationId, ContactId = world.PrimaryContact.ContactId
            });
        Assert.Equal(400, edit.Status);
        Assert.Equal(400, (await world.Harness.CrmAsync("SetCrmPotentialNextAction", world.Editor, "POST",
            $"/api/crmpotentials/{potential.PotentialId}/next-action", new SetNextActionDto { NextAction = "x" }, potential.PotentialId)).Status);

        await world.Harness.CrmAsync("ArchiveCrmPotential", world.Manager, "POST",
            $"/api/crmpotentials/{potential.PotentialId}/archive", new SetPotentialArchivedDto { IsArchived = false }, potential.PotentialId);
        Assert.Contains(await world.ListAsync(world.Editor, "mine=true"), item => item.PotentialId == potential.PotentialId);
    }

    [SqlServerFact]
    public async Task The_CRM_user_list_holds_only_people_with_a_CRM_role()
    {
        await using var world = await CrmWorld.CreateAsync();
        var outsider = await world.Harness.CreateUserAsync("Has No Role");

        var users = (await world.Harness.CrmAsync("GetCrmUsers", world.Reader, "GET", "/api/crmusers")).As<List<CrmUserDto>>();
        foreach (var member in new[] { world.Manager, world.Editor, world.Reader, world.Analyst })
            Assert.Contains(users, user => user.UserId == member.Id && user.Name == member.Name);
        Assert.DoesNotContain(users, user => user.UserId == outsider.Id);
        // Alphabetical, for the @ picker and the owner pickers.
        Assert.Equal(users.OrderBy(user => user.Name, StringComparer.OrdinalIgnoreCase).Select(user => user.UserId), users.Select(user => user.UserId));
        Assert.Equal(403, (await world.Harness.CrmAsync("GetCrmUsers", world.Analyst, "GET", "/api/crmusers")).Status);
    }

    [SqlServerFact]
    public async Task Editing_a_contact_from_a_potential_needs_Editor_on_Organizations_as_well()
    {
        await using var world = await CrmWorld.CreateAsync();
        var result = await world.Harness.CrmAsync("UpdateCrmContact", world.Editor, "PUT", "/api/crmcontacts",
            new UpdateContactDto { ContactId = world.PrimaryContact.ContactId, Name = "Renamed", Email = "renamed@example.com" });
        // A CRM Editor alone is refused; the page also hides the button for them.
        Assert.Equal(403, result.Status);
        await using var db = world.Harness.NewDb();
        Assert.Equal("Pat Primary", (await db.Contacts.SingleAsync(c => c.ContactId == world.PrimaryContact.ContactId)).Name);
    }
}
