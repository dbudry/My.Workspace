using My.Shared.Dtos.Crm;
using My.Shared.Rules;
using My.Shared.Validation;
using Xunit;

namespace My.Tests.Validation;

public class CrmMoveStageValidatorTests
{
    private readonly MovePotentialStageDtoValidator validator = new();

    [Fact]
    public void A_stage_is_required() =>
        Assert.False(validator.Validate(new MovePotentialStageDto { CrmStageId = "" }).IsValid);

    [Fact]
    public void A_stage_alone_is_valid() =>
        Assert.True(validator.Validate(new MovePotentialStageDto { CrmStageId = "stage-1" }).IsValid);

    [Fact]
    public void A_lost_reason_cannot_be_too_long() =>
        Assert.False(validator.Validate(new MovePotentialStageDto
        {
            CrmStageId = "stage-1",
            LostReason = new string('x', CrmPickListRules.ItemMaxLength + 1)
        }).IsValid);
}
