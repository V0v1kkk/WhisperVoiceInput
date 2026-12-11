using System.Collections.Concurrent;
using System.Text.Json;
using Akka.Actor;
using Error = Akka.Event.Error;
using FluentAssertions;
using NUnit.Framework;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using WhisperVoiceInput.Actors;
using WhisperVoiceInput.Messages;
using WhisperVoiceInput.Models;
using WhisperVoiceInput.Services;
using WhisperVoiceInput.Tests.TestBase;

namespace WhisperVoiceInput.Tests.Actors;

[TestFixture]
public class SettingsLoggingTests : AkkaTestBase
{
    private const string TranscriptionKey = "transcription-secret-for-logging-test";
    private const string PostProcessingKey = "postprocessing-secret-for-logging-test";
    private const string PrivatePrompt = "private-prompt-for-logging-test";

    [Test]
    public void Should_Redact_Settings_In_Record_And_Message_Representations()
    {
        var settings = CreateSettings();

        AssertRedacted(settings.ToString());
        AssertRedacted(new UpdateSettingsCommand(settings).ToString());
        AssertRedacted(new StateData(settings).ToString());
        AssertRedacted(new DerivedSettings
        {
            ApiKey = TranscriptionKey,
            PostProcessingApiKey = PostProcessingKey
        }.ToString());
        settings.ToString().Should().Contain(settings.Model).And.Contain(settings.PostProcessingModelName);
    }

    [Test]
    public void Should_Redact_Structured_Settings_And_Nested_Properties()
    {
        var settings = CreateSettings();
        var sink = new CollectingSink();
        using var logger = new LoggerConfiguration()
            .RedactSettings()
            .WriteTo.Sink(sink)
            .CreateLogger();

        logger.Information("Settings {Settings}", settings);
        logger.Information("Structured settings {@Settings}", settings);
        logger.Information("Settings update {@Command}", new UpdateSettingsCommand(settings));
        logger.ForContext("FrozenSettings", settings, destructureObjects: true)
            .Information("Session settings");

        sink.Events.Should().HaveCount(4);
        foreach (var logEvent in sink.Events)
        {
            AssertRedacted(logEvent.RenderMessage() + string.Join(" ", logEvent.Properties.Values));
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Should_Redact_Settings_In_Actual_Actor_Initialization_Exceptions(bool postProcessing)
    {
        var settings = CreateSettings() with
        {
            ServerAddress = "https://invalid.example\0",
            PostProcessingApiUrl = "https://invalid.example\0/v1"
        };
        var sink = new CollectingSink();
        using var logger = new LoggerConfiguration()
            .RedactSettings()
            .WriteTo.Sink(sink)
            .CreateLogger();
        var errors = CreateTestProbe();
        Sys.EventStream.Subscribe(errors.Ref, typeof(Error));
        var props = postProcessing
            ? Props.Create(() => new PostProcessorActor(settings, logger))
            : Props.Create(() => new TranscribingActor(settings, logger));

        var actor = Sys.ActorOf(props);
        Watch(actor);
        ExpectTerminated(actor, TimeSpan.FromSeconds(5));
        var error = errors.FishForMessage<Error>(
            e => e.Cause?.ToString().Contains(nameof(UriFormatException)) == true,
            TimeSpan.FromSeconds(5));

        AssertRedacted(error.Cause.ToString());
        error.Cause.ToString().Should().Contain(nameof(UriFormatException));
        logger.Error(error.Cause, "Actor initialization failed for {@Settings}", settings);
        foreach (var logEvent in sink.Events)
        {
            var output = logEvent.RenderMessage() + logEvent.Exception + string.Join(" ", logEvent.Properties.Values);
            output.Should().NotContain(TranscriptionKey).And.NotContain(PostProcessingKey).And.NotContain(PrivatePrompt);
        }
    }

    [Test]
    public void Should_Keep_Actual_Keys_In_Settings_And_Json_Persistence()
    {
        var settings = CreateSettings();

        var restored = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings));

        settings.ApiKey.Should().Be(TranscriptionKey);
        settings.PostProcessingApiKey.Should().Be(PostProcessingKey);
        restored.Should().Be(settings);
        restored!.ApiKey.Should().Be(TranscriptionKey);
        restored.PostProcessingApiKey.Should().Be(PostProcessingKey);
    }

    [Test]
    public void Should_Redact_Secrets_And_Prompts_Inside_Connection_And_PostProcessing_Presets()
    {
        const string connKey1 = "conn-secret-key-1";
        const string connKey2 = "conn-secret-key-2";
        const string connPrompt1 = "conn-private-prompt-1";
        const string connPrompt2 = "conn-private-prompt-2";
        const string ppKey1 = "pp-secret-key-1";
        const string ppKey2 = "pp-secret-key-2";
        const string ppPrompt1 = "pp-private-prompt-1";
        const string ppPrompt2 = "pp-private-prompt-2";

        var conn1 = new ConnectionPreset
        {
            Id = "conn-1",
            Name = "Conn One",
            ServerAddress = "https://one.example",
            ApiKey = connKey1,
            Model = "whisper-1",
            Language = "en",
            Prompt = connPrompt1,
            UseJsonTranscriptionResponse = true
        };
        var conn2 = new ConnectionPreset
        {
            Id = "conn-2",
            Name = "Conn Two",
            ServerAddress = "https://two.example",
            ApiKey = connKey2,
            Model = "whisper-large-v3",
            Language = "fr",
            Prompt = connPrompt2,
            UseJsonTranscriptionResponse = false
        };
        var pp1 = new PostProcessingPreset
        {
            Id = "pp-1",
            Name = "PP One",
            PostProcessingApiUrl = "https://llm1.example",
            PostProcessingModelName = "gpt-4o",
            PostProcessingApiKey = ppKey1,
            PostProcessingPrompt = ppPrompt1,
            DatasetSavingEnabled = true,
            DatasetFilePath = "/tmp/ds1.txt"
        };
        var pp2 = new PostProcessingPreset
        {
            Id = "pp-2",
            Name = "PP Two",
            PostProcessingApiUrl = "https://llm2.example",
            PostProcessingModelName = "llama3.2",
            PostProcessingApiKey = ppKey2,
            PostProcessingPrompt = ppPrompt2,
            DatasetSavingEnabled = false,
            DatasetFilePath = string.Empty
        };

        var settings = CreateSettings() with
        {
            ApiKey = connKey1,
            Prompt = connPrompt1,
            PostProcessingApiKey = ppKey1,
            PostProcessingPrompt = ppPrompt1,
            ConnectionPresets = new EquatableList<ConnectionPreset>(new[] { conn1, conn2 }),
            ActiveConnectionPresetId = conn1.Id,
            PostProcessingPresets = new EquatableList<PostProcessingPreset>(new[] { pp1, pp2 }),
            ActivePostProcessingPresetId = pp1.Id
        };

        string[] secretsAndPrompts =
        {
            TranscriptionKey, PostProcessingKey, PrivatePrompt,
            connKey1, connKey2, connPrompt1, connPrompt2,
            ppKey1, ppKey2, ppPrompt1, ppPrompt2
        };

        void AssertNoLeak(string output)
        {
            foreach (var secret in secretsAndPrompts)
            {
                output.Should().NotContain(secret);
            }
        }

        AssertNoLeak(settings.ToString());
        conn1.ToString().Should().Contain("ApiKey = [REDACTED]");
        AssertNoLeak(conn1.ToString());
        conn2.ToString().Should().Contain("ApiKey = [REDACTED]");
        AssertNoLeak(conn2.ToString());
        pp1.ToString().Should().Contain("PostProcessingApiKey = [REDACTED]");
        AssertNoLeak(pp1.ToString());
        pp2.ToString().Should().Contain("PostProcessingApiKey = [REDACTED]");
        AssertNoLeak(pp2.ToString());

        var sink = new CollectingSink();
        using var logger = new LoggerConfiguration()
            .RedactSettings()
            .WriteTo.Sink(sink)
            .CreateLogger();

        logger.Information("Settings {@Settings}", settings);
        logger.Information("Conn preset {@Preset}", conn2);
        logger.Information("PP preset {@Preset}", pp2);
        logger.Information("Conn presets {@Presets}", settings.ConnectionPresets);
        logger.Information("PP presets {@Presets}", settings.PostProcessingPresets);

        sink.Events.Should().HaveCount(5);
        foreach (var logEvent in sink.Events)
        {
            var rendered = logEvent.RenderMessage() + " " + string.Join(" ", logEvent.Properties.Values);
            AssertNoLeak(rendered);
        }

        var restored = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings));
        restored.Should().Be(settings);
        restored!.ConnectionPresets[0].ApiKey.Should().Be(connKey1);
        restored.ConnectionPresets[1].Prompt.Should().Be(connPrompt2);
        restored.PostProcessingPresets[0].PostProcessingApiKey.Should().Be(ppKey1);
        restored.PostProcessingPresets[1].PostProcessingPrompt.Should().Be(ppPrompt2);
    }

    private AppSettings CreateSettings() => TestSettings with
    {
        ApiKey = TranscriptionKey,
        PostProcessingApiKey = PostProcessingKey,
        Prompt = PrivatePrompt,
        PostProcessingPrompt = PrivatePrompt,
        CompletionHookCommand = PrivatePrompt,
        PostProcessingEnabled = true
    };

    private static void AssertRedacted(string text)
    {
        text.Should().NotContain(TranscriptionKey).And.NotContain(PostProcessingKey).And.NotContain(PrivatePrompt);
        text.Should().Contain("ApiKey = [REDACTED]").And.Contain("PostProcessingApiKey = [REDACTED]");
    }

    private sealed record DerivedSettings : AppSettings;

    private sealed class CollectingSink : ILogEventSink
    {
        private readonly ConcurrentQueue<LogEvent> _events = new();
        public LogEvent[] Events => _events.ToArray();
        public void Emit(LogEvent logEvent) => _events.Enqueue(logEvent);
    }
}
