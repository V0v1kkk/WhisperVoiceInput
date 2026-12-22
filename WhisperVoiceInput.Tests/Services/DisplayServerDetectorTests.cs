using FluentAssertions;
using NUnit.Framework;
using WhisperVoiceInput.Services;

namespace WhisperVoiceInput.Tests.Services;

[TestFixture]
public class DisplayServerDetectorTests
{
    [TestCase("wayland", "wayland-1", true)]
    [TestCase(null, "wayland-0", true)]
    [TestCase("x11", "wayland-1", false)]
    [TestCase("x11", null, false)]
    [TestCase(null, null, false)]
    public void Should_Detect_Wayland_Session(string? session, string? display, bool expected)
    {
        DisplayServerDetector.IsWayland(session, display).Should().Be(expected);
    }
}
