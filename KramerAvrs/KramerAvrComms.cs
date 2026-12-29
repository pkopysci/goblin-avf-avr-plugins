using System.Text;

namespace KramerAvrs;

internal static class KramerAvrComms
{
    public const string SierraHeader = "**";
    public const string SierraFooter = "!!";
    public const char SierraDelimiterChar = '\r';
    
    public const char SierraRouteAllLevel = 'Y';
    public const char SierraRouteSpecificLevel = 'X';
    public const char SierraStatusQuery = 'S';
    public const char SierraSubscribeEvents = 'U';

    public const string ErrorResponsePattern = @"\*\* ERROR *(?<data>.+) *!!\r*";
    public const string CommandResponsePattern = @"(?<command>\w)(?<output>\d+),(?<input>\d+),*(?<level>\d+)*";
    public enum AspenRoutingLevels
    {
        AllLevels = 0,
        Video = 1,
        AudioLeft = 2,
        AudioRight = 3
    }

    public enum AspenUpdateSubLevels
    {
        None = 0,
        OnXChangeOnly = 1,
        OnXChangeAndCommand = 2,
        OnVChangeOnly = 3,
        OnVChangeAndCommand = 4
    }

    public static string ParseByteResponse(byte[] response)
    {
        return Encoding.GetEncoding("ISO-8859-1").GetString(response);
    }
    
    public static byte[] CreateMakeRouteCommand(uint input, uint output)
    {
        var command = $"{SierraHeader}{SierraRouteAllLevel}{output},{input}{SierraFooter}";
        return Encoding.GetEncoding("ISO-8859-1").GetBytes(command);
    }

    public static byte[] CreateSubscribeCommand(AspenUpdateSubLevels subLevel)
    {
        var command = $"{SierraHeader}{SierraSubscribeEvents}{(int)subLevel}{SierraFooter}";
        return Encoding.GetEncoding("ISO-8859-1").GetBytes(command);
    }

    public static byte[] CreateRouteSpecificLevelCommand(uint input, uint output, AspenRoutingLevels level)
    {
        var command = $"{SierraHeader}{SierraRouteSpecificLevel}{output},{input},{(int)level}{SierraFooter}";
        return Encoding.GetEncoding("ISO-8859-1").GetBytes(command);
    }

    public static byte[] CreateStatusQueryCommand()
    {
        var command = $"{SierraHeader}{SierraStatusQuery}{SierraFooter}";
        return Encoding.GetEncoding("ISO-8859-1").GetBytes(command);
    }
}