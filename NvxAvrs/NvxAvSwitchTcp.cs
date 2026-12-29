using System.Collections.ObjectModel;
using Crestron.SimplSharpPro;
using goblin_tools.GenericEventArgs;
using goblin_tools.IrComs;
using goblin_tools.Logging;
using goblin_tools.Logging.LoggingTypes;
using goblin_tools.SerialComs;
using GoblinHardware;
using GoblinHardware.AudioDevices;
using GoblinHardware.AvIpMatrix;
using GoblinHardware.AvSwitchDevices;
using GoblinHardware.EndpointDevices;
using NvxAvrs.DataObjects;

namespace NvxAvrs;

public class NvxAvSwitchTcp :
IAvSwitcher,
IDisposable,
IAvIpMatrix,
IAudioControl,
ICrestronDevice,
IVideoInputSyncDevice,
ISerialEndpoint,
IIrEndpoint
{
    private readonly Dictionary<string, NvxIpEndpoint> _encoders = [];
    private readonly Dictionary<uint, NvxIpEndpoint> _decoders = [];
    private readonly List<NvxSource> _sources = [];
    private readonly List<IDisposable> _disposables = [];
    private CrestronControlSystem? _parent;
    private bool _disposed;

    ~NvxAvSwitchTcp()
    {
        Dispose(false);
    }

    /// <inheritdoc/>
    public event EventHandler<GenericSingleEventArgs<string>>? ConnectionChanged;

    /// <inheritdoc/>
    public event EventHandler<GenericDualEventArgs<string, string>>? AvIpEndpointStatusChanged;

    /// <inheritdoc/>
    public event EventHandler<GenericDualEventArgs<string, uint>>? VideoRouteChanged;

    /// <inheritdoc/>
    public event EventHandler<GenericDualEventArgs<string, string>>? AudioInputLevelChanged;

    /// <inheritdoc/>
    public event EventHandler<GenericDualEventArgs<string, string>>? AudioInputMuteChanged;

    /// <inheritdoc/>
    public event EventHandler<GenericDualEventArgs<string, string>>? AudioOutputLevelChanged;

    /// <inheritdoc/>
    public event EventHandler<GenericDualEventArgs<string, string>>? AudioOutputMuteChanged;

    public event EventHandler<GenericSingleEventArgs<uint>>? VideoInputSyncStateChanged;

    /// <summary>
    /// Gets the unique ID of the device.
    /// </summary>
    public string Id { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the human-friendly label of the device.
    /// </summary>
    public string Label { get; private set; } = string.Empty;

    /// <inheritdoc/>
    public string Manufacturer { get; set; } = "Crestron";

    /// <inheritdoc/>
    public string Model { get; set; } = "NVX Av-Ip Switch";

    /// <summary>
    /// Gets a value indicating whether the device is online or not.
    /// </summary>
    public bool IsOnline { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the device has been initialized and ready to connect.
    /// </summary>
    public bool IsInitialized { get; private set; }

    /// <inheritdoc/>
    public ReadOnlyCollection<IAvIpEndpoint> GetAllAvIpEndpoints()
    {
        List<IAvIpEndpoint> allEndpoints = [];
        allEndpoints.AddRange(_encoders.Values);
        allEndpoints.AddRange(_decoders.Values);
        return allEndpoints.AsReadOnly();
    }

    /// <inheritdoc/>
    public IAvIpEndpoint? GetAvIpEndpoint(string deviceId)
    {
        foreach (var kvp in _encoders)
        {
            if (kvp.Value.Id.Equals(deviceId, StringComparison.InvariantCulture))
            {
                return kvp.Value;
            }
        }

        foreach (var kvp in _decoders)
        {
            if (kvp.Value.Id.Equals(deviceId, StringComparison.InvariantCulture))
            {
                return kvp.Value;
            }
        }

        Logger.Error(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            Id,
            $"GetAvIpEndpoint - no endpoint found with ID {deviceId}");
        return null;
    }

    /// <summary>
    /// Add an encoder or decoder endpoint to the internal control logic.
    /// Tags must include the class name of NVX endpoint prepended with 'nvx-' (Examples: nvx-DmNvxD30, nvx-DmNvx350, nvx-DmNvxE30, etc.).
    /// Tags must also include the IP-ID used for control with the format 'IPID-[hex value]' (example: IPID-12).
    /// </summary>
    /// <param name="id">The unique ID of the endpoint to control.</param>
    /// <param name="tags">the collection of configuration tags. This should include the model name (see summary)</param>
    /// <param name="ioIndex">input or output number of the NVX device as set in the configuration file.</param>
    /// <param name="endpointType">defines if the endpoint is a decoder or encoder.</param>
    /// <param name="control">The host control system that will connect with the endpoint hardware.</param>
    public void AddEndpoint(
        string id,
        List<string> tags,
        int ioIndex,
        AvIpEndpointTypes endpointType,
        CrestronControlSystem control)
    {

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            nameof(NvxAvSwitchTcp),
            $"AddEndpoint() - Adding endpoint with id {id}");

        var tagData = NvxEndpointFactory.ParseTagData(tags);
        if (endpointType == AvIpEndpointTypes.Encoder)
        {
            AddEncoderToCollection(id, tagData, ioIndex, endpointType, control);
        }
        else if (endpointType == AvIpEndpointTypes.Decoder)
        {
            AddDecoderToCollection(id, tagData, ioIndex, endpointType, control);
        }
        else
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"AddEndpoint()- unsupported endpoint type: {endpointType}");
        }
    }

    public void SetControlSystem(CrestronControlSystem controlSystem)
    {
        _parent = controlSystem;
    }

    /// <inheritdoc/>
    public void Initialize(
        string hostName,
        int port,
        string id,
        string label,
        int numInputs,
        int numOutputs)
    {
        if (IsInitialized)
        {
            Logger.Warn(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                "Initialize() - Device already initialized.");
            return;
        }

        Id = id;
        Label = label;
        foreach (var kvp in _encoders)
        {
            kvp.Value.Initialize();
        }

        foreach (var kvp in _decoders)
        {
            kvp.Value.Initialize();
        }

        IsInitialized = true;
    }

    /// <inheritdoc/>
    public void Connect()
    {
        IsOnline = true;
        Notify(ConnectionChanged);
    }

    /// <inheritdoc/>
    public void Disconnect()
    {
        IsOnline = false;
        Notify(ConnectionChanged);
    }

    /// <inheritdoc/>
    public uint GetCurrentVideoSource(uint output)
    {
        if (!CheckInitialized("GetCurrentVideoRoute"))
        {
            return 0;
        }

        if (output > _decoders.Count)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"GetCurrentVideoSource() - Argument out of bounds: {output}");

            return 0;
        }

        if (_decoders.TryGetValue(output, out var decoder))
        {
            Logger.Debug(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"GetCurrentVideoSource() - decoder found: {decoder.Id}");

            foreach (var source in _sources)
            {
                var onEncoder =
                    source.Endpoint?.SubscriptionUrl.Equals(decoder.SubscriptionUrl, StringComparison.Ordinal) ?? false;

                bool onInputPort;
                if (source.Endpoint?.SupportsInputSelection ?? false)
                {
                    onInputPort = source.NvxInputPort == source.Endpoint?.InputSelected;
                }
                else
                {
                    // ignore sub-switching when it is not supported
                    onInputPort = true;
                }

                if (onEncoder && onInputPort)
                {
                    return source.RouterIndex;
                }
            }
        }

        Logger.Error(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            Id,
            $"GetCurrentVideoSource() - No endpoint found with ID {output}");
        return 0;
    }

    /// <inheritdoc/>
    public void RouteVideo(uint source, uint output)
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            Id,
            $"RouteVideo({source}, {output})");

        if (!CheckInitialized("RouteVideo"))
        {
            return;
        }

        // sub-switching on encoder
        var sourceData = _sources.FirstOrDefault(x => x.RouterIndex == source);
        if (sourceData == null)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"RouteVideo() - Cannot find source with index {source}");

            return;
        }

        if (sourceData.Endpoint == null) return;
        if (sourceData.Endpoint.SupportsInputSelection)
        {
            sourceData.Endpoint.SelectInput(sourceData.NvxInputPort);
        }

        // set the decoder to the target encoder stream
        if (_decoders.TryGetValue(output, out var decoder))
        {
            decoder.SubscriptionUrl = sourceData.Endpoint.SubscriptionUrl;
        }
        else
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"RouteVideo() - Cannot find decoder with index {output}");
        }
    }

    /// <inheritdoc/>
    public void ClearVideoRoute(uint output)
    {
        if (!CheckInitialized("ClearVideoRoute"))
        {
            return;
        }

        if (_decoders.TryGetValue(output, out var decoder))
        {
            decoder.SubscriptionUrl = string.Empty;
        }
        else
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"ClearVideoRoute() - Cannot find decoder with index {output}");
        }
    }

    public IEnumerable<string> GetAudioPresetIds()
    {
        return [];
    }

    public IEnumerable<string> GetAudioInputIds()
    {
        List<string> ids = [];
        foreach (var kvp in _encoders)
        {
            Logger.Debug(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $" GetAudioInputIds() - adding {kvp.Value.Id} to collection");

            ids.Add(kvp.Value.Id);
        }

        return ids;
    }

    public IEnumerable<string> GetAudioOutputIds()
    {
        List<string> ids = [];
        foreach (var kvp in _decoders)
        {
            ids.Add(kvp.Value.Id);
        }

        return ids;
    }

    public void SetAudioInputLevel(string id, int level)
    {
        if (!_encoders.TryGetValue(id, out var encoder))
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"SetAudioInputLevel() - Cannot find encoder with index {id}");
            return;
        }

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            Id,
            $"SetAudioInputLevel({id}, {level})");

        var levelToSet = level < 0 ? 0 : level;
        encoder.SetAudioLevel((ushort)levelToSet);
    }

    public int GetAudioInputLevel(string id)
    {
        if (!_encoders.TryGetValue(id, out var encoder))
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"GetAudioInputLevel() - Cannot find encoder with index {id}");
            return 0;
        }

        return encoder.VolumeLevel;
    }

    public void SetAudioInputMute(string id, bool mute)
    {
        if (!_encoders.TryGetValue(id, out var encoder))
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"SetAudioInputMute() - Cannot find decoder with id {id}");
            return;
        }

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            Id,
            $"SetAudioInputMute({id}, {mute})");

        encoder.SetAudioMute(mute);
    }

    public bool GetAudioInputMute(string id)
    {
        if (!_encoders.TryGetValue(id, out var encoder))
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"GetAudioInputMute() - Cannot find decoder with id {id}");
            return false;
        }

        return encoder.IsMuted;
    }

    public void SetAudioOutputLevel(string id, int level)
    {
        var decoder = _decoders.Values.FirstOrDefault(x => x.Id == id);
        if (decoder == null)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"SetAudioOutputLevel() - Cannot find decoder with id {id}");
            return;
        }

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            Id,
            $"SetAudioOutputLevel({id}, {level})");

        var levelToSet = level < 0 ? 0 : level;
        decoder.SetAudioLevel((ushort)levelToSet);
    }

    public int GetAudioOutputLevel(string id)
    {
        var decoder = _decoders.Values.FirstOrDefault(x => x.Id == id);
        if (decoder == null)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"GetAudioOutputLevel() - Cannot find decoder with id {id}");
            return 0;
        }

        return decoder.VolumeLevel;
    }

    public void SetAudioOutputMute(string id, bool mute)
    {
        var decoder = _decoders.Values.FirstOrDefault(x => x.Id == id);
        if (decoder == null)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"SetAudioOutputMute() - Cannot find decoder with id {id}");
            return;
        }

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            Id,
            $"SetAudioOutputMute({id}, {mute})");

        decoder.SetAudioMute(mute);
    }

    public bool GetAudioOutputMute(string id)
    {
        var decoder = _decoders.Values.FirstOrDefault(x => x.Id == id);
        if (decoder == null)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"GetAudioOutputMute() - Cannot find decoder with id {id}");
            return false;
        }

        return decoder.IsMuted;
    }

    /// <summary>
    /// Presets are not supported.
    /// </summary>
    public void RecallAudioPreset(string id)
    {
    }

    /// <summary>
    /// Add a specific audio encoder to the collection of encoders. This will check the existing list for a matching id.
    /// If a match exists, the existing encoder will be used. Otherwise, a new encoder will be created using the same Tag structure
    /// as when adding a video source.
    /// </summary>
    /// <remarks>All video encoders/decoders must be set with AddEndpoint() before calling this method.</remarks>
    public void AddInputChannel(string id, string levelTag, string muteTag, int bankIndex, int levelMax, int levelMin,
        int routerIndex, List<string> tags)
    {
        if (_parent == null)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                nameof(NvxAvSwitchTcp),
                $"AddInputChannel() - please call SetControlSystem() and Initialize() first.");
            return;
        }

        if (_encoders.ContainsKey(id)) return;
        AddEndpoint(id, tags, bankIndex, AvIpEndpointTypes.Encoder, _parent);
    }

    public void AddOutputChannel(string id, string levelTag, string muteTag, string routerTag, int routerIndex,
        int bankIndex,
        int levelMax, int levelMin, List<string> tags)
    {

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            nameof(NvxAvSwitchTcp),
            $"AddOutputChannel({id}, {levelTag}, {muteTag}, {routerTag}, {routerIndex}, {bankIndex}, {levelMax}, {levelMin}, {tags})");

        if (_parent == null)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                nameof(NvxAvSwitchTcp),
                $"AddOutputChannel() - please call SetControlSystem() and Initialize() first.");
            return;
        }

        if (_decoders.Values.FirstOrDefault(x => x.Id == id) != null) return;
        AddEndpoint(id, tags, routerIndex, AvIpEndpointTypes.Decoder, _parent);
    }

    /// <summary>
    /// Presets are not supported
    /// </summary>
    public void AddPreset(string id, string bank, int index)
    {
    }

    public bool QueryVideoInputSyncState(uint input)
    {
        var source = _sources.FirstOrDefault(src => src.RouterIndex == input);
        if (source == null)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"QueryVideoInputSyncState({input}) - no source with the given input index.");
            return false;
        }

        return source.Endpoint?.GetInputSyncState(source.NvxInputPort) ?? false;
    }

    /// <summary>
    /// Com port indexing is based on the number of input sources assigned to the NVX routing system. for instance, if there are 4 sources and 4 destinations, then
    /// index 1-4 would reference the encoder com ports and index 5-8 would reference the decdoer com ports. This is based on the order that the devices were added to the NVX
    /// routing system.
    /// </summary>
    /// <param name="index">The 1-based index of the total number of sources and destinations to get the com port from.</param>
    /// <returns>The RS-232 com port associated with the target source or destination. If one was not found then the com port associated with the first valid endpoint is returned.</returns>
    public ISerialPort? GetComPort(int index)
    {
        var zeroIndex = index - 1;

        if (zeroIndex < 0 || zeroIndex >= _sources.Count + _decoders.Count)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"GetComPort() - Index {index} is out of range.");
            return null;
        }

        NvxIpEndpoint? endpoint;
        if (zeroIndex < _sources.Count)
        {
            Logger.Debug(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"{nameof(GetComPort)}() - Getting Encoder ComPort."
            );

            endpoint = _sources[zeroIndex].Endpoint;
        }
        else
        {
            Logger.Debug(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"{nameof(GetComPort)}() - Getting Decoder ComPort."
            );

            var decoderKey = (uint)(zeroIndex - _sources.Count + 1);
            _decoders.TryGetValue(decoderKey, out endpoint);
        }

        var comPort = endpoint?.ComPort;
        if (comPort == null)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"GetComPort() - No com port found for index {index}.");
            return null;
        }

        return comPort;
    }

    /// <summary>
    /// IR port indexing is based on the number of input sources assigned to the NVX routing system. for instance, if there are 4 sources and 4 destinations, then
    /// index 1-4 would reference the encoder IR ports and index 5-8 would reference the decdoer IR ports. This is based on the order that the devices were added to the NVX
    /// routing system.
    /// </summary>
    /// <param name="port">The 1-based index of the total number of sources and destinations to get the com port from.</param>
    /// <returns>The IR port associated with the target source or destination. If one was not found then an empty CrestronIrPort returned.</returns>
    public IIrPort GetIrPort(int port)
    {
        if (!CheckInitialized(nameof(GetIrPort)))
        {
            return new EmptyIrPort();
        }

        var zeroIndex = port - 1;
        if (zeroIndex < 0 || zeroIndex >= _sources.Count + _decoders.Count)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"{nameof(GetIrPort)}() - Index {port} is out of range.");
            return new EmptyIrPort();
        }

        NvxIpEndpoint? endpoint;
        if (zeroIndex < _sources.Count)
        {
            Logger.Debug(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"{nameof(GetIrPort)}() - Getting Encoder IR port."
            );

            endpoint = _sources[zeroIndex].Endpoint;
        }
        else
        {
            Logger.Debug(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"{nameof(GetIrPort)}() - Getting Decoder IR port."
            );

            var decoderKey = (uint)(zeroIndex - _sources.Count + 1);
            _decoders.TryGetValue(decoderKey, out endpoint);
        }

        if (endpoint == null || endpoint.IrPort == null)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"{nameof(GetIrPort)}() - No IR port found at index {port}"
            );

            return new EmptyIrPort();
        }
        
        return endpoint.IrPort;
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
            foreach (var disposable in _disposables)
            {
                disposable.Dispose();
            }
        }

        _disposed = true;
    }

    private void SubscribeDecoder(NvxIpEndpoint endpoint)
    {
        endpoint.OnlineStatusChanged += EndpointOnlineStatusChangedHandler;
        endpoint.StreamChanged += DecoderStreamChangedHandler;
        endpoint.AudioVolumeChanged += EndpointVolumeChangedHandler;
        endpoint.AudioMuteChanged += EndpointMuteChangedHandler;
        endpoint.InputSyncChanged += EndpointOnInputSyncChanged;
        _disposables.Add(endpoint);
    }

    private void SubscribeEncoder(NvxIpEndpoint endpoint)
    {
        endpoint.OnlineStatusChanged += EndpointOnlineStatusChangedHandler;
        endpoint.InputSyncChanged += EndpointOnInputSyncChanged;
        if (endpoint.SupportsInputSelection)
        {
            endpoint.InputSelectionChanged += EndpointInputSelectionChangedHandler;
        }

        _disposables.Add(endpoint);
    }

    private void EndpointOnInputSyncChanged(object? sender, GenericDualEventArgs<string, uint> e)
    {

        var source = _sources.FirstOrDefault(src => src.Endpoint?.Id.Equals(e.Arg1) ?? false);
        if (source == null) return;

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            Id,
            $"EndpointOnInputSyncChanged() -  {source.Id} sync state: {source.Endpoint?.GetInputSyncState(e.Arg2)}");

        var temp = VideoInputSyncStateChanged;
        temp?.Invoke(this, new GenericSingleEventArgs<uint>(source.RouterIndex));
    }

    private void EndpointInputSelectionChangedHandler(object? sender, GenericSingleEventArgs<string> e)
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            Id,
            $"Endpoint input changed for device {e.Arg}");

        if (_encoders.TryGetValue(e.Arg, out var ep))
        {
            foreach (var kvp in _decoders)
            {
                if (kvp.Value.SubscriptionUrl.Equals(ep.SubscriptionUrl, StringComparison.Ordinal))
                {
                    Notify(VideoRouteChanged, kvp.Key);
                }
            }
        }
    }

    private void DecoderStreamChangedHandler(object? sender, GenericSingleEventArgs<string> e)
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            Id,
            $"Endpoint stream subscription changed for {e.Arg}");

        foreach (var kvp in _decoders)
        {
            if (kvp.Value.Id.Equals(e.Arg, StringComparison.InvariantCulture))
            {
                Notify(VideoRouteChanged, kvp.Key);
                break;
            }
        }
    }

    private void EndpointOnlineStatusChangedHandler(object? sender, GenericSingleEventArgs<string> e)
    {
        var temp = AvIpEndpointStatusChanged;
        temp?.Invoke(this, new GenericDualEventArgs<string, string>(Id, e.Arg));
    }

    private void EndpointVolumeChangedHandler(object? sender, GenericSingleEventArgs<string> e)
    {
        if (sender is not NvxIpEndpoint endpoint) return;

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            Id,
            $"Endpoint volume changed for {e.Arg} - {endpoint.VolumeLevel}");

        var temp = endpoint.EndpointType == AvIpEndpointTypes.Encoder
            ? AudioInputLevelChanged
            : AudioOutputLevelChanged;
        temp?.Invoke(this, new GenericDualEventArgs<string, string>(Id, e.Arg));
    }

    private void EndpointMuteChangedHandler(object? sender, GenericSingleEventArgs<string> e)
    {
        if (sender is not NvxIpEndpoint endpoint) return;

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            Id,
            $"Endpoint mute changed for {e.Arg} - {endpoint.IsMuted}");

        var temp = endpoint.EndpointType == AvIpEndpointTypes.Encoder
            ? AudioInputMuteChanged
            : AudioOutputMuteChanged;
        temp?.Invoke(this, new GenericDualEventArgs<string, string>(Id, e.Arg));
    }

    private void Notify(EventHandler<GenericSingleEventArgs<string>>? handler)
    {
        handler?.Invoke(this, new GenericSingleEventArgs<string>(Id));
    }

    private void Notify(EventHandler<GenericDualEventArgs<string, uint>>? handler, uint arg2)
    {
        handler?.Invoke(this, new GenericDualEventArgs<string, uint>(Id, arg2));
    }

    private bool CheckInitialized(string methodName)
    {
        if (IsInitialized) return true;
        Logger.Error(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            Id,
            $"{methodName}() -  Device not initialized.");

        return false;
    }

    private void AddEncoderToCollection(
        string id,
        NvxTagData tagData,
        int ioIndex,
        AvIpEndpointTypes endpointType,
        CrestronControlSystem control)
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            nameof(NvxAvSwitchTcp),
            $"AddEncoderToCollection() - {id} is an encoder");

        if (!_encoders.TryGetValue(tagData.NvxId, out var endpoint))
        {
            endpoint = new NvxIpEndpoint(
                tagData.NvxId,
                tagData.IpId,
                endpointType,
                tagData.ClassName,
                control);

            _encoders.Add(endpoint.Id, endpoint);
            SubscribeEncoder(endpoint);
        }

        var srcData = new NvxSource()
        { Id = id, Endpoint = endpoint, NvxInputPort = tagData.InputPort, RouterIndex = (uint)ioIndex };
        _sources.Add(srcData);

        endpoint.Initialize();
    }

    private void AddDecoderToCollection(
        string id,
        NvxTagData tagData,
        int ioIndex,
        AvIpEndpointTypes endpointType,
        CrestronControlSystem control)
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            nameof(NvxAvSwitchTcp),
            $"AddDecoderToCollection({id}, {tagData}, {ioIndex}, {endpointType}, {control})");

        if (_decoders.ContainsKey((uint)ioIndex)) return;
        var endpoint = new NvxIpEndpoint(tagData.NvxId, tagData.IpId, endpointType, tagData.ClassName, control);
        _decoders.Add((uint)ioIndex, endpoint);
        SubscribeDecoder(endpoint);

        endpoint.Initialize();
    }
}