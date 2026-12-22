using System;
using System.Threading.Tasks;

namespace WhisperVoiceInput.Abstractions;

public enum WaylandCommitResult { NotSent, Committed, PossiblyPartial }

public interface IWaylandInputMethodClient : IDisposable
{
    /// <summary>
    /// Whether the Wayland IME connection is currently established and the protocol is supported.
    /// </summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Whether a text field currently has focus (compositor sent 'activate').
    /// </summary>
    bool IsActive { get; }

    /// <summary>
    /// Connect to Wayland display and register as an IME client.
    /// Safe to call multiple times; does nothing if already started.
    /// If the environment is not suitable (no Wayland, no protocol support), logs and stays stopped.
    /// </summary>
    void Start();

    /// <summary>
    /// Disconnect and release all native resources.
    /// Safe to call multiple times. After Stop(), Start() can be called again.
    /// </summary>
    void Stop();

    /// <summary>Recreate the connection on the IME thread without restarting the pipeline.</summary>
    void Restart();

    /// <summary>
    /// Attempt to commit text via the Wayland IME protocol.
    /// Only NotSent guarantees that no part of the text was sent.
    /// </summary>
    Task<WaylandCommitResult> CommitTextAsync(string text);
}
