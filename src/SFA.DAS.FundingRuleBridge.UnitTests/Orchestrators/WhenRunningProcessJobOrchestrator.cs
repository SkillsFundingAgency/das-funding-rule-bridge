using Microsoft.DurableTask;
using Microsoft.Extensions.Logging.Testing;
using SFA.DAS.FundingRuleBridge.Jobs.Activities;
using SFA.DAS.FundingRuleBridge.Jobs.Domain;
using SFA.DAS.FundingRuleBridge.Jobs.Messages;
using SFA.DAS.FundingRuleBridge.Jobs.Orchestrators;

namespace SFA.DAS.FundingRuleBridge.UnitTests.Orchestrators;

public class WhenRunningProcessJobOrchestrator
{
    private const string InstanceId = "777";
    private Mock<TaskOrchestrationContext> _context;
    private FakeLogger<ProcessJobOrchestrator> _fakeLogger;

    [SetUp]
    public void Setup()
    {
        _context = new Mock<TaskOrchestrationContext>();
        _fakeLogger = new FakeLogger<ProcessJobOrchestrator>();
        _context
            .Setup(x => x.CreateReplaySafeLogger<ProcessJobOrchestrator>())
            .Returns(_fakeLogger);
        _context
            .Setup(x => x.InstanceId)
            .Returns(InstanceId);
    }

    [Test, MoqAutoData]
    public async Task Then_If_The_Download_Throws_Then_Fail_The_Job(ProcessJobMessage message, JobInfo jobInfo)
    {
        // arrange
        _context
            .Setup(x => x.GetInput<JobInfo>())
            .Returns(jobInfo);
        
        _context
            .Setup(x => x.CallActivityAsync<List<LearnerSummary>>(nameof(DownloadAndParseIlrActivity), It.IsAny<JobInfo>(), It.IsAny<TaskOptions?>()))
            .ThrowsAsync(new TaskFailedException(nameof(DownloadAndParseIlrActivity), 777, new Exception()));

        // act
        var result = await ProcessJobOrchestrator.RunOrchestrator(_context.Object);

        // assert
        result.Should().BeFalse();
        
        _fakeLogger.LatestRecord.Message.Should().Be("ProcessJobOrchestrator failed");
        var scope = _fakeLogger.LatestRecord.Scopes[1] as List<KeyValuePair<string, object?>>;
        scope.Should().NotBeNull();
        scope.Should().ContainEquivalentOf(new KeyValuePair<string, object?>("Reason", "An exception occurred"));
    }
    
    [Test, MoqAutoData]
    public async Task Then_The_Job_Info_Is_Passed_To_DownloadAndParseIlrActivity(JobInfo jobInfo)
    {
        // arrange
        _context
            .Setup(x => x.GetInput<JobInfo>())
            .Returns(jobInfo);
        
        JobInfo? capturedJobInfo = null;
        _context
            .Setup(x => x.CallActivityAsync<List<LearnerSummary>>(nameof(DownloadAndParseIlrActivity), It.IsAny<JobInfo>(), It.IsAny<TaskOptions?>()))
            .Callback<TaskName, object?, TaskOptions?>((_, jobInfo, __) =>
            {
                capturedJobInfo = jobInfo as JobInfo;
            })
            .ThrowsAsync(new TaskFailedException(nameof(DownloadAndParseIlrActivity), 777, new Exception()));

        // act
        await ProcessJobOrchestrator.RunOrchestrator(_context.Object);

        // assert
        capturedJobInfo.Should().NotBeNull();
        capturedJobInfo.Should().BeEquivalentTo(jobInfo);
    }

    [Test, MoqAutoData]
    public async Task Then_The_Job_Is_Processed_Successfully(LearnerSummary learnerSummary, JobInfo jobInfo)
    {
        // arrange
        var validationSummary = new ValidationSummary("Uln", ValidationStatus.Passed, [], []);

        _context
            .Setup(x => x.GetInput<JobInfo>())
            .Returns(jobInfo);

        _context
            .Setup(x => x.CallActivityAsync<List<LearnerSummary>>(nameof(DownloadAndParseIlrActivity), It.IsAny<JobInfo>(), It.IsAny<TaskOptions?>()))
            .ReturnsAsync([learnerSummary]);

        _context
            .Setup(x => x.CallActivityAsync<List<ValidationSummary>>(nameof(ValidateLearnersActivity), It.IsAny<ValidateLearnersMessage>(), It.IsAny<TaskOptions?>()))
            .ReturnsAsync(value:[validationSummary], delay: TimeSpan.FromMilliseconds(200));

        _context
            .Setup(x => x.CurrentUtcDateTime)
            .Returns(() => DateTime.UtcNow);

        // act
        var result = await ProcessJobOrchestrator.RunOrchestrator(_context.Object);

        // assert
        result.Should().BeTrue();
        _context.Verify(x => x.CallActivityAsync(nameof(WriteJobsResultsActivity), It.IsAny<WriteJobResultsRequest>(), It.IsAny<TaskOptions?>()), Times.Never());
        
        _fakeLogger.LatestRecord.Message.Should().Be("ProcessJobOrchestrator completed successfully");
        
        // first scope
        var scope = _fakeLogger.LatestRecord.Scopes[0] as List<KeyValuePair<string, object?>>;
        scope.Should().ContainEquivalentOf(new KeyValuePair<string, object?>("JobId", jobInfo.JobId));
        scope.Should().ContainEquivalentOf(new KeyValuePair<string, object?>("CorrelationId", _context.Object.InstanceId));
        
        // second scope
        scope = _fakeLogger.LatestRecord.Scopes[1] as List<KeyValuePair<string, object?>>;
        scope.Should().ContainEquivalentOf(new KeyValuePair<string, object?>("ValidLearnerCount", 1));
        scope.Should().ContainEquivalentOf(new KeyValuePair<string, object?>("InvalidLearnerCount", 0));
        
        var durationPair = scope.Find(x => x.Key == "Duration");
        var duration = TimeSpan.Parse(durationPair.Value as string);
        duration.Should().BeCloseTo(TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(100));
    }

    [Test, MoqAutoData]
    public async Task Then_Learners_Are_Validated_In_Batches(JobInfo jobInfo)
    {
        // arrange
        var learnerCount = ProcessJobOrchestrator.ValidationBatchSize * 2 + 1;
        var learners = Enumerable.Range(0, learnerCount)
            .Select(i => new LearnerSummary { LearnRefNumber = $"L{i}", DateOfBirth = new DateOnly(2000, 1, 1), Courses = [] })
            .ToList();

        _context
            .Setup(x => x.GetInput<JobInfo>())
            .Returns(jobInfo);

        _context
            .Setup(x => x.CallActivityAsync<List<LearnerSummary>>(nameof(DownloadAndParseIlrActivity), It.IsAny<JobInfo>(), It.IsAny<TaskOptions?>()))
            .ReturnsAsync(learners);

        var capturedBatches = new List<ValidateLearnersMessage>();
        _context
            .Setup(x => x.CallActivityAsync<List<ValidationSummary>>(nameof(ValidateLearnersActivity), It.IsAny<ValidateLearnersMessage>(), It.IsAny<TaskOptions?>()))
            .Callback<TaskName, object?, TaskOptions?>((_, input, __) => capturedBatches.Add((ValidateLearnersMessage)input!))
            .ReturnsAsync((TaskName _, object? input, TaskOptions? __) => ((ValidateLearnersMessage)input!).Learners
                .Select(x => new ValidationSummary(x.Uln, ValidationStatus.Passed, [], []))
                .ToList());

        _context
            .Setup(x => x.CurrentUtcDateTime)
            .Returns(() => DateTime.UtcNow);

        // act
        var result = await ProcessJobOrchestrator.RunOrchestrator(_context.Object);

        // assert
        result.Should().BeTrue();
        capturedBatches.Select(x => x.Learners.Count).Should().Equal(ProcessJobOrchestrator.ValidationBatchSize, ProcessJobOrchestrator.ValidationBatchSize, 1);
        capturedBatches.SelectMany(x => x.Learners).Select(x => x.Uln).Should().Equal(learners.Select(x => x.LearnRefNumber));
        capturedBatches.SelectMany(x => x.Learners).Should().AllSatisfy(x =>
        {
            x.JobId.Should().Be(jobInfo.JobId);
            x.CorrelationId.Should().Be(InstanceId);
            x.Ukprn.Should().Be(jobInfo.Ukprn);
        });

        var scope = _fakeLogger.LatestRecord.Scopes[1] as List<KeyValuePair<string, object?>>;
        scope.Should().ContainEquivalentOf(new KeyValuePair<string, object?>("ValidLearnerCount", learnerCount));
    }
}
