using FluentValidation;
using My.Shared.Dtos.Crm;
using My.Shared.Rules;

namespace My.Shared.Validation;

public class CreatePotentialDtoValidator : AbstractValidator<CreatePotentialDto>
{
    public const int DescriptionMaxLength = 500;

    public CreatePotentialDtoValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("Potential name is required.")
            .MaximumLength(200).WithMessage("Potential name can't exceed 200 characters.");

        RuleFor(x => x.Description).MaximumLength(DescriptionMaxLength);
        RuleFor(x => x.NextAction).MaximumLength(CrmNextActionRules.TextMaxLength);

        RuleFor(x => x.CrmStageId)
            .NotEmpty().WithMessage("Stage is required.")
            .MaximumLength(450);

        RuleFor(x => x.Probability)
            .InclusiveBetween(CrmStageRules.ProbabilityMin, CrmStageRules.ProbabilityMax)
            .WithMessage("Probability must be a whole number from 0 to 100.");

        RuleFor(x => x.Amount)
            .GreaterThanOrEqualTo(0).When(x => x.Amount.HasValue)
            .WithMessage("Forecast revenue can't be negative.");

        RuleFor(x => x.ExpectedRevenue)
            .GreaterThanOrEqualTo(0).When(x => x.ExpectedRevenue.HasValue)
            .WithMessage("Expected revenue can't be negative.");

        RuleFor(x => x.OrganizationId).MaximumLength(450);
        RuleFor(x => x.DepartmentId).MaximumLength(450);
        RuleFor(x => x.ContactId).MaximumLength(450);
        RuleFor(x => x.AdditionalContactIds)
            .Must(ids => ids == null || ids.Count <= CrmPotentialContactRules.MaxAdditional)
            .WithMessage($"A potential can have at most {CrmPotentialContactRules.MaxAdditional} additional contacts.");
        RuleForEach(x => x.AdditionalContactIds).MaximumLength(450);
        RuleFor(x => x.RelationshipType).Custom(RelationshipTypeValidation.AddOptionalFailure);
        RuleFor(x => x.Source).MaximumLength(CrmPickListRules.ItemMaxLength);
        RuleFor(x => x.LostReason).MaximumLength(CrmPickListRules.ItemMaxLength);
    }
}

public class UpdatePotentialDtoValidator : AbstractValidator<UpdatePotentialDto>
{
    public UpdatePotentialDtoValidator()
    {
        RuleFor(x => x.PotentialId).NotEmpty().WithMessage("Potential id is required.");
        Include(new CreatePotentialDtoValidator());
    }
}

public class SetPotentialArchivedDtoValidator : AbstractValidator<SetPotentialArchivedDto>
{
    public SetPotentialArchivedDtoValidator()
    {
    }
}

public class CreatePotentialStatusDtoValidator : AbstractValidator<CreatePotentialStatusDto>
{
    public CreatePotentialStatusDtoValidator()
    {
        RuleFor(x => x.CrmStageId).NotEmpty().WithMessage("Stage is required.").MaximumLength(450);
        RuleFor(x => x.StatusDate).NotEmpty().WithMessage("Date is required.");
        RuleFor(x => x.Body)
            .NotEmpty().WithMessage("Status is required.")
            .MaximumLength(CreatePotentialDtoValidator.DescriptionMaxLength);
    }
}

public class CreateCrmDiscussionDtoValidator : AbstractValidator<CreateCrmDiscussionDto>
{
    public CreateCrmDiscussionDtoValidator()
    {
        RuleFor(x => x.Message)
            .NotEmpty().WithMessage("Discussion is required.")
            .MaximumLength(CreatePotentialDtoValidator.DescriptionMaxLength);
        RuleFor(x => x.MentionedUserIds).NotNull();
        RuleForEach(x => x.MentionedUserIds).NotEmpty().MaximumLength(CrmNotifyRecipientRules.UserIdMaxLength);
    }
}

public class CreateCrmStageDtoValidator : AbstractValidator<CreateCrmStageDto>
{
    public CreateCrmStageDtoValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("Stage name is required.")
            .MaximumLength(CrmStageRules.NameMaxLength);
        RuleFor(x => x.DefaultProbability)
            .InclusiveBetween(CrmStageRules.ProbabilityMin, CrmStageRules.ProbabilityMax)
            .WithMessage("Default percent must be a whole number from 0 to 100.");
        RuleFor(x => x.Outcome)
            .Must(outcome => CrmStageRules.TryCanonicalOutcome(outcome, out _))
            .WithMessage("Outcome must be Open, Closed Won, Billable, or Closed Lost.");
        RuleFor(x => x.StaleDaysOverride)
            .InclusiveBetween(CrmStaleRules.MinDays, CrmStaleRules.MaxDays)
            .When(x => x.StaleDaysOverride.HasValue)
            .WithMessage($"Stale days must be between {CrmStaleRules.MinDays} and {CrmStaleRules.MaxDays}.");
        RuleFor(x => x.ColorHex)
            .Must(CrmStageColorRules.IsValid)
            .WithMessage("Color must be one of the stage palette colors.");
    }
}

public class UpdateCrmStageDtoValidator : AbstractValidator<UpdateCrmStageDto>
{
    public UpdateCrmStageDtoValidator()
    {
        RuleFor(x => x.CrmStageId).NotEmpty().WithMessage("Stage id is required.");
        Include(new CreateCrmStageDtoValidator());
    }
}

public class ReorderCrmStagesDtoValidator : AbstractValidator<ReorderCrmStagesDto>
{
    public ReorderCrmStagesDtoValidator()
    {
        RuleFor(x => x.StageIds)
            .NotNull()
            .Must(ids => ids.Count > 0).WithMessage("Stage order is required.");
    }
}

public class SaveCrmRelationshipTypesDtoValidator : AbstractValidator<SaveCrmRelationshipTypesDto>
{
    public SaveCrmRelationshipTypesDtoValidator()
    {
        RuleFor(x => x.Types).NotNull();
    }
}

public class SaveCrmPickListDtoValidator : AbstractValidator<SaveCrmPickListDto>
{
    public SaveCrmPickListDtoValidator()
    {
        RuleFor(x => x.Items).NotNull();
    }
}

public class CrmStaleSettingsDtoValidator : AbstractValidator<CrmStaleSettingsDto>
{
    public CrmStaleSettingsDtoValidator()
    {
        RuleFor(x => x.Days)
            .InclusiveBetween(CrmStaleRules.MinDays, CrmStaleRules.MaxDays)
            .WithMessage($"Days must be between {CrmStaleRules.MinDays} and {CrmStaleRules.MaxDays}.");
    }
}

public class CrmAutoCalculateSettingsDtoValidator : AbstractValidator<CrmAutoCalculateSettingsDto>
{
}

public class UploadCrmAttachmentDtoValidator : AbstractValidator<UploadCrmAttachmentDto>
{
    public UploadCrmAttachmentDtoValidator()
    {
        RuleFor(x => x.FileName).NotEmpty().MaximumLength(CrmAttachmentRules.FileNameMaxLength);
        RuleFor(x => x.MimeType).MaximumLength(100);
        RuleFor(x => x.ContentBase64).NotEmpty().WithMessage("File content is required.");
        RuleFor(x => x.CrmStageId).MaximumLength(450);
    }
}

public class MoveCrmAttachmentStageDtoValidator : AbstractValidator<MoveCrmAttachmentStageDto>
{
    public MoveCrmAttachmentStageDtoValidator()
    {
        RuleFor(x => x.CrmStageId).NotEmpty().WithMessage("Stage is required.").MaximumLength(450);
    }
}

public class SetNextActionDtoValidator : AbstractValidator<SetNextActionDto>
{
    public SetNextActionDtoValidator()
    {
        RuleFor(x => x.NextAction).MaximumLength(CrmNextActionRules.TextMaxLength);
    }
}

public class SetCrmFollowDtoValidator : AbstractValidator<SetCrmFollowDto>
{
}

public class BulkUpdatePotentialsDtoValidator : AbstractValidator<BulkUpdatePotentialsDto>
{
    public const int MaxPotentials = 200;

    public BulkUpdatePotentialsDtoValidator()
    {
        RuleFor(x => x.PotentialIds)
            .NotNull()
            .Must(ids => ids != null && ids.Count > 0).WithMessage("Choose at least one potential.")
            .Must(ids => ids == null || ids.Count <= MaxPotentials).WithMessage($"Choose at most {MaxPotentials} potentials at a time.");
        RuleForEach(x => x.PotentialIds).NotEmpty().MaximumLength(450);
        RuleFor(x => x)
            .Must(x => !string.IsNullOrWhiteSpace(x.CrmStageId) || !string.IsNullOrWhiteSpace(x.OwnerUserId))
            .WithMessage("Choose a stage or an owner.");
        RuleFor(x => x.CrmStageId).MaximumLength(450);
        RuleFor(x => x.OwnerUserId).MaximumLength(CrmNotifyRecipientRules.UserIdMaxLength);
        RuleFor(x => x.LostReason).MaximumLength(CrmPickListRules.ItemMaxLength);
    }
}

public class MovePotentialStageDtoValidator : AbstractValidator<MovePotentialStageDto>
{
    public MovePotentialStageDtoValidator()
    {
        RuleFor(x => x.CrmStageId).NotEmpty().WithMessage("Stage is required.").MaximumLength(450);
        RuleFor(x => x.LostReason).MaximumLength(CrmPickListRules.ItemMaxLength);
    }
}

internal static class RelationshipTypeValidation
{
    internal static void AddOptionalFailure<T>(string? relationshipType, ValidationContext<T> context)
    {
        if (string.IsNullOrWhiteSpace(relationshipType))
            return;

        if (!context.RootContextData.TryGetValue(
                ValidationContextKeys.AllowedRelationshipTypes,
                out var allowedObj)
            || allowedObj is not IReadOnlyList<CrmRelationshipType> allowed)
        {
            context.AddFailure("Relationship type is not available.");
            return;
        }

        if (!CrmRelationshipTypeRules.IsAllowed(relationshipType, allowed))
            context.AddFailure($"Type must be one of: {string.Join(", ", allowed.Select(type => type.Name))}.");
    }
}

public class SaveBillingProfileDtoValidator : AbstractValidator<My.Shared.Dtos.Billing.SaveBillingProfileDto>
{
    public SaveBillingProfileDtoValidator()
    {
        RuleFor(x => x.PoNumber).MaximumLength(100);
        RuleFor(x => x.InvoicingMethod).MaximumLength(CrmPickListRules.ItemMaxLength);
        RuleFor(x => x.BillableContactName).MaximumLength(200);
        RuleFor(x => x.BillableContactEmail)
            .MaximumLength(200)
            .EmailAddress().When(x => !string.IsNullOrWhiteSpace(x.BillableContactEmail))
            .WithMessage("Billable contact email isn't a valid email address.");
        RuleFor(x => x.BillableContactPhone).MaximumLength(30);
    }
}

public class UploadBillingDocumentDtoValidator : AbstractValidator<My.Shared.Dtos.Billing.UploadBillingDocumentDto>
{
    public UploadBillingDocumentDtoValidator()
    {
        RuleFor(x => x.Kind).Must(BillingReadinessRules.IsValidKind).WithMessage("Document kind must be Agreement or PurchaseOrder.");
        RuleFor(x => x.FileName).NotEmpty().MaximumLength(200);
        RuleFor(x => x.ContentBase64).NotEmpty().WithMessage("File content is required.");
    }
}

public class SaveBillingScheduleDtoValidator : AbstractValidator<My.Shared.Dtos.Billing.SaveBillingScheduleDto>
{
    public const int MaxItems = 100;

    public SaveBillingScheduleDtoValidator()
    {
        RuleFor(x => x.Items).NotNull().Must(items => items == null || items.Count <= MaxItems)
            .WithMessage($"A billing schedule can have at most {MaxItems} rows.");
        RuleForEach(x => x.Items).ChildRules(item =>
        {
            item.RuleFor(i => i.ExpectedAmount).GreaterThanOrEqualTo(0).WithMessage("Expected amount can't be negative.");
            item.RuleFor(i => i.Milestone).MaximumLength(200);
        });
    }
}

public class SaveBillingOverrideDtoValidator : AbstractValidator<My.Shared.Dtos.Billing.SaveBillingOverrideDto>
{
    public SaveBillingOverrideDtoValidator()
    {
        RuleFor(x => x.Reason).MaximumLength(500);
        RuleFor(x => x.Reason).NotEmpty().When(x => x.Enabled)
            .WithMessage("Give a reason for the override.");
    }
}
