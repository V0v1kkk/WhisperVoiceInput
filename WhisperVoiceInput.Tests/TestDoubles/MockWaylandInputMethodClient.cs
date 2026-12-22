using System.Threading.Tasks;
using WhisperVoiceInput.Abstractions;

namespace WhisperVoiceInput.Tests.TestDoubles;

public class MockWaylandInputMethodClient : IWaylandInputMethodClient
{
    public bool IsAvailable { get; set; }
    public bool IsActive { get; set; }
    public WaylandCommitResult CommitResult { get; set; }
    public string? LastCommittedText { get; private set; }
    public int CommitCallCount { get; private set; }

    public void Start() { }
    public void Stop() { }

    public void Restart() { }

    public Task<WaylandCommitResult> CommitTextAsync(string text)
    {
        LastCommittedText = text;
        CommitCallCount++;
        return Task.FromResult(CommitResult);
    }

    public void Dispose() { }
}
