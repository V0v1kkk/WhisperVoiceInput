using System;
using System.Runtime.InteropServices;
using Serilog;

namespace WhisperVoiceInput.Wayland;

internal enum ConnectResult { Connected, PermanentFailure, TransientFailure }

internal interface IWaylandImeConnection : IDisposable
{
    bool IsActive { get; }
    uint ActivationId { get; }
    ConnectResult TryConnect();
    bool TryRoundtrip();
    bool TryCommitChunk(ReadOnlySpan<byte> chunk);
}

// One protocol session. Created, dispatched and disposed only on the IME thread.
internal sealed class WaylandImeConnection(ILogger logger) : IWaylandImeConnection
{
    private readonly ILogger _logger = logger;
    private uint _serial;
    private bool _unavailable;
    public uint ActivationId { get; private set; }
    public bool IsActive { get; private set; }

    // Native resources (only accessed from the event loop thread)
    private WaylandLib? _lib;
    private IntPtr _display;
    private IntPtr _registry;
    private IntPtr _seatProxy;
    private IntPtr _managerProxy;
    private IntPtr _imProxy;

    // Protocol interface definitions (unmanaged memory, allocated per connection)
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

    public bool TryRoundtrip()
    {
        if (_lib!.DisplayRoundtrip(_display) >= 0) return !_unavailable;

        _logger.Error("Wayland display roundtrip error: errno={Errno}", _lib.DisplayGetError(_display));
        return false;
    }

    public unsafe ConnectResult TryConnect()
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
        if (!TryRoundtrip()) return ConnectResult.TransientFailure;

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
        var seatNamePtr = ((WlInterface*)_lib.WlSeatInterfacePtr)->name;
        var seatBindArgs = stackalloc WlArgument[4];
        seatBindArgs[0].u = seatName;
        seatBindArgs[1].s = seatNamePtr;
        seatBindArgs[2].u = 7;
        seatBindArgs[3].n = 0;
        _seatProxy = _lib.ProxyMarshalArrayConstructorVersioned(
            _registry, 0, seatBindArgs, _lib.WlSeatInterfacePtr, 7);

        // Step 8: Bind zwp_input_method_manager_v2
        var managerNamePtr = ((WlInterface*)_managerIface)->name;
        var managerBindArgs = stackalloc WlArgument[4];
        managerBindArgs[0].u = managerName;
        managerBindArgs[1].s = managerNamePtr;
        managerBindArgs[2].u = 1;
        managerBindArgs[3].n = 0;
        _managerProxy = _lib.ProxyMarshalArrayConstructorVersioned(
            _registry, 0, managerBindArgs, _managerIface, 1);

        if (!TryRoundtrip()) return ConnectResult.TransientFailure;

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

        // A compositor can reject registration with unavailable on this first roundtrip.
        return TryRoundtrip() ? ConnectResult.Connected : ConnectResult.TransientFailure;
    }

    private void SetupImeListeners()
    {
        _activateCb = new NoArgsCallback((_, _) =>
        {
            ActivationId++;
            IsActive = true;
            _logger.Debug("Wayland IME: text field activated");
        });
        _deactivateCb = new NoArgsCallback((_, _) =>
        {
            IsActive = false;
            _logger.Debug("Wayland IME: text field deactivated");
        });
        _surroundingTextCb = new SurroundingTextCallback((_, _, _, _, _) => { });
        _textChangeCauseCb = new UintCallback((_, _, _) => { });
        _contentTypeCb = new TwoUintCallback((_, _, _, _) => { });
        _doneCb = new NoArgsCallback((_, _) =>
        {
            _serial++;
            _logger.Debug("Wayland IME: done event, serial={Serial}, isActive={IsActive}", _serial, IsActive);
        });
        _unavailableCb = new NoArgsCallback((_, _) =>
        {
            _unavailable = true;
            _logger.Warning("Wayland IME unavailable event received");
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

    public unsafe bool TryCommitChunk(ReadOnlySpan<byte> chunk)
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

    public void Dispose()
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

            WlMem.FreeInterface(_managerIface);
            WlMem.FreeInterface(_imIface);

            // Free GCHandles
            if (_imListenerHandle.IsAllocated) _imListenerHandle.Free();
            if (_regListenerHandle.IsAllocated) _regListenerHandle.Free();

            // Free native library
            _lib?.Dispose();
            _lib = null;
        }
        catch (Exception ex)
        {
            _logger.Warning(ex, "Error during Wayland IME native resource cleanup");
        }
    }
}
