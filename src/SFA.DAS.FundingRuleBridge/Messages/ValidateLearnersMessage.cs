namespace SFA.DAS.FundingRuleBridge.Jobs.Messages;

public record ValidateLearnersMessage
{
    public List<ValidateLearnerMessage> Learners { get; init; } = [];
}
