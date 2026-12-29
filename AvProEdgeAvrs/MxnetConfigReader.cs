using System.Text;
using goblin_tools.FileOps;
using goblin_tools.Logging;
using goblin_tools.Logging.LoggingTypes;
using Newtonsoft.Json;
using Directory = Crestron.SimplSharp.CrestronIO.Directory;
using StreamReader = Crestron.SimplSharp.CrestronIO.StreamReader;

namespace AvProEdgeAvrs;

internal static class MxnetConfigReader
{
    public static MxnetConfig? TryReadConfig(string deviceId)
    {
        try
        {
            var userDir = DirectoryHelper.GetUserFolder();
            var configFormat = $"mxnet_config_device_id_{deviceId}.json";
            var path = Directory
                .GetFiles(userDir, configFormat)
                .FirstOrDefault(file => file.EndsWith(".json"));

            if (string.IsNullOrEmpty(path))
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Avr,
                    nameof(MxnetConfigReader),
                    $"TryReadConfig({deviceId}) - no file found with matching id.");

                return null;
            }

            var data = ReadAllLines(path);
            if (string.IsNullOrEmpty(data))
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Avr,
                    nameof(MxnetConfigReader),
                    $"TryReadConfig({deviceId}) - unable to read data from {path}");
                return null;
            }

            return JsonConvert.DeserializeObject<MxnetConfig>(data);
        }
        catch (Exception e)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                nameof(MxnetConfigReader),
                e);
            return null;
        }
    }

    private static string ReadAllLines(string path)
    {
        try
        {
            var builder = new StringBuilder();
            using (StreamReader reader = new StreamReader(path))
            {
                while (reader.ReadLine() is { } line)
                {
                    builder.Append(line);
                }
            }

            return builder.ToString();
        }
        catch (Exception e)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                nameof(MxnetConfigReader),
                e);
            return string.Empty;
        }
    }
}