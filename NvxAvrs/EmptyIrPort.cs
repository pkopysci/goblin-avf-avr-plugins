using goblin_tools.IrComs;
using goblin_tools.Logging;
using goblin_tools.Logging.LoggingTypes;

namespace NvxAvrs;

public sealed class EmptyIrPort : IIrPort
{
    public bool IsRegistered => false;

    public string Id => string.Empty;

    public bool IsEnabled => false;

    public event EventHandler? EnableStatusChanged;

    public void Disable()
    {
        Logger.Error(LogServiceTypes.Hardware, LogDeviceTypes.Avr, nameof(EmptyIrPort), $"{nameof(Disable)}() called on empty IrPort.");
    }

    public void Enable()
    {
        Logger.Error(LogServiceTypes.Hardware, LogDeviceTypes.Avr, nameof(EmptyIrPort), $"{nameof(Enable)}() called on empty IrPort.");
    }

    public void LoadIrDriver(string filePath)
    {
        Logger.Error(LogServiceTypes.Hardware, LogDeviceTypes.Avr, nameof(EmptyIrPort), $"{nameof(LoadIrDriver)}() called on empty IrPort.");
    }

    public void Register()
    {
        Logger.Error(LogServiceTypes.Hardware, LogDeviceTypes.Avr, nameof(EmptyIrPort), $"{nameof(Register)}() called on empty IrPort.");
    }

    public void Send(string command, int pulseLength)
    {
        Logger.Error(LogServiceTypes.Hardware, LogDeviceTypes.Avr, nameof(EmptyIrPort), $"{nameof(Send)}() called on empty IrPort.");
    }
}