using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging.Abstractions;
using SFA.DAS.FundingRuleBridge.Jobs.Activities;
using SFA.DAS.FundingRuleBridge.Jobs.Data;
using SFA.DAS.FundingRuleBridge.Jobs.Domain;
using SFA.DAS.FundingRuleBridge.Jobs.Messages;

namespace SFA.DAS.FundingRuleBridge.UnitTests.Activities;

public class ValidateLearnersActivityTests
{
    private Mock<IRulesRepository> _rulesRepository = null!;
    private Mock<FunctionContext> _functionContext = null!;

    [SetUp]
    public void SetUp()
    {
        _rulesRepository = new Mock<IRulesRepository>();
        _functionContext = new Mock<FunctionContext>();
        _functionContext.Setup(x => x.CancellationToken).Returns(CancellationToken.None);
    }

    [Test]
    public async Task Then_A_Summary_Is_Returned_For_Each_Learner_In_Order()
    {
        // arrange
        _rulesRepository
            .Setup(x => x.GetActiveRulesForDatesAsync(It.IsAny<List<DateTime>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var sut = new ValidateLearnersActivity(_rulesRepository.Object, [], NullLogger<ValidateLearnersActivity>.Instance);
        var input = new ValidateLearnersMessage
        {
            Learners = [new ValidateLearnerMessage { Uln = "A" }, new ValidateLearnerMessage { Uln = "B" }, new ValidateLearnerMessage { Uln = "C" }]
        };

        // act
        var result = await sut.Run(input, _functionContext.Object);

        // assert
        result.Select(x => x.Uln).Should().Equal("A", "B", "C");
        result.Should().AllSatisfy(x => x.Status.Should().Be(ValidationStatus.Passed));
    }

    [Test]
    public async Task Then_A_Failing_Learner_Does_Not_Affect_The_Rest_Of_The_Batch()
    {
        // arrange
        _rulesRepository
            .SetupSequence(x => x.GetActiveRulesForDatesAsync(It.IsAny<List<DateTime>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([])
            .ThrowsAsync(new InvalidOperationException())
            .ReturnsAsync([]);
        var sut = new ValidateLearnersActivity(_rulesRepository.Object, [], NullLogger<ValidateLearnersActivity>.Instance);
        var input = new ValidateLearnersMessage
        {
            Learners = [new ValidateLearnerMessage { Uln = "A" }, new ValidateLearnerMessage { Uln = "B" }, new ValidateLearnerMessage { Uln = "C" }]
        };

        // act
        var result = await sut.Run(input, _functionContext.Object);

        // assert
        result.Select(x => x.Status).Should().Equal(ValidationStatus.Passed, ValidationStatus.SystemError, ValidationStatus.Passed);
    }
}
