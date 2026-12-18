using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.EntityFrameworkCore;
using My.DAL.Models;
using My.Functions.Authorization;
using My.Functions.Helpers;
using My.Shared.Constants;
using My.Shared.Rules;

namespace My.Functions;

public partial class CrmFunctions
{
    /// <summary>
    /// Moves a potential to another stage from the pipeline board. Probability follows the new stage.
    /// A move into a Closed Lost stage needs a lost reason. The move is saved in the stage history.
    /// </summary>
    [Function("MoveCrmPotentialStage")]
    public async Task<IActionResult> MovePotentialStageAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "crmpotentials/{id}/stage")] HttpRequestData req,
        string id)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireScopedCrm(principal, out var userId, Constants.Roles.Editor) is { } denied)
            return denied;

        var (dto, error) = await RequestValidator.ReadJsonAndValidateAsync(req, moveStageValidator);
        if (error != null) return error;

        var potential = await db.Potentials.FirstOrDefaultAsync(p => p.PotentialId == id);
        if (potential == null)
            return new NotFoundObjectResult("Potential not found.");
        if (potential.IsArchived)
            return new BadRequestObjectResult("An archived potential can't be moved.");

        var stage = await db.CrmStages.AsNoTracking().FirstOrDefaultAsync(s => s.CrmStageId == dto!.CrmStageId);
        if (stage == null)
            return new BadRequestObjectResult("Stage not found.");

        if (!CrmBoardRules.IsMove(potential.CrmStageId, stage.CrmStageId))
            return new OkObjectResult(await LoadDetailAsync(potential.PotentialId, userId));

        if (await BillingMoveProblemAsync(potential.PotentialId, stage) is { } billingProblem)
            return new ObjectResult(billingProblem) { StatusCode = 409 };

        var lostReasons = await LostReasonsAsync();
        var problem = CrmPickListRules.LostReasonProblem(stage.Outcome, dto!.LostReason, lostReasons);
        if (problem != null)
            return new BadRequestObjectResult(problem);

        var previousName = await db.CrmStages.AsNoTracking()
            .Where(s => s.CrmStageId == potential.CrmStageId)
            .Select(s => s.Name)
            .FirstOrDefaultAsync();
        var autoCalculateEnabled = await AutoCalculateEnabledAsync();

        var before = MoveSnapshot(potential, previousName ?? "", null);
        ApplyStageMove(potential, stage, dto.LostReason, lostReasons, previousName, userId, DateTimeOffset.UtcNow, autoCalculateEnabled);
        await db.SaveChangesAsync();

        // Same notification as an edit-form stage change: followers and the owner hear about it.
        var changes = CrmChangeNotifyRules.BuildChanges(before, MoveSnapshot(potential, stage.Name, null));
        var emailWarning = await NotifyPotentialChangedAsync(
            userId, potential.PotentialId, potential.Name, stage.Name, potential.OwnerUserId, false, changes);

        var detail = await LoadDetailAsync(potential.PotentialId, userId);
        detail.EmailWarning = emailWarning;
        return new OkObjectResult(detail);
    }
}
