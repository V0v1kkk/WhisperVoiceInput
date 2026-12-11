using System.Text.Json;
using FluentAssertions;
using NUnit.Framework;
using Serilog;
using Serilog.Core;
using WhisperVoiceInput.Models;
using WhisperVoiceInput.Services;

namespace WhisperVoiceInput.Tests.Services;

[TestFixture]
public class SettingsServicePresetsTests
{
    private string _tempDir = null!;
    private string _settingsPath = null!;
    private Logger _logger = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "wvi_preset_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _settingsPath = Path.Combine(_tempDir, "settings.json");
        _logger = new LoggerConfiguration()
            .MinimumLevel.Fatal()
            .CreateLogger();
    }

    [TearDown]
    public void TearDown()
    {
        _logger?.Dispose();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Test]
    public async Task Should_Create_Default_Presets_On_Fresh_Install_When_Settings_File_Missing()
    {
        using var service = new SettingsService(_logger, _settingsPath);
        await service.FlushSaveAsync();

        service.ConnectionPresets.Should().ContainSingle();
        var conn = service.ConnectionPresets[0];
        conn.Name.Should().Be("Default");
        conn.Id.Should().NotBeNullOrWhiteSpace();
        service.ActiveConnectionPresetId.Should().Be(conn.Id);
        service.ServerAddress.Should().Be(conn.ServerAddress);
        service.ApiKey.Should().Be(conn.ApiKey);
        service.Model.Should().Be(conn.Model);
        service.Language.Should().Be(conn.Language);
        service.Prompt.Should().Be(conn.Prompt);
        service.UseJsonTranscriptionResponse.Should().Be(conn.UseJsonTranscriptionResponse);

        service.PostProcessingPresets.Should().ContainSingle();
        var pp = service.PostProcessingPresets[0];
        pp.Name.Should().Be("Default");
        pp.Id.Should().NotBeNullOrWhiteSpace();
        service.ActivePostProcessingPresetId.Should().Be(pp.Id);
        service.PostProcessingApiUrl.Should().Be(pp.PostProcessingApiUrl);
        service.PostProcessingModelName.Should().Be(pp.PostProcessingModelName);
        service.PostProcessingApiKey.Should().Be(pp.PostProcessingApiKey);
        service.PostProcessingPrompt.Should().Be(pp.PostProcessingPrompt);
        service.DatasetSavingEnabled.Should().Be(pp.DatasetSavingEnabled);
        service.DatasetFilePath.Should().Be(pp.DatasetFilePath);

        File.Exists(_settingsPath).Should().BeTrue();
    }

    [Test]
    public async Task Should_Migrate_Legacy_Flat_Settings_Json_Create_PrePresets_Backup_And_Persist_Idempotently()
    {
        var datasetPath = Path.Combine(_tempDir, "legacy_dataset.txt");
        var legacyJson = JsonSerializer.Serialize(new
        {
            ServerAddress = "https://api.groq.com/openai",
            ApiKey = "gsk-legacy-123",
            Model = "whisper-large-v3",
            Language = "de",
            Prompt = "Technical terms",
            UseJsonTranscriptionResponse = true,
            PostProcessingEnabled = true,
            PostProcessingApiUrl = "https://openrouter.ai/api/v1/chat/completions",
            PostProcessingModelName = "openai/gpt-4o-mini",
            PostProcessingApiKey = "sk-or-legacy-456",
            PostProcessingPrompt = "Fix German punctuation.",
            DatasetSavingEnabled = true,
            DatasetFilePath = datasetPath
        }, new JsonSerializerOptions { WriteIndented = true });

        await File.WriteAllTextAsync(_settingsPath, legacyJson);

        string firstConnId;
        string firstPpId;
        using (var service = new SettingsService(_logger, _settingsPath))
        {
            await service.FlushSaveAsync();

            var backupPath = $"{_settingsPath}.pre-presets.bak";
            File.Exists(backupPath).Should().BeTrue();
            File.ReadAllText(backupPath).Should().Be(legacyJson);

            service.ConnectionPresets.Should().ContainSingle();
            var conn = service.ConnectionPresets[0];
            conn.Name.Should().Be("Default");
            conn.ServerAddress.Should().Be("https://api.groq.com/openai");
            conn.ApiKey.Should().Be("gsk-legacy-123");
            conn.Model.Should().Be("whisper-large-v3");
            conn.Language.Should().Be("de");
            conn.Prompt.Should().Be("Technical terms");
            conn.UseJsonTranscriptionResponse.Should().BeTrue();
            firstConnId = conn.Id;

            service.PostProcessingEnabled.Should().BeTrue();
            service.PostProcessingPresets.Should().ContainSingle();
            var pp = service.PostProcessingPresets[0];
            pp.Name.Should().Be("Default");
            pp.PostProcessingApiUrl.Should().Be("https://openrouter.ai/api/v1/chat/completions");
            pp.PostProcessingModelName.Should().Be("openai/gpt-4o-mini");
            pp.PostProcessingApiKey.Should().Be("sk-or-legacy-456");
            pp.PostProcessingPrompt.Should().Be("Fix German punctuation.");
            pp.DatasetSavingEnabled.Should().BeTrue();
            pp.DatasetFilePath.Should().Be(datasetPath);
            firstPpId = pp.Id;
        }

        // Reopen on the migrated file: IDs must remain identical and .pre-presets.bak must not be overwritten
        var backupFile = $"{_settingsPath}.pre-presets.bak";
        var sentinelBackupWriteTime = File.GetLastWriteTimeUtc(backupFile);

        using (var secondService = new SettingsService(_logger, _settingsPath))
        {
            await secondService.FlushSaveAsync();

            secondService.ActiveConnectionPresetId.Should().Be(firstConnId);
            secondService.ConnectionPresets.Should().ContainSingle().Which.Id.Should().Be(firstConnId);
            secondService.ActivePostProcessingPresetId.Should().Be(firstPpId);
            secondService.PostProcessingPresets.Should().ContainSingle().Which.Id.Should().Be(firstPpId);

            File.ReadAllText(backupFile).Should().Be(legacyJson);
            File.GetLastWriteTimeUtc(backupFile).Should().Be(sentinelBackupWriteTime);
        }
    }

    [Test]
    public void Should_Backup_Corrupt_Json_To_Bak_And_Fallback_To_Default_Presets()
    {
        const string corruptContent = "{ \"ServerAddress\": \"http://localhost\", broken json !!!";
        File.WriteAllText(_settingsPath, corruptContent);

        using var service = new SettingsService(_logger, _settingsPath);

        var backupPath = $"{_settingsPath}.bak";
        File.Exists(backupPath).Should().BeTrue();
        File.ReadAllText(backupPath).Should().Be(corruptContent);

        service.ConnectionPresets.Should().ContainSingle();
        service.ConnectionPresets[0].Name.Should().Be("Default");
        service.ActiveConnectionPresetId.Should().Be(service.ConnectionPresets[0].Id);

        service.PostProcessingPresets.Should().ContainSingle();
        service.PostProcessingPresets[0].Name.Should().Be("Default");
        service.ActivePostProcessingPresetId.Should().Be(service.PostProcessingPresets[0].Id);
    }

    [Test]
    public void Should_Harden_Deserialization_Against_Null_Arrays_Null_Items_Null_Strings_And_Duplicate_Ids()
    {
        const string messyJson = """
            {
              "ServerAddress": null,
              "ApiKey": null,
              "Model": null,
              "Language": null,
              "Prompt": null,
              "ConnectionPresets": null,
              "ActiveConnectionPresetId": "non-existent",
              "PostProcessingPresets": [
                null,
                {
                  "Id": "",
                  "Name": "  Multi\nLine\tName  ",
                  "PostProcessingApiUrl": null,
                  "PostProcessingModelName": null,
                  "PostProcessingApiKey": null,
                  "PostProcessingPrompt": null,
                  "DatasetSavingEnabled": true,
                  "DatasetFilePath": null
                },
                {
                  "Id": "dup-id",
                  "Name": "Duplicate"
                },
                {
                  "Id": "dup-id",
                  "Name": "duplicate"
                }
              ],
              "ActivePostProcessingPresetId": "non-existent"
            }
            """;
        File.WriteAllText(_settingsPath, messyJson);

        using var service = new SettingsService(_logger, _settingsPath);

        service.ConnectionPresets.Should().ContainSingle();
        service.ConnectionPresets[0].Name.Should().Be("Default");
        service.ActiveConnectionPresetId.Should().Be(service.ConnectionPresets[0].Id);
        service.ServerAddress.Should().Be(string.Empty);
        service.ApiKey.Should().Be(string.Empty);
        service.Model.Should().Be(string.Empty);
        service.Language.Should().Be(string.Empty);
        service.Prompt.Should().Be(string.Empty);

        service.PostProcessingPresets.Should().HaveCount(3);
        var first = service.PostProcessingPresets[0];
        first.Id.Should().NotBeNullOrWhiteSpace();
        first.Name.Should().Be("Multi Line Name");
        first.PostProcessingApiUrl.Should().Be(string.Empty);
        first.PostProcessingModelName.Should().Be(string.Empty);
        first.PostProcessingApiKey.Should().Be(string.Empty);
        first.PostProcessingPrompt.Should().Be(string.Empty);
        first.DatasetSavingEnabled.Should().BeTrue();
        first.DatasetFilePath.Should().Be(string.Empty);

        var second = service.PostProcessingPresets[1];
        var third = service.PostProcessingPresets[2];
        second.Id.Should().Be("dup-id");
        third.Id.Should().NotBe("dup-id").And.NotBeNullOrWhiteSpace();
        second.Name.Should().Be("Duplicate");
        third.Name.Should().Be("duplicate 2");

        service.ActivePostProcessingPresetId.Should().Be(first.Id);
    }

    [Test]
    public void Should_Live_Sync_Flat_Property_Edits_Into_Active_Preset_And_Preserve_Across_Switches()
    {
        using var service = new SettingsService(_logger, _settingsPath);

        // Connection presets
        var defaultConnId = service.ActiveConnectionPresetId;
        service.ServerAddress = "http://conn-a";
        service.ApiKey = "key-a";
        service.Model = "model-a";
        service.Language = "en";
        service.Prompt = "prompt-a";
        service.UseJsonTranscriptionResponse = false;

        var connB = service.CreateConnectionPreset("Conn B");
        service.ActiveConnectionPresetId.Should().Be(connB.Id);
        service.ServerAddress = "https://conn-b";
        service.ApiKey = "key-b";
        service.Model = "model-b";
        service.Language = "fr";
        service.Prompt = "prompt-b";
        service.UseJsonTranscriptionResponse = true;

        // Switching back to Default restores all 6 connection fields
        service.SelectConnectionPreset(defaultConnId).Should().BeTrue();
        service.ServerAddress.Should().Be("http://conn-a");
        service.ApiKey.Should().Be("key-a");
        service.Model.Should().Be("model-a");
        service.Language.Should().Be("en");
        service.Prompt.Should().Be("prompt-a");
        service.UseJsonTranscriptionResponse.Should().BeFalse();

        // Switching back to Conn B restores edited values from active preset storage
        service.SelectConnectionPreset(connB.Id).Should().BeTrue();
        service.ServerAddress.Should().Be("https://conn-b");
        service.ApiKey.Should().Be("key-b");
        service.Model.Should().Be("model-b");
        service.Language.Should().Be("fr");
        service.Prompt.Should().Be("prompt-b");
        service.UseJsonTranscriptionResponse.Should().BeTrue();

        // Selecting already-active or missing preset returns false
        service.SelectConnectionPreset(connB.Id).Should().BeFalse();
        service.SelectConnectionPreset("missing").Should().BeFalse();

        // Post-processing presets + global PostProcessingEnabled
        var defaultPpId = service.ActivePostProcessingPresetId;
        service.PostProcessingEnabled = true;
        service.PostProcessingApiUrl = "http://pp-a";
        service.PostProcessingModelName = "llama-a";
        service.PostProcessingApiKey = "pp-key-a";
        service.PostProcessingPrompt = "pp-prompt-a";
        service.DatasetSavingEnabled = true;
        service.DatasetFilePath = Path.Combine(_tempDir, "a.txt");

        var ppB = service.CreatePostProcessingPreset("PP B");
        service.PostProcessingEnabled.Should().BeTrue();
        service.PostProcessingApiUrl = "https://pp-b";
        service.PostProcessingModelName = "gpt-b";
        service.PostProcessingApiKey = "pp-key-b";
        service.PostProcessingPrompt = "pp-prompt-b";
        service.DatasetSavingEnabled = false;
        service.DatasetFilePath = Path.Combine(_tempDir, "b.txt");

        // Toggle global PostProcessingEnabled off and switch preset: must remain false
        service.PostProcessingEnabled = false;
        service.SelectPostProcessingPreset(defaultPpId).Should().BeTrue();
        service.PostProcessingEnabled.Should().BeFalse();
        service.PostProcessingApiUrl.Should().Be("http://pp-a");
        service.PostProcessingModelName.Should().Be("llama-a");
        service.PostProcessingApiKey.Should().Be("pp-key-a");
        service.PostProcessingPrompt.Should().Be("pp-prompt-a");
        service.DatasetSavingEnabled.Should().BeTrue();
        service.DatasetFilePath.Should().Be(Path.Combine(_tempDir, "a.txt"));

        service.SelectPostProcessingPreset(ppB.Id).Should().BeTrue();
        service.PostProcessingEnabled.Should().BeFalse();
        service.PostProcessingApiUrl.Should().Be("https://pp-b");
        service.PostProcessingModelName.Should().Be("gpt-b");
        service.PostProcessingApiKey.Should().Be("pp-key-b");
        service.PostProcessingPrompt.Should().Be("pp-prompt-b");
        service.DatasetSavingEnabled.Should().BeFalse();
        service.DatasetFilePath.Should().Be(Path.Combine(_tempDir, "b.txt"));
    }

    [Test]
    public void Should_Duplicate_Active_Preset_Immediately_After_Active_With_Incrementing_Copy_Stems()
    {
        using var service = new SettingsService(_logger, _settingsPath);

        var openAiId = service.ActiveConnectionPresetId;
        service.RenameConnectionPreset(openAiId, "OpenAI").Should().BeTrue();
        service.ServerAddress = "https://api.openai.com";
        service.ApiKey = "sk-openai";
        service.Model = "whisper-1";
        service.Language = "en";
        service.Prompt = "Clean";
        service.UseJsonTranscriptionResponse = true;

        var groq = service.CreateConnectionPreset("Groq");

        // Select OpenAI (index 0) and duplicate -> inserted at index 1 as "OpenAI (Copy)"
        service.SelectConnectionPreset(openAiId).Should().BeTrue();
        var copy1 = service.DuplicateActiveConnectionPreset();
        copy1.Name.Should().Be("OpenAI (Copy)");
        copy1.ServerAddress.Should().Be("https://api.openai.com");
        copy1.ApiKey.Should().Be("sk-openai");
        copy1.Model.Should().Be("whisper-1");
        copy1.Language.Should().Be("en");
        copy1.Prompt.Should().Be("Clean");
        copy1.UseJsonTranscriptionResponse.Should().BeTrue();
        service.ConnectionPresets.Select(p => p.Name).Should().Equal("OpenAI", "OpenAI (Copy)", "Groq");
        service.ActiveConnectionPresetId.Should().Be(copy1.Id);

        // Duplicating "OpenAI (Copy)" increments stem to "OpenAI (Copy 2)" immediately after copy1 (index 2)
        var copy2 = service.DuplicateActiveConnectionPreset();
        copy2.Name.Should().Be("OpenAI (Copy 2)");
        service.ConnectionPresets.Select(p => p.Name).Should().Equal("OpenAI", "OpenAI (Copy)", "OpenAI (Copy 2)", "Groq");

        // Selecting "OpenAI" and duplicating again increments to "OpenAI (Copy 3)" immediately after OpenAI (index 1)
        service.SelectConnectionPreset(openAiId).Should().BeTrue();
        var copy3 = service.DuplicateActiveConnectionPreset();
        copy3.Name.Should().Be("OpenAI (Copy 3)");
        service.ConnectionPresets.Select(p => p.Name)
            .Should().Equal("OpenAI", "OpenAI (Copy 3)", "OpenAI (Copy)", "OpenAI (Copy 2)", "Groq");

        // Max 80-char truncation safety when duplicating an 80-char preset
        var longName = new string('X', SettingsService.MaxPresetNameLength);
        var longPreset = service.CreateConnectionPreset(longName);
        longPreset.Name.Length.Should().Be(SettingsService.MaxPresetNameLength);

        var longCopy1 = service.DuplicateActiveConnectionPreset();
        longCopy1.Name.Length.Should().BeLessThanOrEqualTo(SettingsService.MaxPresetNameLength);
        longCopy1.Name.Should().EndWith(" (Copy)");

        var longCopy2 = service.DuplicateActiveConnectionPreset();
        longCopy2.Name.Length.Should().BeLessThanOrEqualTo(SettingsService.MaxPresetNameLength);
        longCopy2.Name.Should().EndWith(" (Copy 2)");

        // Verify PostProcessing duplicate behaves identically
        var ppId = service.ActivePostProcessingPresetId;
        service.RenamePostProcessingPreset(ppId, "Cleanup").Should().BeTrue();
        var ppCopy1 = service.DuplicateActivePostProcessingPreset();
        var ppCopy2 = service.DuplicateActivePostProcessingPreset();
        ppCopy1.Name.Should().Be("Cleanup (Copy)");
        ppCopy2.Name.Should().Be("Cleanup (Copy 2)");
    }

    [Test]
    public void Should_Enforce_Case_Insensitive_Name_Uniqueness_And_Control_Char_Sanitization_On_Rename()
    {
        using var service = new SettingsService(_logger, _settingsPath);

        var workId = service.ActiveConnectionPresetId;
        service.RenameConnectionPreset(workId, "Work").Should().BeTrue();
        var home = service.CreateConnectionPreset("Home");

        // Blank / whitespace / control-only names rejected
        service.RenameConnectionPreset(home.Id, "").Should().BeFalse();
        service.RenameConnectionPreset(home.Id, "   \r\n\t  ").Should().BeFalse();

        // Case-insensitive collision with another preset rejected
        service.RenameConnectionPreset(home.Id, "work").Should().BeFalse();
        service.ConnectionPresets.Single(p => p.Id == home.Id).Name.Should().Be("Home");

        // Control chars and multi-line whitespace sanitized to single spaces & trimmed
        service.RenameConnectionPreset(home.Id, "  My\r\n\tHome\u0007  ").Should().BeTrue();
        service.ConnectionPresets.Single(p => p.Id == home.Id).Name.Should().Be("My Home");

        // Case-only rename of the same preset is allowed
        service.RenameConnectionPreset(workId, "work").Should().BeTrue();
        service.ConnectionPresets.Single(p => p.Id == workId).Name.Should().Be("work");

        // Overlong name is truncated to MaxPresetNameLength (80)
        service.RenameConnectionPreset(workId, new string('A', 100)).Should().BeTrue();
        service.ConnectionPresets.Single(p => p.Id == workId).Name.Length.Should().Be(SettingsService.MaxPresetNameLength);

        // Same rules for PostProcessing
        var pp1 = service.ActivePostProcessingPresetId;
        var pp2 = service.CreatePostProcessingPreset("Second PP");
        service.RenamePostProcessingPreset(pp2.Id, "default").Should().BeFalse();
        service.RenamePostProcessingPreset(pp1, "default").Should().BeTrue();
        service.PostProcessingPresets.Single(p => p.Id == pp1).Name.Should().Be("default");
    }

    [Test]
    public void Should_Prevent_Deleting_Last_Remaining_Preset_And_Select_Adjacent_Preset_When_Active_Deleted()
    {
        using var service = new SettingsService(_logger, _settingsPath);

        var p0Id = service.ActiveConnectionPresetId;
        service.Model = "model-0";
        service.DeleteConnectionPreset(p0Id).Should().BeFalse();
        service.ConnectionPresets.Should().ContainSingle();

        var p1 = service.CreateConnectionPreset("P1");
        service.Model = "model-1";
        var p2 = service.CreateConnectionPreset("P2");
        service.Model = "model-2";

        // Activate middle preset P1 (index 1) and delete it -> selects index 0 (P0)
        service.SelectConnectionPreset(p1.Id).Should().BeTrue();
        service.DeleteConnectionPreset(p1.Id).Should().BeTrue();
        service.ActiveConnectionPresetId.Should().Be(p0Id);
        service.Model.Should().Be("model-0");
        service.ConnectionPresets.Select(p => p.Id).Should().Equal(p0Id, p2.Id);

        // Activate first preset P0 (index 0) and delete it -> selects next item P2 (index 0 after removal)
        service.DeleteConnectionPreset(p0Id).Should().BeTrue();
        service.ActiveConnectionPresetId.Should().Be(p2.Id);
        service.Model.Should().Be("model-2");

        // Last remaining preset cannot be deleted
        service.DeleteConnectionPreset(p2.Id).Should().BeFalse();

        // Post-processing: deleting inactive preset preserves active preset
        var pp0Id = service.ActivePostProcessingPresetId;
        service.DeletePostProcessingPreset(pp0Id).Should().BeFalse();
        var pp1 = service.CreatePostProcessingPreset("PP1");
        service.SelectPostProcessingPreset(pp0Id).Should().BeTrue();
        service.DeletePostProcessingPreset(pp1.Id).Should().BeTrue();
        service.ActivePostProcessingPresetId.Should().Be(pp0Id);
    }

    [Test]
    public async Task Should_Flush_Unsaved_Changes_On_Dispose()
    {
        string createdId;
        using (var service = new SettingsService(_logger, _settingsPath))
        {
            await service.FlushSaveAsync();

            var created = service.CreateConnectionPreset("QuickExit");
            createdId = created.Id;
            service.Model = "whisper-turbo";
            // Dispose immediately without waiting for the 500ms throttle or calling FlushSaveAsync
        }

        using var reloaded = new SettingsService(_logger, _settingsPath);
        reloaded.ActiveConnectionPresetId.Should().Be(createdId);
        reloaded.Model.Should().Be("whisper-turbo");
        reloaded.ConnectionPresets.Should().Contain(p => p.Id == createdId && p.Name == "QuickExit");
    }

    [Test]
    public async Task Should_Preserve_AppSettings_Record_Value_Equality_After_Json_RoundTrip_With_Multiple_Presets()
    {
        using var service = new SettingsService(_logger, _settingsPath);
        service.ServerAddress = "https://one.example";
        service.ApiKey = "secret-1";

        service.CreateConnectionPreset("Two");
        service.ServerAddress = "https://two.example";
        service.ApiKey = "secret-2";
        service.UseJsonTranscriptionResponse = true;

        service.CreatePostProcessingPreset("Strict");
        service.PostProcessingApiUrl = "https://llm.example";
        service.PostProcessingApiKey = "llm-secret";
        service.PostProcessingPrompt = "Fix typos";
        service.DatasetSavingEnabled = true;
        service.DatasetFilePath = Path.Combine(_tempDir, "ds.txt");

        await service.FlushSaveAsync();

        var json = await File.ReadAllTextAsync(_settingsPath);
        var restored = JsonSerializer.Deserialize<AppSettings>(json);

        restored.Should().NotBeNull();
        restored.Should().Be(service.CurrentSettings);
        (restored == service.CurrentSettings).Should().BeTrue();
    }
}
