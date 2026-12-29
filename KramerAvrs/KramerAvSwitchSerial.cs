using System.Text.RegularExpressions;
using Crestron.SimplSharp;
using goblin_tools.GenericEventArgs;
using goblin_tools.Logging;
using goblin_tools.Logging.LoggingTypes;
using goblin_tools.SerialComs;
using GoblinHardware.AudioDevices;
using GoblinHardware.AvSwitchDevices;
using GoblinHardware.BaseDevice;
using GoblinHardware.Communication;
using GoblinHardware.DisplayDevices;

namespace KramerAvrs;

public class KramerAvSwitchSerial :
    BaseDevice,
    IAvSwitcher,
    IDisposable,
    IVideoBlankDevice,
    IVideoFreezeDevice,
    IAudioControl,
    IVideoInputSyncDevice,
    ISerialDevice
{
    private const int RxTimeoutLength = 3000;
    private const int PollTime = 15000;
    private const uint VideoOutputNumber = 1;
    private const uint MicNumber = 0;
    private const string IdRx = @"~(?<id>\d{2})@ OK\r\n";
    private const string RouteRx = @"~(?<id>\d{2})@ROUTE (?<layer>\d+),(?<output>\d+),(?<input>\d)+";
    private const string FreezeRx = @"~(?<id>\d{2})@VFRZ (?<output>\d+),(?<flag>\d)";
    private const string VmuteRx = @"~(?<id>\d{2})@VMUTE (?<output>\d+),(?<flag>\d)";
    private const string AmuteRx = @"~(?<id>\d{2})@MUTE (?<output>\d+),(?<state>\d)";
    private const string AlevelRx = @"~(?<id>\d{2})@AUD-LVL (?<mode>\d+),(?<index>\d+),(?<level>\d+)";
    private const string MiclevelRx = @"~(?<id>\d{2})@MIC-GAIN (?<micId>\d+),(?<level>\d+)";
    private const string VideoSyncRx = @"~(?<id>\d{2})@SIGNAL (?<input>\d+),(?<status>\d)";
    private const string ErrRx = @"~(?<id>\d{2})@ERR (?<err>\d+)";
    private readonly Dictionary<string, Action<string>> _supportedResponses;
    private readonly Queue<string> _cmdQueue;
    private readonly List<KramerAvChannel> _avOutputs;
    private readonly List<KramerAvChannel> _avInputs;
    private readonly List<KramerAvChannel> _mics;
    private ISerialPort? _serialPort;
    private CTimer? _rxTimer;
    private CTimer? _pollTimer;
    private bool _disposed;
    private bool _sending;

    private static readonly string[] ErrCodes =
    [
        "P3K_NO_ERROR",
        "ERR_PROTOCOL_SYNTAX",
        "ERR_COMMAND_NOT_AVAILABLE",
        "ERR_PARAMETER_OUT_OF_RANGE",
        "ERR_UNAUTHORIZED_ACCESS",
        "ERR_INTERNAL_FW_ERROR",
        "ERR_BUSY",
        "ERR_WRONG_CRC",
        "ERR_TIMEDOUT",
        "ERR_RESERVED",
        "ERR_FW_NOT_ENOUGH_SPACE",
        "ERR_FS_NOT_ENOUGH_SPACE",
        "ERR_FS_FILE_NOT_EXISTS",
        "ERR_FS_FILE_CANT_CREATED",
        "ERR_FS_FILE_CANT_OPEN",
        "ERR_FEATURE_NOT_SUPPORTED",
        "ERR_RESERVED_2",
        "ERR_RESERVED_3",
        "ERR_RESERVED_4",
        "ERR_RESERVED_5",
        "ERR_RESERVED_6",
        "ERR_PACKET_CRC",
        "ERR_PACKET_MISSED",
        "ERR_PACKET_SIZE",
        "ERR_RESERVED_7",
        "ERR_RESERVED_8",
        "ERR_RESERVED_9",
        "ERR_RESERVED_10",
        "ERR_RESERVED_11",
        "ERR_RESERVED_12",
        "ERR_EDID_CORRUPTED",
        "ERR_NON_LISTED",
        "ERR_SAME_CRC",
        "ERR_WRONG_MODE",
        "ERR_NOT_CONFIGURED"
    ];

    /// <summary>
    /// Instantiates a new instance of <see cref="KramerAvSwitchSerial"/>.  Call Initialize() to begin control.
    /// </summary>
    public KramerAvSwitchSerial()
    {
        _supportedResponses = new Dictionary<string, Action<string>>
        {
            { IdRx, ParseIdResponse },
            { RouteRx, ParseRouteResponse },
            { FreezeRx, ParseFreezeResponse },
            { VmuteRx, ParseBlankResponse },
            { ErrRx, ParseErrorResponse },
            { AmuteRx, ParseAudioMuteRx },
            { AlevelRx, ParseAudioLevelRx },
            { MiclevelRx, ParseMicLevelRx },
            { VideoSyncRx, ParseSyncResponse }
        };
        _avOutputs = [];
        _avInputs = [];
        _mics = [];
        _cmdQueue = new Queue<string>();

        Manufacturer = "Kramer";
        Model = "VP-440X";
    }

    ~KramerAvSwitchSerial()
    {
        Dispose(false);
    }

    /// <inheritdoc/>
    public event EventHandler<GenericDualEventArgs<string, uint>>? VideoRouteChanged;

    /// <inheritdoc/>
    public event EventHandler<GenericSingleEventArgs<string>>? VideoBlankChanged;

    /// <inheritdoc/>
    public event EventHandler<GenericSingleEventArgs<string>>? VideoFreezeChanged;

    /// <inheritdoc/>
    public event EventHandler<GenericDualEventArgs<string, string>>? AudioOutputMuteChanged;

    /// <inheritdoc/>
    public event EventHandler<GenericDualEventArgs<string, string>>? AudioOutputLevelChanged;

    /// <inheritdoc/>
    public event EventHandler<GenericDualEventArgs<string, string>>? AudioInputMuteChanged;

    /// <inheritdoc/>
    public event EventHandler<GenericDualEventArgs<string, string>>? AudioInputLevelChanged;

    /// <inheritdoc/>
    public event EventHandler<GenericSingleEventArgs<uint>>? VideoInputSyncStateChanged;

    /// <inheritdoc/>
    public bool FreezeState
    {
        get
        {
            var found = _avOutputs.Find(x => x.Number == 1);
            if (found == null)
            {
                Logger.Warn(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Avr,
                    Id,
                    $"FreezeState - could not find an output channel.");
                return false;
            }

            return found.VideoFreeze;
        }
    }

    /// <inheritdoc/>
    public bool BlankState
    {
        get
        {
            var found = _avOutputs.Find(x => x.Number == 1);
            if (found == null)
            {
                Logger.Warn(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Avr,
                    Id,
                    $"BlankState - could not find an output channel.");
                return false;
            }

            return found.VideoMute;
        }
    }

    /// <summary>
    /// Gets the ID of the Kramer device as it is defined on the hardware as of the last query response.
    /// </summary>
    public short DeviceId { get; private set; }

    /// <inheritdoc/>
    public IEnumerable<string> GetAudioPresetIds()
    {
        return new List<string>();
    }

    /// <inheritdoc/>
    public IEnumerable<string> GetAudioInputIds()
    {
        return _mics.Select(x => x.Id).ToList();
    }

    /// <inheritdoc/>
    public IEnumerable<string> GetAudioOutputIds()
    {
        return _avOutputs.Select(x => x.Id).ToList();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <inheritdoc/>
    public void SetSerialControlPort(ISerialPort port)
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            Id,
            $"SetSerialControlPort() - {port.Id}");
        
        _serialPort = port;
    }

    /// <inheritdoc/>
    public void Initialize(string hostName, int port, string id, string label, int numInputs, int numOutputs)
    {
        ArgumentException.ThrowIfNullOrEmpty(id, nameof(id));
        ArgumentException.ThrowIfNullOrEmpty(label, nameof(label));
        ArgumentException.ThrowIfNullOrEmpty(hostName, nameof(hostName));

        Id = id;
        Label = label;
        
        SubscribeClient();
        _serialPort?.Enable();
        IsOnline = true;
        NotifyOnlineStatus();
    }

    /// <inheritdoc/>
    public override void Connect()
    {
        QueryState();
        if (_pollTimer == null)
        {
            _pollTimer = new CTimer(PollTimerHandler, PollTime);
        }
        else
        {
            _pollTimer.Reset(PollTime);
        }
    }

    /// <inheritdoc/>
    public override void Disconnect()
    {
        _pollTimer?.Stop();
        _pollTimer?.Dispose();
        _pollTimer = null;
    }

    /// <inheritdoc/>
    public uint GetCurrentVideoSource(uint output)
    {
        var found = _avOutputs.Find(x => x.Number == output);
        if (found == null)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"GetCurrentVideoSource - could not find an output channel {output}.");
            return 0;
        }

        return found.CurrentSource;
    }

    /// <inheritdoc/>
    public void RouteVideo(uint source, uint output)
    {
        _cmdQueue.Enqueue($"#ROUTE 1,{output},{source}\r\n");
        TrySend();
    }

    /// <inheritdoc/>
    public void ClearVideoRoute(uint output)
    {
    }

    /// <inheritdoc/>
    public bool QueryVideoInputSyncState(uint input)
    {
        var found = _avInputs.Find(x => x.Number == input);
        return found?.SyncStatus ?? false;
    }

    /// <inheritdoc/>
    public void VideoBlankOn()
    {
        if (IsOnline)
        {
            _cmdQueue.Enqueue($"#VMUTE {VideoOutputNumber},1\r\n");
            TrySend();
        }
    }

    /// <inheritdoc/>
    public void VideoBlankOff()
    {
        if (IsOnline)
        {
            _cmdQueue.Enqueue($"#VMUTE {VideoOutputNumber},0\r\n");
            TrySend();
        }
    }

    /// <inheritdoc/>
    public void FreezeOn()
    {
        if (IsOnline)
        {
            _cmdQueue.Enqueue($"#VFRZ {VideoOutputNumber},1\r\n");
            TrySend();
        }
    }

    /// <inheritdoc/>
    public void FreezeOff()
    {
        if (IsOnline)
        {
            _cmdQueue.Enqueue($"#VFRZ {VideoOutputNumber},0\r\n");
            TrySend();
        }
    }

    /// <summary>
    /// Interface feature not suported.
    /// </summary>
    /// <param name="id">unused</param>
    public void RecallAudioPreset(string id)
    {
    }

    /// <inheritdoc/>
    public void AddInputChannel(string id, string levelTag, string muteTag, int bankIndex, int levelMax, int levelMin,
        int routerIndex, List<string> _)
    {
        ArgumentException.ThrowIfNullOrEmpty(id, nameof(id));

        // Check to see if there already is an input channel with the given index. If so, change the ID to match
        // what is expected by the using application.
        var existing = _mics.Find(x => x.Number == bankIndex);
        if (existing == null)
        {
            Logger.Debug(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"Adding new channel: {id}");
            _mics.Add(new KramerAvChannel()
            {
                Id = id,
                Number = (uint)bankIndex,
                VideoFreeze = false,
                VideoMute = false,
                AudioLevel = 0,
                AudioMute = false,
                UnmutedLevel = 0,
                CurrentSource = 0
            });
        }
        else
        {
            existing.Id = id;
        }
    }

    /// <inheritdoc/>
    public void AddOutputChannel(string id, string levelTag, string muteTag, string routerTag, int bankIndex,
        int levelMax, int levelMin, int routerIndex, List<string> _)
    {
        ArgumentException.ThrowIfNullOrEmpty(id, nameof(id));

        // Check to see if there already is an output channel with the given index. If so, change the ID to match
        // what is expected by the using application.
        var existing = _avOutputs.FirstOrDefault(x => x.Number == bankIndex);
        if (existing == null)
        {
            _avOutputs.Add(new KramerAvChannel()
            {
                Id = id,
                Number = (uint)bankIndex,
                VideoFreeze = false,
                VideoMute = false,
                AudioLevel = 0,
                AudioMute = false,
                UnmutedLevel = 0,
                CurrentSource = 0
            });
        }
        else
        {
            existing.Id = id;
        }
    }

    /// <summary>
    /// Interface method not supported by this device.
    /// </summary>
    public void AddPreset(string id, string bank, int index)
    {
        Logger.Warn(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            Id,
            "Presets not supported by this device.");
    }

    /// <inheritdoc/>
    public void SetAudioOutputLevel(string id, int level)
    {
        var found = FindOrCreateOutput(VideoOutputNumber);
        var newVal = level;
        newVal = newVal switch
        {
            < 0 => 0,
            > 100 => 100,
            _ => newVal
        };

        var cmd = $"#AUD-LVL {1},{found.Number - 1},{newVal}\r\n";
        _cmdQueue.Enqueue(cmd);
        TrySend();
    }

    /// <inheritdoc/>
    public int GetAudioOutputLevel(string id)
    {
        var found = _avOutputs.Find(x => x.Number == 1);
        if (found == null)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"GetAudioOutputLevel() - could not find an output channel: {id}");
            return 0;
        }

        return found.AudioLevel;
    }

    /// <inheritdoc/>
    public bool GetAudioOutputMute(string id)
    {
        var found = _avOutputs.Find(x => x.Id == id);
        if (found == null)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"GetAudioOutputMute() - could not find an output channel: {id}");
            return false;
        }

        return found.AudioMute;
    }

    /// <inheritdoc/>
    public void SetAudioOutputMute(string id, bool state)
    {
        var found = _avOutputs.FirstOrDefault(x => x.Id == id);
        if (found == null)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"SetAudioOutputMute - could not find an output channel: {id}");
            return;
        }

        var newState = state ? 1 : 0;
        var cmd = $"#MUTE {found.Number},{newState}\r\n";
        _cmdQueue.Enqueue(cmd);
        TrySend();
    }

    /// <inheritdoc/>
    public void SetAudioInputLevel(string id, int level)
    {
        var found = _mics.FirstOrDefault(x => x.Id == id);
        if (found == null)
        {
            
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"SetAudioInputLevel() -  could not find an input channel: {id}");
            
            return;
        }
        
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            Id,
            $"SetAudioInputLevel() - Channel {found.Id} and bank {found.Number} found.");

        //int newVal = level;
        var newVal = level switch
        {
            < 0 => 0,
            > 100 => 100,
            _ => level
        };

        var cmd = $"#MIC-GAIN {found.Number},{newVal}\r\n";
        _cmdQueue.Enqueue(cmd);
        TrySend();
    }

    /// <inheritdoc/>
    public void SetAudioInputMute(string id, bool state)
    {
        var found = _mics.FirstOrDefault(x => x.Id == id);
        if (found == null)
        {
            Logger.Warn(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"SetAudioInputMute() - unable to  find an audio input channel: {id}");
            
            return;
        }

        if (found.AudioMute == state)
        {
            return;
        }

        // The Kramer P3000 doesn't have an explicit mic mute so we have to set the level to 0 and save the
        // current level for when the channel is unmuted.
        if (state)
        {
            found.UnmutedLevel = found.AudioLevel;
            _cmdQueue.Enqueue($"#MIC-GAIN {found.Number},0\r\n");
        }
        else
        {
            _cmdQueue.Enqueue($"#MIC-GAIN {found.Number},{found.UnmutedLevel}\r\n");
        }

        TrySend();
    }

    /// <inheritdoc/>
    public int GetAudioInputLevel(string id)
    {
        var found = _mics.Find(x => x.Id == id);
        if (found == null)
        {
            Logger.Warn(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"AudioInputLevel() - unable to  find a mic channel with id: {id}");
            
            return 0;
        }

        return found.AudioLevel;
    }

    /// <inheritdoc/>
    public bool GetAudioInputMute(string id)
    {
        var found = _mics.Find(x => x.Id == id);
        if (found == null)
        {
            Logger.Warn(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"GetAudioInputMute() - unable to  find a mic channel with id: {id}");
            
            return false;
        }

        return found.AudioMute;
    }

    private void Dispose(bool disposing)
    {
        if (_disposed) return;
        if (disposing)
        {
            _pollTimer?.Dispose();
            _rxTimer?.Dispose();
            UnsubscribeClient();
            _serialPort?.Disable();
        }

        _disposed = true;
    }

    private void QueryState()
    {
        var found = FindOrCreateOutput(VideoOutputNumber);
        _cmdQueue.Enqueue($"#ROUTE? 1,{found.Number}\r\n");
        _cmdQueue.Enqueue($"#VMUTE? {found.Number}\r\n");
        _cmdQueue.Enqueue($"#VFRZ? {found.Number}\r\n");
        _cmdQueue.Enqueue($"#MUTE? {found.Number}\r\n");
        _cmdQueue.Enqueue($"#AUD-LVL? 1,{found.Number - 1}\r\n");

        for (uint i = 1; i <= 4; i++)
        {
            _cmdQueue.Enqueue($"#SIGNAL? {i}\r\n");
        }

        found = FindOrCreateMic(MicNumber);
        _cmdQueue.Enqueue($"#MIC-GAIN? {found.Number}\r\n");
        TrySend();
    }

    private void RxTimeoutHandler(object? callbackObject)
    {
        if (_cmdQueue.Count > 0)
        {
            var command = _cmdQueue.Dequeue();
            Logger.Warn(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"RxTimeoutHandler() - no response to command {command}");
        }

        _sending = false;
        IsOnline = false;
        NotifyOnlineStatus();
        TrySend();
    }

    private void PollTimerHandler(object? _)
    {
        if (!_sending)
        {
            var found = FindOrCreateInput(VideoOutputNumber);
            _cmdQueue.Enqueue($"#ROUTE? 1,{found.Number}\r\n");
            for (uint i = 1; i <= 4; i++)
            {
                _cmdQueue.Enqueue($"#SIGNAL? {i}\r\n");
            }

            TrySend();
        }

        if (_pollTimer != null && !_disposed)
        {
            _pollTimer.Reset(PollTime);
        }
    }

    private void TrySend()
    {
        if (_sending || _cmdQueue.Count <= 0) return;
        
        _sending = true;
        _serialPort?.Send(_cmdQueue.Dequeue());

        if (_rxTimer == null)
        {
            _rxTimer = new CTimer(RxTimeoutHandler, RxTimeoutLength);
        }
        else
        {
            _rxTimer.Reset(RxTimeoutLength);
        }
    }

    private void ClientStringReceived(object? sender, GenericSingleEventArgs<string> e)
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            Id,
            $"ClientStringReceived() - {e.Arg}");
        
        _rxTimer?.Stop();

        if (!IsOnline)
        {
            IsOnline = true;
            NotifyOnlineStatus();
        }
        
        _sending = false;

        try
        {
            foreach (var kvp in _supportedResponses)
            {
                if (Regex.IsMatch(e.Arg, kvp.Key))
                {
                    kvp.Value.Invoke(e.Arg);
                }
            }
        }
        catch (Exception exception)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"ClientStringReceived() - {exception.Message}");
        }

        TrySend();
    }
    
    // Internal helpers
    private void ParseIdResponse(string response)
    {
        try
        {
            Match match = Regex.Match(response, IdRx);
            DeviceId = short.Parse(match.Groups["id"].Value);
        }
        catch (Exception e)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"ParseIdResponse() - {e.Message}");
        }
    }

    private void ParseRouteResponse(string response)
    {
        try
        {
            Match match = Regex.Match(response, RouteRx);
            uint output = uint.Parse(match.Groups["output"].Value);
            uint input = uint.Parse(match.Groups["input"].Value);

            KramerAvChannel channel = FindOrCreateOutput(output);
            channel.CurrentSource = input;

            var temp = VideoRouteChanged;
            temp?.Invoke(this, new GenericDualEventArgs<string, uint>(Id, output));
        }
        catch (Exception ex)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"ParseRouteResponse() - {ex.Message}");
        }
    }

    private void ParseFreezeResponse(string response)
    {
        try
        {
            Match match = Regex.Match(response, FreezeRx);
            uint output = uint.Parse(match.Groups["output"].Value);
            uint state = uint.Parse(match.Groups["flag"].Value);

            KramerAvChannel channel = FindOrCreateOutput(output);
            channel.VideoFreeze = state != 0;

            var temp = VideoFreezeChanged;
            temp?.Invoke(this, new GenericSingleEventArgs<string>(Id));
        }
        catch (Exception e)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"ParseFreezeResponse() - {e.Message}");
        }
    }

    private void ParseBlankResponse(string response)
    {
        try
        {
            Match match = Regex.Match(response, VmuteRx);
            uint output = uint.Parse(match.Groups["output"].Value);
            uint state = uint.Parse(match.Groups["flag"].Value);

            KramerAvChannel channel = FindOrCreateOutput(output);
            channel.VideoMute = (state == 1);

            var temp = VideoBlankChanged;
            temp?.Invoke(this, new GenericSingleEventArgs<string>(Id));
        }
        catch (Exception e)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"ParseBlankResponse() - {e.Message}");
        }
    }

    private void ParseErrorResponse(string response)
    {
        try
        {
            short errCode = short.Parse(Regex.Match(response, ErrRx).Groups["err"].Value);
            if (errCode >= 0 && errCode < ErrCodes.Length)
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Avr,
                    Id,
                    $"ParseErrorResponse() - error response received: {ErrCodes[errCode]}");
            }
            else
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Avr,
                    Id,
                    $"ParseErrorResponse() - unknown code received: {ErrCodes[errCode]}");
            }
        }
        catch (Exception e)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"ParseErrorResponse() - unknown code received: {e.Message}");
        }
    }

    private void ParseAudioMuteRx(string response)
    {
        try
        {
            Match match = Regex.Match(response, AmuteRx);
            uint output = uint.Parse(match.Groups["output"].Value);
            uint state = uint.Parse(match.Groups["state"].Value);

            KramerAvChannel channel = FindOrCreateOutput(output);
            channel.AudioMute = (state == 1);

            var temp = AudioOutputMuteChanged;
            temp?.Invoke(this, new GenericDualEventArgs<string, string>(Id, channel.Id));
        }
        catch (Exception e)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"ParseAudioMuteRx() - {e.Message}");
        }
    }

    private void ParseAudioLevelRx(string response)
    {
        try
        {
            Match match = Regex.Match(response, AlevelRx);
            uint mode = uint.Parse(match.Groups["mode"].Value);
            uint index = uint.Parse(match.Groups["index"].Value);
            int level = int.Parse(match.Groups["level"].Value);

            if (mode == 1)
            {
                // level change is on an output channel
                KramerAvChannel channel = FindOrCreateOutput(index + 1);
                channel.AudioLevel = level;

                var temp = AudioOutputLevelChanged;
                temp?.Invoke(this, new GenericDualEventArgs<string, string>(Id, channel.Id));
            }
            else
            {
                // level change is an input
                KramerAvChannel input = FindOrCreateInput(index);
                input.AudioLevel = level;

                var temp = AudioInputLevelChanged;
                temp?.Invoke(this, new GenericDualEventArgs<string, string>(Id, Id));
            }
        }
        catch (Exception e)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"ParseAudioLevelRx() - {e.Message}");
        }
    }

    private void ParseMicLevelRx(string response)
    {
        try
        {
            Match match = Regex.Match(response, MiclevelRx);
            uint index = uint.Parse(match.Groups["micId"].Value);
            int level = int.Parse(match.Groups["level"].Value);

            KramerAvChannel mic = FindOrCreateMic(index);
            mic.AudioLevel = level;
            var temp = AudioInputLevelChanged;
            temp?.Invoke(this, new GenericDualEventArgs<string, string>(Id, mic.Id));

            bool muted = level < 1;
            if (muted != mic.AudioMute)
            {
                mic.AudioMute = muted;
                temp = AudioInputMuteChanged;
                temp?.Invoke(this, new GenericDualEventArgs<string, string>(Id, mic.Id));
            }
        }
        catch (Exception ex)
        {
            ErrorLog.Exception("KramerAvSwitchSerial.ParseMicLevelRx()", ex);
        }
    }

    private void ParseSyncResponse(string response)
    {
        try
        {
            var match = Regex.Match(response, VideoSyncRx);
            var input = uint.Parse(match.Groups["input"].Value);
            var status = uint.Parse(match.Groups["status"].Value);

            var channel = FindOrCreateInput(input);
            channel.SyncStatus = status > 0;

            var temp = VideoInputSyncStateChanged;
            temp?.Invoke(this, new GenericSingleEventArgs<uint>(input));
        }
        catch (Exception e)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"ParseSyncResponse() - {e.Message}");
        }
    }

    private void UnsubscribeClient()
    {
        if (_serialPort == null) return;
        _serialPort.StringDataReceived -= ClientStringReceived;
    }

    private void SubscribeClient()
    {
        if (_serialPort == null)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                "SubscribeClient() - internal serial port has not been set.");
            return;
        }
        
        _serialPort.StringDataReceived += ClientStringReceived;
    }

    private KramerAvChannel FindOrCreateOutput(uint number)
    {
        var found = _avOutputs.Find(x => x.Number == number);
        if (found == null)
        {
            var newChannel = new KramerAvChannel()
            {
                Id = "OUT" + number,
                Number = number,
                VideoFreeze = false,
                VideoMute = false,
                AudioLevel = 0,
                AudioMute = false,
                CurrentSource = 0,
            };

            _avOutputs.Add(newChannel);
            return newChannel;
        }

        return found;
    }

    private KramerAvChannel FindOrCreateInput(uint number)
    {
        var found = _avInputs.Find(x => x.Number == number);
        if (found == null)
        {
            var newChannel = new KramerAvChannel()
            {
                Id = "INPUT" + number,
                Number = number,
                VideoFreeze = false,
                VideoMute = false,
                AudioLevel = 0,
                AudioMute = false,
                CurrentSource = 0
            };

            _avInputs.Add(newChannel);
            return newChannel;
        }

        return found;
    }

    private KramerAvChannel FindOrCreateMic(uint number)
    {
        var found = _mics.Find(x => x.Number == number);
        if (found == null)
        {
            var newChannel = new KramerAvChannel()
            {
                Id = "MIC" + number,
                Number = number,
                VideoFreeze = false,
                VideoMute = false,
                AudioLevel = 0,
                AudioMute = false,
                CurrentSource = 0
            };

            _mics.Add(newChannel);
            return newChannel;
        }

        return found;
    }
}