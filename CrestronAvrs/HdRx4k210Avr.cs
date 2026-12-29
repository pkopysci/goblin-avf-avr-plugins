using Crestron.SimplSharpPro;
using Crestron.SimplSharpPro.DM;
using goblin_tools.GenericEventArgs;
using goblin_tools.Logging;
using goblin_tools.Logging.LoggingTypes;
using GoblinHardware;
using GoblinHardware.AvSwitchDevices;
using GoblinHardware.BaseDevice;

namespace CrestronAvrs;

/// <summary>
/// GCU C# framework plugin for controlling a Crestron HD-RX-4K-210-CE DM switcher.
/// This wraps the Crestron library objects in a framework-compatible class.
/// </summary>
public class HdRx4k210Avr : BaseDevice, IAvSwitcher, ICrestronDevice, IDisposable
{
    private HdRx4k210CE? _avr;
    private CrestronControlSystem? _parent;
    private bool _disposed;

    public event EventHandler<GenericDualEventArgs<string, uint>>? VideoRouteChanged;

    public override bool IsInitialized => _avr != null;


    ~HdRx4k210Avr()
    {
        Dispose(false);
    }

    public void ClearVideoRoute(uint output)
    {
        LogDebug($"{nameof(ClearVideoRoute)}()");

        if (NotInitialized(nameof(ClearVideoRoute)))
        {
            return;
        }

        _avr!.VideoOut = _avr!.Inputs[0];
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    public uint GetCurrentVideoSource(uint output)
    {
        LogDebug($"{nameof(GetCurrentVideoSource)}()");

        if (NotInitialized(nameof(GetCurrentVideoSource)))
        {
            return 0;
        }

        var numOuts = _avr?.NumberOfOutputs ?? 0;
        if (output > _avr?.NumberOfOutputs)
        {
            LogError($"{nameof(GetCurrentVideoSource)}() - {output} exceeds output count. Max outputs = {numOuts}");
            return 0;
        }

        var routedSource = _avr?.HdmiOutputs[output]?.VideoOutFeedback?.Number ?? 0;
        return routedSource;
    }

    public void SetControlSystem(CrestronControlSystem controlSystem)
    {
        LogDebug($"{nameof(SetControlSystem)}()");
        _parent = controlSystem;
    }

    public void Initialize(string hostName, int port, string id, string label, int numInputs, int numOutputs)
    {
        LogDebug($"{nameof(Initialize)}()");

        if (_parent == null)
        {
            LogError($"{nameof(Initialize)}() - Control system not set. Call SetControlSystem() first.");
            return;
        }

        if (IsInitialized)
        {
            LogWarning($"{nameof(Initialize)}() - Device already initialized. Wiping previous settings.");
            UnsubscribeAvr();
            _avr?.UnRegister();
            _avr?.Dispose();
        }

        _avr = new HdRx4k210CE((uint)port, _parent);
        SubscribeAvr();
    }

    public override void Connect()
    {
        if (NotInitialized(nameof(Connect))) return;
        var regResult = _avr!.Register();
        if (regResult != eDeviceRegistrationUnRegistrationResponse.Success)
        {
            LogError($"{nameof(Connect)}() - Failed to register device: {_avr!.RegistrationFailureReason}");
        }
    }

    public override void Disconnect()
    {
        if (NotInitialized(nameof(Disconnect))) return;
        var unregResult = _avr!.UnRegister();
        if (unregResult != eDeviceRegistrationUnRegistrationResponse.Success)
        {
            LogError($"{nameof(Disconnect)} - Failed to unregister device: {_avr!.UnRegistrationFailureReason}");
        }
    }

    public void RouteVideo(uint source, uint output)
    {
        LogDebug($"{nameof(RouteVideo)}({source}, {output})");

        if (NotInitialized(nameof(RouteVideo)))
        {
            return;
        }

        _avr!.VideoOut = source > 1 ? _avr!.DmLiteInputs[1] : _avr!.HdmiInputs[1];
    }


    private void Dispose(bool disposing)
    {
        if (_disposed) return;
        if (disposing)
        {
            Disconnect();
            UnsubscribeAvr();
            _avr?.Dispose();
            _avr = null;
        }

        _disposed = true;
    }

    private void SubscribeAvr()
    {
        LogDebug($"{nameof(SubscribeAvr)}()");

        if (_avr == null) return;

        _avr.OnlineStatusChange += OnConnectionChanged; 
        _avr.DMOutputChange += OnDmOutputEvent;
        _avr.DMInputChange += OnDmInputEvent;
        _avr.BaseEvent += OnDmBaseEvent;

    }

    private void UnsubscribeAvr()
    {
        if (_avr == null) return;

        _avr.OnlineStatusChange -= OnConnectionChanged;
        _avr.DMOutputChange -= OnDmOutputEvent;
        _avr.DMInputChange -= OnDmInputEvent;
        _avr.BaseEvent -= OnDmBaseEvent;
    }

    private bool NotInitialized(string methodName)
    {
        if (!IsInitialized)
        {
            LogError($"{methodName}() - Device has not been initialized. Call {nameof(Initialize)}().");
        }

        return !IsInitialized;
    }

    private void OnConnectionChanged(GenericBase device, OnlineOfflineEventArgs args)
    {
        LogDebug($"{nameof(OnConnectionChanged)}() - new state = {args.DeviceOnLine}");
        IsOnline = args.DeviceOnLine;
        NotifyOnlineStatus();
    }

    private void OnDmOutputEvent(Switch? device, DMOutputEventArgs args)
    {
        LogDebug($"{nameof(OnDmOutputEvent)}() - {args.Number} :: event id = {args.EventId}");

        switch (args.EventId)
        {
            case DMOutputEventIds.VideoOutEventId:
                LogDebug($"{nameof(OnDmOutputEvent)}() - Video output event.");
                break;
            case DMOutputEventIds.VideoDetectedEventId:
                LogDebug($"{nameof(OnDmOutputEvent)}() - Video Detected event");
                break;
        }
    }

    private void OnDmInputEvent(Switch? device, DMInputEventArgs args)
    {
        LogDebug($"{nameof(OnDmInputEvent)}() - {args.Number} :: event id = {args.EventId}");

        switch (args.EventId)
        {
            case DMInputEventIds.VideoDetectedEventId:
                LogDebug("Video detected event");
                break;
            case DMInputEventIds.VideoOutEventId:
                LogDebug("Video Out event id.");
                break;
            case DMInputEventIds.VideoSourceEventId:
                LogDebug("Video source event id.");
                break;
        }
    }

    private void OnDmBaseEvent(GenericBase device, BaseEventArgs args)
    {
        LogDebug($"{nameof(OnDmBaseEvent)}() - event id = {args.EventId}");
    }

    private void LogError(string message)
    {
        Logger.Error(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            string.IsNullOrEmpty(Id) ? Id : nameof(HdRx4k210Avr),
            message
        );
    }

    private void LogWarning(string message)
    {
        Logger.Warn(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            string.IsNullOrEmpty(Id) ? Id : nameof(HdRx4k210Avr),
            message
        );
    }

    private void LogDebug(string message)
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            string.IsNullOrEmpty(Id) ? Id : nameof(HdRx4k210Avr),
            message
        );
    }
}
