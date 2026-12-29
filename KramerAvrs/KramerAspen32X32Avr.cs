using goblin_tools.Logging.LoggingTypes;

namespace KramerAvrs;

using System.Text.RegularExpressions;
using Crestron.SimplSharp;
using Crestron.SimplSharp.CrestronSockets;
using goblin_tools.GenericEventArgs;
using goblin_tools.Logging;
using goblin_tools.NetComs;
using GoblinHardware.AvSwitchDevices;
using GoblinHardware.BaseDevice;

public class KramerAspen32X32Avr : BaseDevice, IAvSwitcher, IDisposable
{
    private const int PollTime = 300000;
    private const uint NumIo = 32;
    
    private readonly uint[] _outputRoutes = new uint[NumIo];
    private readonly Dictionary<char, Action<Match>> _responseHandlers = [];
    
    private BasicTcpClient? _client;
    private CTimer? _pollTimer;
    private CTimer? _rxTimer;
    private bool _disposed;
    private string _hostname = string.Empty;
    private int _port;

    public KramerAspen32X32Avr()
    {
        _responseHandlers.Add(KramerAvrComms.SierraRouteAllLevel, HandleRouteAllLevelsRx);
        _responseHandlers.Add(KramerAvrComms.SierraRouteSpecificLevel, HandleRouteSpecificLevelRx);
        Model = "Aspen 32x32";
        Manufacturer = "Sierra";
    }

    ~KramerAspen32X32Avr()
    {
        Dispose(false);
    }

    public event EventHandler<GenericDualEventArgs<string, uint>>? VideoRouteChanged;

    public override bool IsOnline => _client?.Connected ?? false;

    public void Initialize(string hostName, int port, string id, string label, int numInputs, int numOutputs)
    {
        IsInitialized = false;
        _client?.Disconnect();
        _client?.Dispose();
        _hostname = hostName;
        _port = port;
        Id = id;
        Label = label;
        _client = new BasicTcpClient(_hostname, _port) { EnableReconnect = true };
        SubscribeClient();
        IsInitialized = true;
    }

    public override void Connect()
    {
        if (!CheckInitialized(nameof(Connect)) || _client is not { Connected: false }) return;
        _client.EnableReconnect = true;
        _client.Connect();
    }

    public override void Disconnect()
    {
        if (!CheckInitialized(nameof(Disconnect)) || _client is not { Connected: true }) return;
        _client.EnableReconnect = false;
        _client.Disconnect();
    }

    public uint GetCurrentVideoSource(uint output)
    {
        if (!CheckInitAndOnline(nameof(GetCurrentVideoSource))) return 0;
        if (output is > NumIo or < 1)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"GetCurrentVideoSource() - Video output {output} is out of range.");
            
            return 0;
        }

        return _outputRoutes[output - 1];
    }

    public void RouteVideo(uint source, uint output)
    {
        if (!CheckInitAndOnline(nameof(RouteVideo))) return;
        if (output > NumIo || source > NumIo)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"RouteVideo() - Video output {output} or input {source} is out of range.");
            
            return;
        }

        var command = KramerAvrComms.CreateMakeRouteCommand(source, output);
        Send(command);
    }

    public void ClearVideoRoute(uint output)
    {
        if (!CheckInitialized(nameof(ClearVideoRoute)) || !IsOnline) return;

        Logger.Warn(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Avr,
            Id,
            $"ClearVideoRoute() not supported by this device.");
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    private void Dispose(bool disposing)
    {
        if (_disposed) return;
        if (disposing)
        {
            UnsubscribeClient();
            Disconnect();
            _rxTimer?.Dispose();
            _client?.Dispose();
            _pollTimer?.Dispose();
        }

        _disposed = true;
    }

    private void SubscribeClient()
    {
        if (_client == null) return;
        _client.ConnectionFailed += ConnectFailedHandler;
        _client.ClientConnected += OnConnectCallback;
        _client.StatusChanged += OnClientStatusChanged;
        _client.RxReceived += DataReceiveHandler;
    }

    private void UnsubscribeClient()
    {
        if (_client == null) return;
        _client.ConnectionFailed -= ConnectFailedHandler;
        _client.ClientConnected -= OnConnectCallback;
        _client.StatusChanged -= OnClientStatusChanged;
        _client.RxReceived -= DataReceiveHandler;
    }

    private void OnConnectCallback(object? sender, EventArgs e)
    {
        try
        {
            NotifyOnlineStatus();
            SendSubscribeAndQueryState();
            if (_pollTimer == null)
            {
                _pollTimer = new CTimer(PollTimerHandler, PollTime);
            }
            else
            {
                _pollTimer.Reset(PollTime);
            }
        }
        catch (Exception ex)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"OnConnectCallback() - Error: {ex.Message}");
        }
    }

    private void PollTimerHandler(object? callbackObject)
    {
        if (_client is not { Connected: true }) return;
        Send(KramerAvrComms.CreateStatusQueryCommand());
        if (_pollTimer != null && !_disposed)
        {
            _pollTimer.Reset(PollTime);
        }
    }
    
    private void DataReceiveHandler(object? sender, GenericSingleEventArgs<string> genericSingleEventArgs)
    {
        _rxTimer?.Stop();
        try
        {
            var data = genericSingleEventArgs.Arg;
            var errorMatch = Regex.Match(data, KramerAvrComms.ErrorResponsePattern);
            if (errorMatch.Success)
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Avr,
                    Id,
                    $"DataReceiveHandler() - error response received: {data}");
                return;
            }

            var splitData = data.Split(' ');
            foreach (var item in splitData)
            {
                var commandResponse = Regex.Match(item, KramerAvrComms.CommandResponsePattern);
                if (commandResponse.Success &&
                    _responseHandlers.TryGetValue(commandResponse.Groups["command"].Value[0], out var handler))
                {
                    handler.Invoke(commandResponse);
                }
            }
        }
        catch (Exception e)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"DataReceiveHandler() - Error: {e.Message}");
        }
    }

    private void ConnectFailedHandler(object? sender, GenericSingleEventArgs<SocketStatus> args)
    {
        try
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"Failed to connect to client: {args.Arg}");
            
            NotifyOnlineStatus();
        }
        catch (Exception e)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"ConnectFailedHandler() - Error: {e.Message}");
        }
    }

    private void OnClientStatusChanged(object? sender, EventArgs eventArgs)
    {
        IsOnline = _client?.Connected ?? false;
        NotifyOnlineStatus();
    }

    private void SendSubscribeAndQueryState()
    {
        if (!CheckInitAndOnline(nameof(SendSubscribeAndQueryState))) return;
        var command = KramerAvrComms.CreateSubscribeCommand(KramerAvrComms.AspenUpdateSubLevels.OnXChangeAndCommand);
        _client?.Send(command);
        _client?.Send(KramerAvrComms.CreateStatusQueryCommand());
    }

    private bool CheckInitialized(string callingMethodName)
    {
        if (!IsInitialized)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"{callingMethodName}() - Call Initialize() first");
        }

        return IsInitialized;
    }

    private bool CheckInitAndOnline(string callingMethodName)
    {
        if (!CheckInitialized(callingMethodName)) return false;
        
        if (!IsOnline)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"{callingMethodName}() - Device not connected.");
            
            return false;
        }

        return true;
    }
    
    private void HandleRouteAllLevelsRx(Match data)
    {
        try
        {
            var output = uint.Parse(data.Groups["outout"].Value);
            var input = uint.Parse(data.Groups["input"].Value);
            _outputRoutes[output - 1] = input;

            var temp = VideoRouteChanged;
            temp?.Invoke(this, new GenericDualEventArgs<string, uint>(Id, output));
        }
        catch (Exception e)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"HandleRouteAllLevelsRx() - Error: {e.Message}");
        }
    }

    private void HandleRouteSpecificLevelRx(Match data)
    {
        // todo: add support for breakaway routing in future updates.
        try
        {
            var output = uint.Parse(data.Groups["output"].Value);
            var input = uint.Parse(data.Groups["input"].Value);
            _outputRoutes[output - 1] = input;
            
            var temp = VideoRouteChanged;
            temp?.Invoke(this, new GenericDualEventArgs<string, uint>(Id, output));
        }
        catch (Exception e)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                Id,
                $"HandleRouteSpecificLevelRx() - Error: {e.Message}");
        }
    }

    private void Send(byte[] data)
    {
        if (_rxTimer is null || _rxTimer.Disposed)
        {
            _rxTimer = new CTimer(RxTimeout, 5000);
        }
        else
        {
            _rxTimer.Reset(5000);
        }
        _client?.Send(data);
    }

    private void RxTimeout(object? callbackObj)
    {
        _client?.Disconnect();
        UnsubscribeClient();
        _client?.Dispose();
        _client = new BasicTcpClient(_hostname, _port)
        {
            EnableReconnect = true
        };
        SubscribeClient();
        _client.Connect();
    }
}