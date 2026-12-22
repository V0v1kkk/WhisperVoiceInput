using Akka.Actor;
using Akka.TestKit;
using NUnit.Framework;
using Serilog;
using WhisperVoiceInput.Abstractions;
using WhisperVoiceInput.Actors;
using WhisperVoiceInput.Messages;
using WhisperVoiceInput.Models;
using WhisperVoiceInput.Tests.TestBase;
using WhisperVoiceInput.Tests.TestDoubles;

namespace WhisperVoiceInput.Tests.Actors;

[TestFixture]
public class WaylandOutputTests : AkkaTestBase
{
    private MockClipboardService _mockClipboardService = null!;
    private MockWaylandInputMethodClient _waylandClient = null!;

    public override void Setup()
    {
        base.Setup();
        _mockClipboardService = new MockClipboardService();
        _waylandClient = new MockWaylandInputMethodClient();
    }

    private IActorRef CreateResultSaverUnderProbe(TestProbe parentProbe, AppSettings settings)
    {
        return parentProbe.ChildActorOf(
            Props.Create(() => new ResultSaverActor(settings, Logger, _mockClipboardService, _waylandClient)));
    }

    [Test]
    public void ResultSaverActor_WaylandInputMethod_CommitsViaWayland_WhenCommitSucceeds()
    {
        _waylandClient.CommitResult = WaylandCommitResult.Committed;

        var parentProbe = CreateTestProbe();
        var settings = TestSettings with { OutputType = ResultOutputType.WaylandInputMethod };
        var actor = CreateResultSaverUnderProbe(parentProbe, settings);

        actor.Tell(new ResultAvailableEvent("Hello from test"));

        parentProbe.ExpectMsg<ResultSavedEvent>(msg => msg.Text == "Hello from test");
        Assert.That(_waylandClient.LastCommittedText, Is.EqualTo("Hello from test"));
        Assert.That(_waylandClient.CommitCallCount, Is.EqualTo(1));
    }

    [TestCase(WaylandCommitResult.NotSent)]
    [TestCase(WaylandCommitResult.PossiblyPartial)]
    public void Should_Fall_Back_To_Clipboard_When_Commit_Fails(WaylandCommitResult result)
    {
        _waylandClient.CommitResult = result;

        var parentProbe = CreateTestProbe();
        var settings = TestSettings with
        {
            OutputType = ResultOutputType.WaylandInputMethod,
            WaylandImeFallbackType = ResultOutputType.ClipboardAvaloniaApi
        };
        var actor = CreateResultSaverUnderProbe(parentProbe, settings);

        actor.Tell(new ResultAvailableEvent("Fallback text"));

        parentProbe.ExpectMsg<ResultSavedEvent>(msg => msg.Text == "Fallback text");
        Assert.That(_waylandClient.CommitCallCount, Is.EqualTo(1));
        Assert.That(_mockClipboardService.SetTextCallCount, Is.EqualTo(1));
        Assert.That(_mockClipboardService.LastText, Is.EqualTo("Fallback text"));
    }

    [Test]
    public void ResultSaverActor_WaylandInputMethod_UsesDefaultFallback_WhenFallbackIsWaylandInputMethod()
    {
        _waylandClient.CommitResult = WaylandCommitResult.NotSent;

        var parentProbe = CreateTestProbe();
        var settings = TestSettings with
        {
            OutputType = ResultOutputType.WaylandInputMethod,
            WaylandImeFallbackType = ResultOutputType.WaylandInputMethod
        };
        var actor = CreateResultSaverUnderProbe(parentProbe, settings);

        actor.Tell(new ResultAvailableEvent("Guard text"));

        parentProbe.ExpectMsg<ResultSavedEvent>(msg => msg.Text == "Guard text");
        Assert.That(_waylandClient.CommitCallCount, Is.EqualTo(1));
        Assert.That(_mockClipboardService.SetTextCallCount, Is.EqualTo(0),
            "Recursion guard: WaylandInputMethod fallback is silently skipped");
    }

    [Test]
    public void ResultSaverActor_WaylandInputMethod_SkipsOutput_WhenFallbackIsNone()
    {
        _waylandClient.CommitResult = WaylandCommitResult.NotSent;

        var parentProbe = CreateTestProbe();
        var settings = TestSettings with
        {
            OutputType = ResultOutputType.WaylandInputMethod,
            WaylandImeFallbackType = ResultOutputType.None
        };
        var actor = CreateResultSaverUnderProbe(parentProbe, settings);

        actor.Tell(new ResultAvailableEvent("None guard text"));

        parentProbe.ExpectMsg<ResultSavedEvent>(msg => msg.Text == "None guard text");
        Assert.That(_waylandClient.CommitCallCount, Is.EqualTo(1));
        Assert.That(_mockClipboardService.SetTextCallCount, Is.EqualTo(0),
            "None fallback means do nothing");
    }

    [Test]
    public void ResultSaverActor_WaylandInputMethod_AlsoRunsFallback_WhenAlwaysRunFallbackEnabled()
    {
        _waylandClient.CommitResult = WaylandCommitResult.Committed;

        var parentProbe = CreateTestProbe();
        var settings = TestSettings with
        {
            OutputType = ResultOutputType.WaylandInputMethod,
            WaylandImeFallbackType = ResultOutputType.ClipboardAvaloniaApi,
            WaylandImeAlwaysRunFallback = true
        };
        var actor = CreateResultSaverUnderProbe(parentProbe, settings);

        actor.Tell(new ResultAvailableEvent("Dual output text"));

        parentProbe.ExpectMsg<ResultSavedEvent>(msg => msg.Text == "Dual output text");
        Assert.That(_waylandClient.CommitCallCount, Is.EqualTo(1), "IME commit should be called");
        Assert.That(_mockClipboardService.SetTextCallCount, Is.EqualTo(1),
            "Fallback should also run even though IME succeeded");
        Assert.That(_mockClipboardService.LastText, Is.EqualTo("Dual output text"));
    }

    [Test]
    public void ResultSaverActor_WaylandInputMethod_DoesNotRunFallbackOnSuccess_WhenAlwaysRunFallbackDisabled()
    {
        _waylandClient.CommitResult = WaylandCommitResult.Committed;

        var parentProbe = CreateTestProbe();
        var settings = TestSettings with
        {
            OutputType = ResultOutputType.WaylandInputMethod,
            WaylandImeFallbackType = ResultOutputType.ClipboardAvaloniaApi,
            WaylandImeAlwaysRunFallback = false
        };
        var actor = CreateResultSaverUnderProbe(parentProbe, settings);

        actor.Tell(new ResultAvailableEvent("Single output text"));

        parentProbe.ExpectMsg<ResultSavedEvent>(msg => msg.Text == "Single output text");
        Assert.That(_waylandClient.CommitCallCount, Is.EqualTo(1));
        Assert.That(_mockClipboardService.SetTextCallCount, Is.EqualTo(0),
            "Fallback should NOT run when IME succeeded and always-run is off");
    }

    [Test]
    public void ResultSaverActor_WaylandInputMethod_AlwaysRunFallback_StillFallsBack_WhenCommitFails()
    {
        _waylandClient.CommitResult = WaylandCommitResult.NotSent;

        var parentProbe = CreateTestProbe();
        var settings = TestSettings with
        {
            OutputType = ResultOutputType.WaylandInputMethod,
            WaylandImeFallbackType = ResultOutputType.ClipboardAvaloniaApi,
            WaylandImeAlwaysRunFallback = true
        };
        var actor = CreateResultSaverUnderProbe(parentProbe, settings);

        actor.Tell(new ResultAvailableEvent("Failed commit text"));

        parentProbe.ExpectMsg<ResultSavedEvent>(msg => msg.Text == "Failed commit text");
        Assert.That(_waylandClient.CommitCallCount, Is.EqualTo(1));
        Assert.That(_mockClipboardService.SetTextCallCount, Is.EqualTo(1),
            "Fallback runs on failure regardless of always-run setting");
    }

    [Test]
    public void FullPipeline_WaylandInputMethod_DeliversTextToResultSaver()
    {
        _waylandClient.CommitResult = WaylandCommitResult.Committed;

        var mockPropsFactory = new TestActorPropsFactory(this);
        var settings = TestSettings with { OutputType = ResultOutputType.WaylandInputMethod };

        var orchestrator = Sys.ActorOf(
            Props.Create(() => new MainOrchestratorActor(
                    mockPropsFactory,
                    _mockClipboardService,
                    _waylandClient,
                    Logger,
                    settings,
                    TestRetrySettings,
                    mockPropsFactory.ObserverProbe.Ref)),
                "orchestrator-wayland");

        orchestrator.Tell(new ToggleCommand());
        mockPropsFactory.AudioRecordingProbe.ExpectMsg<RecordCommand>();

        orchestrator.Tell(new ToggleCommand());
        mockPropsFactory.AudioRecordingProbe.ExpectMsg<StopRecordingCommand>();

        orchestrator.Tell(new AudioRecordedEvent("/tmp/test.wav"));
        mockPropsFactory.TranscribingProbe.ExpectMsg<TranscribeCommand>();

        orchestrator.Tell(new TranscriptionCompletedEvent("Wayland test text"));

        mockPropsFactory.ResultSaverProbe.ExpectMsg<ResultAvailableEvent>(msg =>
            msg.Text == "Wayland test text");
    }
}
