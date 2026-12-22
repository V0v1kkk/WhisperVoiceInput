using System;

namespace WhisperVoiceInput.Services;

public static class DisplayServerDetector
{
	public static bool IsWayland()
	{
		return IsWayland(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"),
			Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
	}

	internal static bool IsWayland(string? sessionType, string? waylandDisplay) =>
		!string.Equals(sessionType, "x11", StringComparison.OrdinalIgnoreCase) &&
		(string.Equals(sessionType, "wayland", StringComparison.OrdinalIgnoreCase) ||
		 !string.IsNullOrWhiteSpace(waylandDisplay));

	public static bool IsX11()
	{
		var sessionType = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE");
		if (!string.IsNullOrEmpty(sessionType) && sessionType.Equals("x11", StringComparison.OrdinalIgnoreCase))
			return true;

		var display = Environment.GetEnvironmentVariable("DISPLAY");
		return !string.IsNullOrEmpty(display) && sessionType == null;
	}
}

