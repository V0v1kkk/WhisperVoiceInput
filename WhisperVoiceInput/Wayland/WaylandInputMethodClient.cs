using System;
using System.Runtime.InteropServices;
using System.Text.Unicode;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using WhisperVoiceInput.Abstractions;

namespace WhisperVoiceInput.Wayland;

public sealed class WaylandInputMethodClient : IWaylandInputMethodClient
{
    private readonly ILogger _logger;
    private readonly object _lock = new();

    // State
    private volatile bool _isAvailable;
    private volatile bool _isActive;
    private volatile bool _disposed;
    private volatile bool _shouldReconnect;
    private uint _serial;
    private uint _activationId;

    // Pending commit request
    private string? _pendingText;
    private TaskCompletionSource<bool>? _pendingTcs;

    // Background thread
    private Thread? _eventLoopThread;
    private CancellationTokenSource? _cts;

    // Native resources (only accessed from the event loop thread)
    private WaylandLib? _lib;
    private IntPtr _display;
    private IntPtr _registry;
    private IntPtr _seatProxy;
    private IntPtr _managerProxy;
    private IntPtr _imProxy;

    // Protocol interface definitions (unmanaged memory, allocated once per Start)
    private IntPtr _managerIface;
    private IntPtr _imIface;

    // GCHandles for pinned listener arrays
    private GCHandle _regListenerHandle;
    private GCHandle _imListenerHandle;

    // Delegate instances kept alive to prevent GC collection
    private GlobalCallback? _globalCb;
    private GlobalRemoveCallback? _globalRemoveCb;
    private NoArgsCallback? _activateCb;
    private NoArgsCallback? _deactivateCb;
    private SurroundingTextCallback? _surroundingTextCb;
    private UintCallback? _textChangeCauseCb;
    private TwoUintCallback? _contentTypeCb;
    private NoArgsCallback? _doneCb;
    private NoArgsCallback? _unavailableCb;

    private static readonly TimeSpan InitialReconnectDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxReconnectDelay = TimeSpan.FromSeconds(60);

    private enum ConnectResult { Connected, PermanentFailure, TransientFailure }

    public bool IsAvailable => _isAvailable;
    public bool IsActive => _isActive;

    public WaylandInputMethodClient(ILogger logger)
    {
        _logger = logger.ForContext<WaylandInputMethodClient>();
    }

    public void Start()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                _logger.Warning("Cannot start disposed WaylandInputMethodClient");
                return;
            }

            if (_cts != null)
            {
                _logger.Debug("Wayland IME client already running, ignoring Start()");
                return;
            }

            _logger.Information("Starting Wayland IME client");
            _cts = new CancellationTokenSource();
            var cts = _cts;

            _eventLoopThread = new Thread(() => EventLoop(cts.Token))
            {
                Name = "WaylandIME",
                IsBackground = true
            };
            _eventLoopThread.Start();
        }
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        Thread? thread;

        lock (_lock)
        {
            if (_cts == null)
            {
                _logger.Debug("Wayland IME client not running, ignoring Stop()");
                return;
            }

            _logger.Information("Stopping Wayland IME client");
            cts = _cts;
            thread = _eventLoopThread;
            _cts = null;
            _eventLoopThread = null;
        }

        cts.Cancel();
        thread?.Join(TimeSpan.FromSeconds(3));
        cts.Dispose();

        // Fail any pending request
        FailPending("Client stopped");
    }

    public Task<bool> CommitTextAsync(string text)
    {
        lock (_lock)
        {
            if (!_isAvailable)
            {
                _logger.Warning("Wayland IME not available, cannot commit text");
                return Task.FromResult(false);
            }

            // If there's already a pending request, fail it
            _pendingTcs?.TrySetResult(false);

            _pendingText = text;
            _pendingTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            return _pendingTcs.Task;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }

    private unsafe void EventLoop(CancellationToken ct)
    {
        var reconnectDelay = InitialReconnectDelay;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                _shouldReconnect = false;
                var result = TryConnect();

                if (result == ConnectResult.PermanentFailure)
                    return;

                if (result == ConnectResult.Connected)
                {
                    reconnectDelay = InitialReconnectDelay;
                    _logger.Information("Wayland IME event loop started");
                    RunDispatchLoop(ct);
                }

                _isAvailable = false;
                _isActive = false;
                FailPending("IME disconnected");
                CleanupNativeResources();

                if (ct.IsCancellationRequested) break;

                _logger.Information("Wayland IME: reconnecting in {Delay:F0}s", reconnectDelay.TotalSeconds);

                try { ct.WaitHandle.WaitOne(reconnectDelay); }
                catch (ObjectDisposedException) { break; }

                reconnectDelay = TimeSpan.FromMilliseconds(
                    Math.Min(reconnectDelay.TotalMilliseconds * 2, MaxReconnectDelay.TotalMilliseconds));
            }
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Wayland IME event loop failed unexpectedly");
        }
        finally
        {
            _isAvailable = false;
            _isActive = false;
            CleanupNativeResources();

            CancellationTokenSource? ctsToDispose;
            lock (_lock)
            {
                ctsToDispose = _cts;
                _cts = null;
                _eventLoopThread = null;
            }
            ctsToDispose?.Dispose();

            FailPending("Client stopped");
            _logger.Debug("Wayland IME client thread exiting");
        }
    }

    private void RunDispatchLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && !_shouldReconnect)
        {
            if (!TryRoundtrip()) return;

            TryProcessPendingCommit(ct);
            if (_shouldReconnect) return;

            try { ct.WaitHandle.WaitOne(100); }
            catch (ObjectDisposedException) { return; }
        }
    }

    private bool TryRoundtrip()
    {
        if (_lib!.DisplayRoundtrip(_display) >= 0) return !_shouldReconnect;

        _isAvailable = false;
        _shouldReconnect = true;
        _logger.Error("Wayland display roundtrip error: errno={Errno}", _lib.DisplayGetError(_display));
        return false;
    }

    private unsafe ConnectResult TryConnect()
    {
        // Step 1: Check WAYLAND_DISPLAY
        var waylandDisplay = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
        if (string.IsNullOrEmpty(waylandDisplay))
        {
            _logger.Information("WAYLAND_DISPLAY not set, Wayland IME output unavailable");
            return ConnectResult.PermanentFailure;
        }

        // Step 2: Load libwayland-client
        _lib = WaylandLib.TryLoad();
        if (_lib == null)
        {
            _logger.Information("{LibName} not found, Wayland IME output unavailable", WaylandLib.LibName);
            return ConnectResult.PermanentFailure;
        }

        // Step 3: Connect to Wayland display
        _display = _lib.DisplayConnect(IntPtr.Zero);
        if (_display == IntPtr.Zero)
        {
            _logger.Warning("Failed to connect to Wayland display");
            return ConnectResult.TransientFailure;
        }

        // Step 4: Get registry
        var regArgs = stackalloc WlArgument[1];
        regArgs[0].n = 0;
        _registry = _lib.ProxyMarshalArrayConstructorVersioned(
            _display, 1, regArgs, _lib.WlRegistryInterfacePtr, 1);
        if (_registry == IntPtr.Zero)
        {
            _logger.Warning("Failed to get wl_registry");
            return ConnectResult.TransientFailure;
        }

        // Step 5: Enumerate globals to find required protocols
        uint seatName = 0, managerName = 0;
        bool foundSeat = false, foundManager = false;

        _globalCb = new GlobalCallback((_, _, name, ifacePtr, ver) =>
        {
            var iface = Marshal.PtrToStringUTF8(ifacePtr) ?? "";
            if (iface == "wl_seat" && !foundSeat)
            {
                seatName = name;
                foundSeat = true;
            }
            if (iface == "zwp_input_method_manager_v2" && !foundManager)
            {
                managerName = name;
                foundManager = true;
            }
        });
        _globalRemoveCb = new GlobalRemoveCallback((_, _, _) => { });

        var regListener = new IntPtr[]
        {
            Marshal.GetFunctionPointerForDelegate(_globalCb),
            Marshal.GetFunctionPointerForDelegate(_globalRemoveCb)
        };
        _regListenerHandle = GCHandle.Alloc(regListener, GCHandleType.Pinned);
        _lib.ProxyAddListener(_registry, _regListenerHandle.AddrOfPinnedObject(), IntPtr.Zero);
        _lib.DisplayRoundtrip(_display);

        if (!foundManager)
        {
            _logger.Information("zwp_input_method_manager_v2 not found in compositor globals");
            return ConnectResult.PermanentFailure;
        }
        if (!foundSeat)
        {
            _logger.Information("wl_seat not found in compositor globals");
            return ConnectResult.PermanentFailure;
        }

        // Step 6: Allocate protocol interface definitions
        var managerMethods = WlMem.AllocMessages(
            ("get_input_method", "on"),
            ("destroy", "")
        );
        _managerIface = WlMem.AllocInterface(
            "zwp_input_method_manager_v2", 1,
            managerMethods, 2, IntPtr.Zero, 0);

        var imMethods = WlMem.AllocMessages(
            ("commit_string", "s"),
            ("set_preedit_string", "sii"),
            ("delete_surrounding_text", "uu"),
            ("commit", "u"),
            ("get_input_popup_surface", "no"),
            ("grab_keyboard", "n"),
            ("destroy", "")
        );
        var imEvents = WlMem.AllocMessages(
            ("activate", ""),
            ("deactivate", ""),
            ("surrounding_text", "suu"),
            ("text_change_cause", "u"),
            ("content_type", "uu"),
            ("done", ""),
            ("unavailable", "")
        );
        _imIface = WlMem.AllocInterface(
            "zwp_input_method_v2", 1,
            imMethods, 7, imEvents, 7);

        // Step 7: Bind wl_seat
        var seatNamePtr = WlMem.AllocStr("wl_seat");
        var seatBindArgs = stackalloc WlArgument[4];
        seatBindArgs[0].u = seatName;
        seatBindArgs[1].s = seatNamePtr;
        seatBindArgs[2].u = 7;
        seatBindArgs[3].n = 0;
        _seatProxy = _lib.ProxyMarshalArrayConstructorVersioned(
            _registry, 0, seatBindArgs, _lib.WlSeatInterfacePtr, 7);

        // Step 8: Bind zwp_input_method_manager_v2
        var managerNamePtr = WlMem.AllocStr("zwp_input_method_manager_v2");
        var managerBindArgs = stackalloc WlArgument[4];
        managerBindArgs[0].u = managerName;
        managerBindArgs[1].s = managerNamePtr;
        managerBindArgs[2].u = 1;
        managerBindArgs[3].n = 0;
        _managerProxy = _lib.ProxyMarshalArrayConstructorVersioned(
            _registry, 0, managerBindArgs, _managerIface, 1);

        _lib.DisplayRoundtrip(_display);

        if (_seatProxy == IntPtr.Zero)
        {
            _logger.Warning("Failed to bind wl_seat");
            return ConnectResult.TransientFailure;
        }
        if (_managerProxy == IntPtr.Zero)
        {
            _logger.Warning("Failed to bind zwp_input_method_manager_v2");
            return ConnectResult.TransientFailure;
        }

        // Step 9: Create zwp_input_method_v2
        var imGetArgs = stackalloc WlArgument[2];
        imGetArgs[0].o = _seatProxy;
        imGetArgs[1].n = 0;
        _imProxy = _lib.ProxyMarshalArrayConstructorVersioned(
            _managerProxy, 0, imGetArgs, _imIface, 1);

        if (_imProxy == IntPtr.Zero)
        {
            _logger.Warning("Failed to create zwp_input_method_v2");
            return ConnectResult.TransientFailure;
        }

        // Step 10: Add IME event listeners
        SetupImeListeners();

        _lib.DisplayFlush(_display);
        _isAvailable = true;
        _logger.Information("Wayland IME client connected and ready");
        return ConnectResult.Connected;
    }

    private void SetupImeListeners()
    {
        _activateCb = new NoArgsCallback((_, _) =>
        {
            _activationId++;
            _isActive = true;
            _logger.Debug("Wayland IME: text field activated");
        });
        _deactivateCb = new NoArgsCallback((_, _) =>
        {
            _isActive = false;
            _logger.Debug("Wayland IME: text field deactivated");
        });
        _surroundingTextCb = new SurroundingTextCallback((_, _, _, _, _) => { });
        _textChangeCauseCb = new UintCallback((_, _, _) => { });
        _contentTypeCb = new TwoUintCallback((_, _, _, _) => { });
        _doneCb = new NoArgsCallback((_, _) =>
        {
            _serial++;
            _logger.Debug("Wayland IME: done event, serial={Serial}, isActive={IsActive}", _serial, _isActive);
        });
        _unavailableCb = new NoArgsCallback((_, _) =>
        {
            _isAvailable = false;
            _shouldReconnect = true;
            _logger.Warning("Wayland IME unavailable -- another IME (fcitx/ibus) is likely active, will reconnect");
        });

        // Event order: activate(0), deactivate(1), surrounding_text(2),
        //              text_change_cause(3), content_type(4), done(5), unavailable(6)
        var imListener = new IntPtr[]
        {
            Marshal.GetFunctionPointerForDelegate(_activateCb),
            Marshal.GetFunctionPointerForDelegate(_deactivateCb),
            Marshal.GetFunctionPointerForDelegate(_surroundingTextCb),
            Marshal.GetFunctionPointerForDelegate(_textChangeCauseCb),
            Marshal.GetFunctionPointerForDelegate(_contentTypeCb),
            Marshal.GetFunctionPointerForDelegate(_doneCb),
            Marshal.GetFunctionPointerForDelegate(_unavailableCb),
        };
        _imListenerHandle = GCHandle.Alloc(imListener, GCHandleType.Pinned);
        _lib!.ProxyAddListener(_imProxy, _imListenerHandle.AddrOfPinnedObject(), IntPtr.Zero);
    }

    private void TryProcessPendingCommit(CancellationToken ct)
    {
        string? text;
        TaskCompletionSource<bool>? tcs;

        lock (_lock)
        {
            text = _pendingText;
            tcs = _pendingTcs;
            if (text == null || tcs == null) return;
            _pendingText = null;
            _pendingTcs = null;
        }

        if (!_isActive || !_isAvailable)
        {
            _logger.Debug("Cannot commit: isActive={IsActive}, isAvailable={IsAvailable}", _isActive, _isAvailable);
            tcs.TrySetResult(false);
            return;
        }

        try
        {
            // A roundtrip can dispatch both deactivate and activate before returning.
            var activationId = _activationId;
            var success = TryCommitChunks(text, chunk =>
                !ct.IsCancellationRequested && _isActive && _activationId == activationId && TryCommitChunk(chunk));

            if (success)
                _logger.Information("Text committed via Wayland IME ({Length} chars)", text.Length);
            else
                _logger.Warning("Wayland IME commit interrupted, text may be partially inserted");
            tcs.TrySetResult(success);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to commit text via Wayland IME");
            tcs.TrySetResult(false);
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

    private unsafe bool TryCommitChunk(ReadOnlySpan<byte> chunk)
    {
        fixed (byte* p = chunk)
        {
            var arg = new WlArgument { s = (IntPtr)p };
            _lib!.ProxyMarshalArray(_imProxy, 0, &arg); // commit_string
        }

        var serial = new WlArgument { u = _serial };
        _lib!.ProxyMarshalArray(_imProxy, 3, &serial); // commit

        // Flush and process errors and updated serials before sending more or reporting success.
        return TryRoundtrip();
    }

    private void FailPending(string reason)
    {
        TaskCompletionSource<bool>? tcs;
        lock (_lock)
        {
            tcs = _pendingTcs;
            _pendingTcs = null;
            _pendingText = null;
        }
        if (tcs != null)
        {
            _logger.Debug("Failing pending commit: {Reason}", reason);
            tcs.TrySetResult(false);
        }
    }

    private void CleanupNativeResources()
    {
        try
        {
            // Destroy proxies in reverse creation order
            if (_lib != null)
            {
                if (_imProxy != IntPtr.Zero) { _lib.ProxyDestroy(_imProxy); _imProxy = IntPtr.Zero; }
                if (_managerProxy != IntPtr.Zero) { _lib.ProxyDestroy(_managerProxy); _managerProxy = IntPtr.Zero; }
                if (_seatProxy != IntPtr.Zero) { _lib.ProxyDestroy(_seatProxy); _seatProxy = IntPtr.Zero; }
                if (_registry != IntPtr.Zero) { _lib.ProxyDestroy(_registry); _registry = IntPtr.Zero; }
                if (_display != IntPtr.Zero) { _lib.DisplayDisconnect(_display); _display = IntPtr.Zero; }
            }

            if (_managerIface != IntPtr.Zero) { Marshal.FreeHGlobal(_managerIface); _managerIface = IntPtr.Zero; }
            if (_imIface != IntPtr.Zero) { Marshal.FreeHGlobal(_imIface); _imIface = IntPtr.Zero; }

            // Free GCHandles
            if (_imListenerHandle.IsAllocated) _imListenerHandle.Free();
            if (_regListenerHandle.IsAllocated) _regListenerHandle.Free();

            // Free native library
            _lib?.Dispose();
            _lib = null;

            // Clear delegate references
            _globalCb = null;
            _globalRemoveCb = null;
            _activateCb = null;
            _deactivateCb = null;
            _surroundingTextCb = null;
            _textChangeCauseCb = null;
            _contentTypeCb = null;
            _doneCb = null;
            _unavailableCb = null;

            _serial = 0;
        }
        catch (Exception ex)
        {
            _logger.Warning(ex, "Error during Wayland IME native resource cleanup");
        }
    }
}
