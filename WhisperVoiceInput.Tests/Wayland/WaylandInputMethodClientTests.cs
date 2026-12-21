using System.Text;
using FluentAssertions;
using NUnit.Framework;
using WhisperVoiceInput.Wayland;

namespace WhisperVoiceInput.Tests.Wayland;

[TestFixture]
public class WaylandInputMethodClientTests
{
    [TestCase(0, "", 0)]
    [TestCase(4000, "", 4000)]
    [TestCase(4000, "x", 4000, 1)]
    [TestCase(3999, "я", 3999, 2)]
    [TestCase(3998, "界", 3998, 3)]
    [TestCase(3997, "🎙", 3997, 4)]
    [TestCase(3996, "🎙", 4000)]
    public void Should_Keep_Unicode_Scalars_Intact_At_Byte_Limit(int prefixLength, string suffix,
        params int[] expectedSizes)
    {
        var text = new string('a', prefixLength) + suffix;
        var chunks = CommitAndDecode(text);

        chunks.Select(s => Encoding.UTF8.GetByteCount(s)).Should().Equal(expectedSizes);
        string.Concat(chunks).Should().Be(text);
    }

    [Test]
    public void Should_Preserve_Long_Russian_Dictation_In_Order()
    {
        var text = string.Concat(Enumerable.Range(1, 500).Select(i => $"Строка {i}. Привет, мир! 🎙\n"));
        var chunks = CommitAndDecode(text);

        chunks.Count.Should().BeGreaterThan(2);
        string.Concat(chunks).Should().Be(text);
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public void Should_Stop_And_Report_Failure_If_Any_Commit_Fails(int failAt)
    {
        var attempts = 0;
        var success = WaylandInputMethodClient.TryCommitChunks(new string('я', 5000), _ => ++attempts != failAt);

        success.Should().BeFalse();
        attempts.Should().Be(failAt);
    }

    private static List<string> CommitAndDecode(string text)
    {
        var chunks = new List<string>();
        var strictUtf8 = new UTF8Encoding(false, true);
        var success = WaylandInputMethodClient.TryCommitChunks(text, chunk =>
        {
            chunk.Length.Should().BeInRange(1, 4001);
            chunk[^1].Should().Be(0);
            chunks.Add(strictUtf8.GetString(chunk[..^1]));
            return true;
        });

        success.Should().BeTrue();
        return chunks;
    }
}
