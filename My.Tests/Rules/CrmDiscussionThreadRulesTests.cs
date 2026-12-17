using My.Shared.Rules;
using Xunit;

namespace My.Tests.Rules;

public class CrmDiscussionThreadRulesTests
{
    [Fact]
    public void Can_reply_to_a_top_level_comment() =>
        Assert.True(CrmDiscussionThreadRules.CanReplyTo(parentsOwnParentId: null));

    [Fact]
    public void Cannot_reply_to_a_reply() =>
        Assert.False(CrmDiscussionThreadRules.CanReplyTo(parentsOwnParentId: "some-id"));
}
