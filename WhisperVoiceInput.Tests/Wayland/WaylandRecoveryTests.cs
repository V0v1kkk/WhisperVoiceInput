using System.Collections.Concurrent;
using System.Text;
using FluentAssertions;
using NUnit.Framework;
using Serilog;
using WhisperVoiceInput.Abstractions;
using WhisperVoiceInput.Wayland;

namespace WhisperVoiceInput.Tests.Wayland;

[TestFixture]
public class WaylandRecoveryTests
{
    private sealed class Connection : IWaylandImeConnection
    {
        public ConnectResult Registration { get; init; } = ConnectResult.Connected;
        public bool IsActive { get; set; }
        public uint ActivationId { get; set; }
        public Func<bool> Roundtrip { get; set; } = () => true;
        public Func<bool> AfterSend { get; set; } = () => true;
        public ConcurrentQueue<string> Chunks { get; } = new();
        public volatile bool Disposed;

        public ConnectResult TryConnect() => Registration;
        public bool TryRoundtrip() => Roundtrip();

        public bool TryCommitChunk(ReadOnlySpan<byte> chunk)
        {
            Chunks.Enqueue(Encoding.UTF8.GetString(chunk[..^1]));
            return AfterSend();
        }

        public void Dispose() => Disposed = true;
    }

    private static Connection Active() => new() { IsActive = true, ActivationId = 1 };
    private static Connection Rejected() => new() { Registration = ConnectResult.TransientFailure };

    private static WaylandInputMethodClient Start(params Connection[] connections)
    {
        var queue = new Queue<Connection>(connections);
        var client = new WaylandInputMethodClient(Log.Logger,
            () => queue.Count > 0 ? queue.Dequeue() : new Connection { Registration = ConnectResult.PermanentFailure });
        client.Start();
        WaitUntil(() => client.IsAvailable);
        return client;
    }

    private static void WaitUntil(Func<bool> condition) =>
        SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(5)).Should().BeTrue();

    private static Task<WaylandCommitResult> Send(WaylandInputMethodClient client, string text = "test") =>
        client.CommitTextAsync(text).WaitAsync(TimeSpan.FromSeconds(3));

    [Test]
    public async Task Should_Skip_Ordinary_Unfocused_Field_Without_Reconnecting()
    {
        var connection = new Connection();
        using var client = Start(connection);
        (await Send(client)).Should().Be(WaylandCommitResult.NotSent);
        connection.Disposed.Should().BeFalse();
        connection.Chunks.Should().BeEmpty();
    }

    [Test]
    public async Task Should_Recover_After_Loss_And_Wait_For_Delayed_Activation_Before_First_Chunk()
    {
        var lost = new Connection { Roundtrip = () => false };
        var silent = new Connection();
        var recovered = new Connection();
        var dispatches = 0;
        recovered.Roundtrip = () =>
        {
            if (++dispatches == 2)
            {
                recovered.IsActive = true;
                recovered.ActivationId++;
            }
            return true;
        };

        using var client = Start(lost, silent, recovered);
        var text = new string('я', 4998);
        (await Send(client, text)).Should().Be(WaylandCommitResult.Committed);
        lost.Disposed.Should().BeTrue();
        silent.Disposed.Should().BeTrue();
        silent.Chunks.Should().BeEmpty();
        recovered.Chunks.Should().HaveCount(3);
        string.Concat(recovered.Chunks).Should().Be(text);
    }

    [Test]
    public async Task Should_Attempt_Recovery_Once_Then_Respect_Cooldown_When_No_Activation_Arrives()
    {
        var silent = new Connection();
        var retry = new Connection();
        using var client = Start(Rejected(), silent, retry, Active());
        (await Send(client)).Should().Be(WaylandCommitResult.NotSent);
        silent.Disposed.Should().BeTrue();
        (await Send(client)).Should().Be(WaylandCommitResult.NotSent);
        retry.Disposed.Should().BeFalse();
        retry.Chunks.Should().BeEmpty();
    }

    [Test]
    public async Task Should_Not_Recover_After_A_Field_Was_Already_Activated_And_Left()
    {
        var inactive = new Connection { ActivationId = 1 };
        using var client = Start(Rejected(), inactive, Active());
        (await Send(client)).Should().Be(WaylandCommitResult.NotSent);
        inactive.Disposed.Should().BeFalse();
    }

    [Test]
    public async Task Should_Not_Replay_A_Chunk_After_Disconnect()
    {
        var first = Active();
        first.AfterSend = () => false;
        var second = Active();
        using var client = Start(first, second);
        (await Send(client, new string('x', 5000))).Should().Be(WaylandCommitResult.PossiblyPartial);
        WaitUntil(() => client.IsActive);
        (await Send(client, "next")).Should().Be(WaylandCommitResult.Committed);
        first.Chunks.Should().HaveCount(1);
        second.Chunks.Should().Equal("next");
    }

    [Test]
    public async Task Should_Stop_At_The_First_Chunk_When_Focus_Changes()
    {
        var first = Active();
        first.AfterSend = () => { first.ActivationId++; return true; };
        using var client = Start(first);
        (await Send(client, new string('x', 5000))).Should().Be(WaylandCommitResult.PossiblyPartial);
        first.Chunks.Should().HaveCount(1);
        first.Disposed.Should().BeFalse();
    }

    [Test]
    public async Task Should_Restart_Manually_And_Use_Only_The_New_Connection()
    {
        var first = new Connection();
        var second = Active();
        using var client = Start(first, second);
        client.Restart();
        WaitUntil(() => first.Disposed && client.IsActive);
        (await Send(client)).Should().Be(WaylandCommitResult.Committed);
        first.Chunks.Should().BeEmpty();
        second.Chunks.Should().Equal("test");
    }

    [Test]
    public async Task Should_Cancel_Recovery_On_Stop_And_Complete_The_Request()
    {
        var silent = new Connection();
        var retry = new Connection();
        using var client = Start(Rejected(), silent, retry);
        var pending = Send(client);
        WaitUntil(() => silent.Disposed);
        client.Stop();
        (await pending).Should().Be(WaylandCommitResult.NotSent);
        client.IsAvailable.Should().BeFalse();
        retry.Chunks.Should().BeEmpty();
    }
}
