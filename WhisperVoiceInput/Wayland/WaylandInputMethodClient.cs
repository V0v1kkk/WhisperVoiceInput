using System;
using System.Diagnostics;
using System.Text.Unicode;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using WhisperVoiceInput.Abstractions;

namespace WhisperVoiceInput.Wayland;

public sealed class WaylandInputMethodClient : IWaylandInputMethodClient
{
    private enum State { Disconnected, Connecting, Connected, Active, Recovering }

    private sealed record CommitRequest(string Text)
    {
        public TaskCompletionSource<WaylandCommitResult> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly ILogger _logger;
    private readonly Func<IWaylandImeConnection> _createConnection;
    private readonly object _lock = new();
    private Thread? _thread;
    private CommitRequest? _pending;
    private bool _disposed;
    private volatile bool _stopping;
    private volatile bool _restartRequested;
    private volatile State _state;

    // Only the IME thread accesses the native connection and recovery history.
    private IWaylandImeConnection? _connection;
    private bool _awaitingActivationAfterLoss;
    private long? _lastRecovery;
    private const int ActivationTimeoutMs = 400;
    private const int RecoveryCooldownMs = 30000;

    public bool IsAvailable => _state is State.Connected or State.Active;
    public bool IsActive => _state == State.Active;

    public WaylandInputMethodClient(ILogger logger)
        : this(logger, () => new WaylandImeConnection(logger.ForContext<WaylandImeConnection>())) { }

    internal WaylandInputMethodClient(ILogger logger, Func<IWaylandImeConnection> createConnection)
    {
        _logger = logger.ForContext<WaylandInputMethodClient>();
        _createConnection = createConnection;
    }

    public void Start()
    {
        lock (_lock)
        {
            if (_disposed || _thread != null) return;
            _logger.Information("Starting Wayland IME client");
            _stopping = false;
            _restartRequested = false;
            _awaitingActivationAfterLoss = false;
            _lastRecovery = null;
            _thread = new Thread(EventLoop) { Name = "WaylandIME", IsBackground = true };
            _thread.Start();
        }
    }

    public void Restart()
    {
        lock (_lock)
        {
            if (_disposed) return;
            if (_thread == null)
            {
                Start();
                return;
            }

            _restartRequested = true;
            Monitor.Pulse(_lock);
        }
    }

    public void Stop()
    {
        Thread? thread;
        lock (_lock)
        {
            thread = _thread;
            if (thread == null) return;
            _logger.Information("Stopping Wayland IME client");
            _stopping = true;
            Monitor.Pulse(_lock);
        }
        if (!thread.Join(TimeSpan.FromSeconds(3)))
            _logger.Warning("Wayland IME thread is still stopping");
    }

    public Task<WaylandCommitResult> CommitTextAsync(string text)
    {
        lock (_lock)
        {
            if (!IsAvailable || _stopping || _restartRequested)
            {
                _logger.Information("Wayland IME commit skipped, state {State}", _state);
                return Task.FromResult(WaylandCommitResult.NotSent);
            }

            _pending?.Completion.TrySetResult(WaylandCommitResult.NotSent);
            _pending = new CommitRequest(text);
            Monitor.Pulse(_lock);
            return _pending.Completion.Task;
        }
    }

    public void Dispose()
    {
        lock (_lock) _disposed = true;
        Stop();
    }

    private void EventLoop()
    {
        var delayMs = 1000;
        try
        {
            while (!_stopping)
            {
                if (_restartRequested)
                {
                    _restartRequested = false;
                    _logger.Information("Manual Wayland IME restart requested");
                    Disconnect();
                    _awaitingActivationAfterLoss = false;
                    delayMs = 1000;
                }

                var result = _connection == null ? Connect(State.Connecting) : ConnectResult.Connected;
                if (result == ConnectResult.PermanentFailure) return;
                if (result == ConnectResult.TransientFailure || !_connection!.TryRoundtrip())
                {
                    _awaitingActivationAfterLoss = true;
                    Disconnect();
                    _logger.Information("Wayland IME reconnect in {DelayMs} ms", delayMs);
                    WaitForWork(delayMs);
                    delayMs = Math.Min(60000, delayMs * 2);
                    continue;
                }

                delayMs = 1000;
                UpdateState();
                CommitRequest? request;
                lock (_lock)
                {
                    request = _pending;
                    _pending = null;
                }
                if (request != null) ProcessCommit(request);
                WaitForWork(100);
            }
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Wayland IME event loop failed unexpectedly");
        }
        finally
        {
            Disconnect();
            lock (_lock) _thread = null;
        }
    }

    private void WaitForWork(int milliseconds)
    {
        lock (_lock)
        {
            if (!_stopping && !_restartRequested && _pending == null)
                Monitor.Wait(_lock, milliseconds);
        }
    }

    private ConnectResult Connect(State state)
    {
        _state = state;
        _connection = _createConnection();
        var result = _connection.TryConnect();
        if (result == ConnectResult.Connected)
            _logger.Information("Wayland IME connected, active field {Active}", _connection.IsActive);
        return result;
    }

    private void Disconnect()
    {
        lock (_lock)
        {
            _state = State.Disconnected;
            _pending?.Completion.TrySetResult(WaylandCommitResult.NotSent);
            _pending = null;
        }
        _connection?.Dispose();
        _connection = null;
    }

    private void UpdateState()
    {
        // Even a field activated and deactivated in a single dispatch proves events are flowing.
        if (_connection!.ActivationId != 0) _awaitingActivationAfterLoss = false;
        _state = _connection.IsActive ? State.Active : State.Connected;
    }

    private bool TryRecover()
    {
        if (!_awaitingActivationAfterLoss || _stopping || _restartRequested) return false;
        if (_lastRecovery is long last && Stopwatch.GetElapsedTime(last).TotalMilliseconds < RecoveryCooldownMs)
        {
            _logger.Information("Wayland IME recovery skipped during cooldown");
            return false;
        }

        var started = Stopwatch.GetTimestamp();
        _lastRecovery = started;
        _logger.Information("Wayland IME recovery started after reconnect without activation");
        Disconnect();
        if (Connect(State.Recovering) != ConnectResult.Connected)
        {
            _logger.Warning("Wayland IME recovery failed during registration");
            Disconnect();
            return false;
        }

        // Only wait for the first activation. Never follow a focus change to a second field.
        while (!_stopping && !_restartRequested && _connection!.ActivationId == 0 &&
               Stopwatch.GetElapsedTime(started).TotalMilliseconds < ActivationTimeoutMs)
        {
            WaitForWork(20);
            if (!_connection.TryRoundtrip())
            {
                Disconnect();
                return false;
            }
        }

        UpdateState();
        var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        if (!IsActive || _connection!.ActivationId != 1 || elapsed > ActivationTimeoutMs)
        {
            _logger.Information("Wayland IME recovery ended without a stable activation after {ElapsedMs:F0} ms", elapsed);
            return false;
        }
        _logger.Information("Wayland IME recovery succeeded after {ElapsedMs:F0} ms", elapsed);
        return true;
    }

    private void ProcessCommit(CommitRequest request)
    {
        var sent = 0;
        var result = WaylandCommitResult.NotSent;
        try
        {
            if (!IsActive && !TryRecover())
            {
                _logger.Information("Wayland IME commit skipped, no confirmed text field, state {State}", _state);
                return;
            }

            var connection = _connection!;
            var activationId = connection.ActivationId;
            var success = TryCommitChunks(request.Text, chunk =>
            {
                if (_stopping || _restartRequested || !connection.IsActive || connection.ActivationId != activationId)
                    return false;

                sent++;
                if (connection.TryCommitChunk(chunk)) return true;
                _awaitingActivationAfterLoss = true;
                Disconnect();
                return false;
            });

            if (success)
            {
                result = WaylandCommitResult.Committed;
                _logger.Information("Text committed via Wayland IME ({Length} chars, {Chunks} chunks)",
                    request.Text.Length, sent);
            }
            if (_connection != null) UpdateState();
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Wayland IME commit failed");
            _awaitingActivationAfterLoss = true;
            Disconnect();
        }
        finally
        {
            if (sent > 0 && result != WaylandCommitResult.Committed)
            {
                result = WaylandCommitResult.PossiblyPartial;
                _logger.Warning("Wayland IME interrupted after sending {Chunks} chunks, insertion may be partial", sent);
            }
            request.Completion.TrySetResult(result);
        }
    }

    internal static bool TryCommitChunks(string text, Func<ReadOnlySpan<byte>, bool> commit)
    {
        // zwp_input_method_v2.commit_string allows 4000 UTF-8 bytes plus the C terminator.
        const int maxBytes = 4000;
        Span<byte> buffer = stackalloc byte[maxBytes + 1];
        var remaining = text.AsSpan();
        do
        {
            // FromUtf16 stops before a Unicode scalar that won't fit in the destination.
            Utf8.FromUtf16(remaining, buffer[..maxBytes], out var charsRead, out var bytesWritten);
            buffer[bytesWritten] = 0;
            if (!commit(buffer[..(bytesWritten + 1)])) return false;
            remaining = remaining[charsRead..];
        } while (!remaining.IsEmpty);

        return true;
    }
}
