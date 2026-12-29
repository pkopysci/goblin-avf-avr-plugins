using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Crestron.SimplSharpPro;
using Crestron.SimplSharpPro.DM.Streaming;
using goblin_tools.Logging;
using goblin_tools.Logging.LoggingTypes;
using NvxAvrs.DataObjects;

namespace NvxAvrs;

internal static class NvxEndpointFactory
{
    private static readonly Regex ClassTagPattern = new Regex(@"nvx-(.*)");
    private static readonly Regex IpIdTagPattern = new Regex(@"ipid-(.*)");
    private static readonly Regex InTagPattern = new Regex(@"IN-(.*)");
    private static readonly Regex OutTagPattern = new Regex(@"OUT-(.*)");

    /// <summary>
    /// Uses reflection to instantiate a Crestron NVX endpoint.
    /// This builder does not register the device.
    /// </summary>
    /// <param name="ipId">The IP-ID used for connecting to the endpoint.</param>
    /// <param name="control">The host control system that will control the endpoint.</param>
    /// <param name="classType">The class name of the NVX device that will be created</param>
    /// <returns>the NVX endpoint control object, or a DmNvx350 if instantiation failed.</returns>
    public static DmNvxBaseClass CreateNvxBase(uint ipId, CrestronControlSystem control, string classType)
    {
        try
        {
            var asm = Assembly.Load("Crestron.SimplSharpPro.DM");
            ConstructorInfo? constructor = null;
            foreach (var type in asm.GetTypes())
            {
                if (type.Name.Equals(classType, StringComparison.InvariantCulture))
                {
                    Type[] types = [typeof(uint), typeof(CrestronControlSystem)];
                    constructor = type.GetConstructor(types);
                    break;
                }
            }

            if (constructor == null)
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Avr,
                    nameof(NvxEndpointFactory),
                    $"CreateNvxBase() - Cannot find standard constructor for NVX with IP-ID 0x{ipId:x2}. Creating default (NVX-350).");

                return new DmNvx350(ipId, control);
            }

            if (constructor.Invoke([ipId, control]) is not DmNvxBaseClass nvx)
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Avr,
                    nameof(NvxEndpointFactory),
                    $"CreateNvxBase() - failed to invoke a constructor for NVX with IP-ID 0x{ipId:x2}. Creating default (NVX-350).");
                
                return new DmNvx350(ipId, control);
            }

            return nvx;
        }
        catch (Exception e)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Avr,
                nameof(NvxEndpointFactory),
                $"CreateNvxBase() - Failed to create NVX endpoint at IP-ID 0x{ipId:x2}. {e.Message}");
            
            return new DmNvx350(ipId, control);
        }
    }

    /// <summary>
    /// Attempts to parse a collection of input or output config item tags for NVX information.
    /// returned object will have string.Empty for any unset string values and zero (0) for any unset uint values.
    /// </summary>
    /// <param name="tags">The collection of tags to parse</param>
    /// <returns>a data object contain all parsed data in their correct values.</returns>
    public static NvxTagData ParseTagData(List<string> tags)
    {
        var tagData = new NvxTagData();
        foreach (var tag in tags)
        {
            try
            {
                var match = ClassTagPattern.Match(tag);
                if (match.Success)
                {
                    tagData.ClassName = match.Groups[1].Value;
                    continue;
                }

                match = IpIdTagPattern.Match(tag);
                if (match.Success)
                {
                    tagData.NvxId = tag;
                    tagData.IpId = uint.Parse(match.Groups[1].Value, NumberStyles.HexNumber);
                    continue;
                }

                match = InTagPattern.Match(tag);
                if (match.Success)
                {
                    tagData.InputPort = uint.Parse(match.Groups[1].Value);
                    continue;
                }

                match = OutTagPattern.Match(tag);
                if (match.Success)
                {
                    tagData.OutputPort = uint.Parse(match.Groups[1].Value);
                }
            }
            catch (Exception e)
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Avr,
                    nameof(NvxEndpointFactory),
                    $"ParseTagData() - Failed to parse tag {tag}: {e.Message}");
            }
        }

        return tagData;
    }
}