using Akka.Actor;
using FluentAssertions;
using NUnit.Framework;
using WhisperVoiceInput.Abstractions;
using WhisperVoiceInput.Actors;
using WhisperVoiceInput.Helpers;
using WhisperVoiceInput.Messages;
using WhisperVoiceInput.Models;
using WhisperVoiceInput.Tests.TestBase;
using WhisperVoiceInput.Tests.TestDoubles;

namespace WhisperVoiceInput.Tests.Actors;

[TestFixture]
[Platform("Linux")]
[NonParallelizable] // The fake executable temporarily replaces wl-copy in PATH.
public class ResultSaverWlCopyTests : AkkaTestBase
{
    private string? _originalPath;
    private string _directory = null!;
    private string InputPath => Path.Combine(_directory, "stdin");
    private string ArgumentCountPath => Path.Combine(_directory, "argument-count");

    public override void Setup()
    {
        base.Setup();
        _directory = Path.Combine(Path.GetTempPath(), $"whisper-wl-copy-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_directory);
        var executable = Path.Combine(_directory, "wl-copy");
        File.WriteAllText(executable,
            "#!/bin/sh\n" +
            $"printf '%s' \"$#\" > {ShellHelper.ShellEscape(ArgumentCountPath)}\n" +
            $"if [ \"$#\" -eq 0 ]; then /bin/cat > {ShellHelper.ShellEscape(InputPath)}; " +
            $"else : > {ShellHelper.ShellEscape(InputPath)}; fi\n");
        if (OperatingSystem.IsLinux())
            File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        _originalPath = Environment.GetEnvironmentVariable("PATH");
        Environment.SetEnvironmentVariable("PATH", _directory + Path.PathSeparator + _originalPath);
    }

    public override void TearDown()
    {
        try
        {
            base.TearDown();
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", _originalPath);
            Directory.Delete(_directory, recursive: true);
        }
    }

    [TestCase("Параметр -5 и диапазон 10-50.", TestName = "Should_Copy_Text_With_Dash_And_Digit")]
    [TestCase("Первая строка\n- пункт списка\n\nПоследняя строка\n", TestName = "Should_Preserve_Newlines")]
    [TestCase("  Кавычки: \"текст\", 'слово', C:\\audio\\file; $(echo test) 🎙️  ", TestName = "Should_Preserve_Quotes_Whitespace_And_Unicode")]
    [TestCase("--clear", TestName = "Should_Treat_Options_As_Text")]
    [TestCase("", TestName = "Should_Close_Standard_Input_For_Empty_Text")]
    public void Should_Copy_Exact_Text_Through_Standard_Input(string text)
    {
        AssertCopied(text, ResultOutputType.WlCopy);
    }

    [Test]
    public void Should_Copy_Text_Larger_Than_Command_Line_Limit()
    {
        AssertCopied(new string('я', 200_000), ResultOutputType.WlCopy);
    }

    [Test]
    public void Should_Copy_Through_WlCopy_After_Successful_Ime_Commit()
    {
        AssertCopied("Результат\nЗначение -5\n", ResultOutputType.WaylandInputMethod);
    }

    [TestCase(ResultOutputType.WtypeType, "wtype")]
    [TestCase(ResultOutputType.YdotoolType, "ydotool")]
    public void Should_Not_Type_Again_After_Possibly_Partial_Commit(ResultOutputType fallback, string executable)
    {
        File.Copy(Path.Combine(_directory, "wl-copy"), Path.Combine(_directory, executable));
        var parent = CreateTestProbe();
        var client = new MockWaylandInputMethodClient { CommitResult = WaylandCommitResult.PossiblyPartial };
        var settings = TestSettings with
        {
            OutputType = ResultOutputType.WaylandInputMethod,
            WaylandImeFallbackType = fallback
        };
        var actor = parent.ChildActorOf(Props.Create(() => new ResultSaverActor(
            settings, Logger, new MockClipboardService(), client)));

        actor.Tell(new ResultAvailableEvent("already started"));
        parent.ExpectMsg<ResultSavedEvent>();
        File.Exists(ArgumentCountPath).Should().BeFalse();
        client.CommitCallCount.Should().Be(1);
    }

    private void AssertCopied(string text, ResultOutputType outputType)
    {
        var parentProbe = CreateTestProbe();
        var waylandClient = new MockWaylandInputMethodClient { CommitResult = WaylandCommitResult.Committed };
        var settings = TestSettings with
        {
            OutputType = outputType,
            WaylandImeFallbackType = ResultOutputType.WlCopy,
            WaylandImeAlwaysRunFallback = true
        };
        var actor = parentProbe.ChildActorOf(Props.Create(() => new ResultSaverActor(
            settings, Logger, new MockClipboardService(), waylandClient)));

        actor.Tell(new ResultAvailableEvent(text));

        parentProbe.ExpectMsg<ResultSavedEvent>(msg => msg.Text == text);
        File.ReadAllText(InputPath).Should().Be(text);
        File.ReadAllText(ArgumentCountPath).Should().Be("0");
        waylandClient.CommitCallCount.Should().Be(outputType == ResultOutputType.WaylandInputMethod ? 1 : 0);
    }
}
