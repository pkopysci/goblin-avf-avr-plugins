using Crestron.SimplSharpPro;
using Crestron.SimplSharpPro.DM;
using Crestron.SimplSharpPro.DM.Streaming;
using goblin_tools.GenericEventArgs;
using goblin_tools.IrComs;
using goblin_tools.Logging;
using goblin_tools.Logging.LoggingTypes;
using goblin_tools.SerialComs;
using GoblinHardware.AvIpMatrix;

namespace NvxAvrs;

internal class NvxIpEndpoint : IAvIpEndpoint, IDisposable
{
    private readonly DmNvxBaseClass _endpoint;
    private bool _disposed;

    /// <summary>
    /// Creates an instance of <see cref="NvxIpEndpoint"/>.
    /// </summary>
    /// <param name="id">The unique ID associated with this device. </param>
    /// <param name="ipId">IP-ID used by the control system when manipulating the hardware.</param>
    /// <param name="endpointType">Defines whether this is an encoder or decoder IP device</param>
    /// <param name="classType">The class name of the NVX model being controlled.</param>
    /// <param name="control">The root Crestron control system that will connect with the hardware.</param>
    public NvxIpEndpoint(
        string id,
        uint ipId,
        AvIpEndpointTypes endpointType,
        string classType,
        CrestronControlSystem control)
    {
        Id = id;
        EndpointType = endpointType;
        _endpoint = NvxEndpointFactory.CreateNvxBase(ipId, control, classType);

        if (_endpoint.NumberOfComPorts > 0)
        {
            var port = _endpoint.ComPorts[1];
            if (port != null)
            {
                var portId = $"{id}.cp01";
                ComPort = new CrestronComPort(portId, port);
            }
        }

        if (_endpoint.NumberOfIROutputPorts > 0)
        {
            var port = _endpoint.IROutputPorts[1];
            if (port != null)
            {
                var portId = $"{id}.ir01";
                IrPort = new CrestronIrPort(portId, port);
            }
        }

        SupportsInputSelection = CheckNvxType(_endpoint);
        Model = classType;
        Label = classType;
    }

    ~NvxIpEndpoint()
    {
        Dispose(false);
    }

    /// <summary>
    /// Triggered whenever the connection status of the NVX endpoint changes.
    /// </summary>
    public event EventHandler<GenericSingleEventArgs<string>>? OnlineStatusChanged;

    /// <summary>
    /// Triggered when the device multicast stream address reports a change, either from being manually set elsewhere or due to a routing
    /// event.
    /// </summary>
    public event EventHandler<GenericSingleEventArgs<string>>? StreamChanged;

    /// <summary>
    /// Triggered whenever a change on the physical input selection is reported by the hardware.
    /// args is the ID of this NvxIpEndpoint.
    /// </summary>
    public event EventHandler<GenericSingleEventArgs<string>>? InputSelectionChanged;

    public event EventHandler<GenericSingleEventArgs<string>>? AudioVolumeChanged;

    public event EventHandler<GenericSingleEventArgs<string>>? AudioMuteChanged;

    public event EventHandler<GenericDualEventArgs<string, uint>>? InputSyncChanged;

    public CrestronComPort? ComPort { get; private set; }

    public CrestronIrPort? IrPort { get; private set; }

    /// <inheritdoc/>
    public bool IsOnline => _endpoint.IsOnline;

    /// <inheritdoc/>
    public AvIpEndpointTypes EndpointType { get; }

    /// <inheritdoc/>
    public string Id { get; }

    /// <inheritdoc/>
    public string Label { get; }

    /// <inheritdoc/>
    public string Manufacturer { get; } = "Crestron";

    /// <inheritdoc/>
    public string Model { get; }

    /// <summary>
    /// Gets a value indicating whether this device supports the selection of physical inputs.
    /// </summary>
    public bool SupportsInputSelection { get; }

    /// <summary>
    /// returns the currently selected input number as of the last report from the hardware.
    /// 0 = disabled, 1 = HDMI 1, 2 = HDMI 2, 3 = Stream.
    /// </summary>
    public uint InputSelected { get; private set; }

    public int VolumeLevel { get; private set; }

    public bool IsMuted => _endpoint is { Registered: true, Control.AudioMutedFeedback.BoolValue: true };

    /// <summary>
    /// Gets or sets the multicast address used for AV distribution. If this is an encoder then the value returned will be the
    /// broadcast address for the stream. If this is a decoder then it will return the currently subscribed stream.
    /// Setting this value on an encoder will have no affect and will log an error to the logging system.
    /// </summary>
    public string SubscriptionUrl
    {
        get => _endpoint.Control.ServerUrlFeedback.StringValue;

        set
        {
            if (EndpointType != AvIpEndpointTypes.Decoder)
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Avr,
                    Id,
                    "SubscriptionUrl() - Cannot change subscription on an encoder endpoint.");
                return;
            }

            _endpoint.Control.ServerUrl.StringValue = value;
        }
    }

    /// <summary>
    /// Sets the selected physical input on the device is that feature is supported (check SupportsInputSelection).
    /// If input selection is not supported then an error is written to the logging system.
    /// If the argument for 'input' is out of range then an error is written to the logging system.
    /// </summary>
    /// <param name="input">0 = disable, 1 = HDMI 1, 2 = HDMI 2, 3 = stream</param>
    public void SelectInput(uint input)
    {
        if (!SupportsInputSelection)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                "SelectInput() - Input selection not supported.");
            return;
        }

        if (input > 3)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"SelectInput() - Argument '{input}' is out of range.");
            return;
        }

        switch (input)
        {
            case 0:
                _endpoint.Control.VideoSource = eSfpVideoSourceTypes.Disable;
                break;
            case 1:
                _endpoint.Control.VideoSource = eSfpVideoSourceTypes.Hdmi1;
                break;
            case 2:
                _endpoint.Control.VideoSource = eSfpVideoSourceTypes.Hdmi2;
                break;
            case 3:
                _endpoint.Control.VideoSource = eSfpVideoSourceTypes.Stream;
                break;
        }
    }

    public void SetAudioLevel(uint level)
    {
        if (!_endpoint.Registered || _endpoint is DmNvxE10E20Base) return;
        var levelToSet = level > 100 ? 100 : level;
        _endpoint.Control.AnalogAudioOutputVolume.UShortValue = (ushort)ToSignedRange(levelToSet);
    }

    public void SetAudioMute(bool muted)
    {
        if (!_endpoint.Registered) return;
        if (muted)
        {
            _endpoint.Control.AudioMute();
        }
        else
        {
            _endpoint.Control.AudioUnmute();
        }
    }

    public bool GetInputSyncState(uint index)
    {
        if (_endpoint is DmNvxD30 or DmNvxD30C or DmNvxD20) return false;
        if (index > _endpoint.HdmiIn.Count) return false;
        return _endpoint.HdmiIn[index]?.SyncDetectedFeedback.BoolValue ?? false;
    }

    /// <summary>
    /// Set all event handlers and register the NVX endpoint with the control system.
    /// </summary>
    public void Initialize()
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            $"NvxEndpoint {Id}",
            "Initialize()");

        if (_endpoint.Registered) return;
        if (_endpoint is not DmNvxD30 && _endpoint is not DmNvxD30C && _endpoint is not DmNvxD20)
        {
            try
            {
                for (uint index = 1; index <= _endpoint.HdmiIn.Count; index++)
                {
                    var localIndex = index;
                    var input = _endpoint.HdmiIn[localIndex];
                    if (input == null) continue;
                    input.StreamChange += (_, args) =>
                    {
                        if (args.EventId != DMInputEventIds.SourceSyncEventId) return;
                        HandleSyncChange(localIndex);
                    };
                }
            }
            catch (Exception e)
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Avr,
                    Id,
                    $"Initialize() - {e.Message}");
            }
        }

        _endpoint.BaseEvent += EndpointBaseEventHandler;
        _endpoint.OnlineStatusChange += EndpointConnectionHandler;


        if (_endpoint.Register() != eDeviceRegistrationUnRegistrationResponse.Success)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"Initialize() - Device registration failed with reason {_endpoint.RegistrationFailureReason}");
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    private void Dispose(bool disposing)
    {
        if (_disposed)
        {
            return;
        }

        if (disposing)
        {
            _endpoint.OnlineStatusChange -= EndpointConnectionHandler;
            _endpoint.BaseEvent -= EndpointBaseEventHandler;
            _endpoint.UnRegister();
            _endpoint.Dispose();
        }

        _disposed = true;
    }

    private void Notify(EventHandler<GenericSingleEventArgs<string>>? handler)
    {
        handler?.Invoke(this, new GenericSingleEventArgs<string>(Id));
    }

    private void EndpointConnectionHandler(GenericBase currentDevice, OnlineOfflineEventArgs args)
    {
        Notify(OnlineStatusChanged);
    }

    private void EndpointBaseEventHandler(GenericBase device, BaseEventArgs args)
    {
        switch (args.EventId)
        {
            case DMInputEventIds.ServerUrlEventId:
                Notify(StreamChanged);
                break;
            case DMInputEventIds.VideoSourceEventId:
                UpdateSelectedInput();
                Notify(InputSelectionChanged);
                break;
            case DMInputEventIds.VolumeEventId:
                HandleVolumeChanged();
                break;
            case DMInputEventIds.AudioMuteEventId:
                HandleAudioMuteChanged();
                break;
        }
    }

    private bool CheckNvxType(DmNvxBaseClass nvx)
    {
        return nvx switch
        {
            DmNvx35x or DmNvx36x or DmNvx38x => true,
            _ => false
        };
    }

    private void UpdateSelectedInput()
    {
        if (!SupportsInputSelection)
        {
            return;
        }

        InputSelected = _endpoint.Control.VideoSourceFeedback switch
        {
            eSfpVideoSourceTypes.Disable => 0,
            eSfpVideoSourceTypes.Hdmi1 => 1,
            eSfpVideoSourceTypes.Hdmi2 => 2,
            eSfpVideoSourceTypes.Stream => 3,
            _ => InputSelected
        };
    }

    private void HandleVolumeChanged()
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            $"NVX {Id}",
            $"Audio level feedback changed: {_endpoint.Control.AnalogAudioOutputVolumeFeedback.ShortValue}");

        VolumeLevel = ToPercentRange(_endpoint.Control.AnalogAudioOutputVolumeFeedback.ShortValue);
        Notify(AudioVolumeChanged);
    }

    private void HandleAudioMuteChanged()
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            $"NVX {Id}",
            $"Audio level feedback changed: {_endpoint.Control.AudioMutedFeedback.BoolValue}");

        Notify(AudioMuteChanged);
    }

    private static int ToSignedRange(uint percent)
    {
        if (percent > 100)
            throw new ArgumentOutOfRangeException(nameof(percent),
                "Value must be between 0 and 100 inclusive.");

        // Linear interpolation:
        //   y = a * x + b
        // where a = (maxY - minY) / (maxX - minX) = (240 - (-800)) / (100 - 0) = 1040 / 100 = 10.4
        // and b = minY = -800
        double result = 10.4 * percent - 800;
        return (int)Math.Round(result);
    }

    // Input: -800 … +240 (inclusive)   →   Output: 0‑100
    private static int ToPercentRange(int signedValue)
    {
        if (signedValue < -800 || signedValue > 240)
            throw new ArgumentOutOfRangeException(nameof(signedValue),
                "Value must be between -800 and +240 inclusive.");

        // Inverse of the formula above:
        //   x = (y - b) / a
        double result = (signedValue + 800) / 10.4;
        // Clamp and round to the nearest whole number, then cast to uint
        return (int)Math.Round(Math.Clamp(result, 0, 100));
    }

    private void HandleSyncChange(uint index)
    {
        var input = _endpoint.HdmiIn[index];
        if (input == null) return;
        var hasSync = input.SyncDetectedFeedback.BoolValue;

        var temp = InputSyncChanged;
        temp?.Invoke(this, new GenericDualEventArgs<string, uint>(Id, index));
    }
}