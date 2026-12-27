using System.Globalization;
using System.Xml;

namespace StandbyLens;

internal sealed record BatteryPack(uint Design, uint Full)
{
    public double Ratio => 100.0 * Full / Design;
}

internal static class BatteryReport
{
    public const int MaxBytes = 8 * 1024 * 1024;

    // Only read /BatteryReport/Batteries/Battery/{DesignCapacity,FullChargeCapacity}.
    // Skip unrelated values including serials and host names. Never render the source XML.
    internal static BatteryPack[] Read(Stream stream)
    {
        if (!stream.CanSeek || stream.Length is <= 0 or > MaxBytes)
            throw new InvalidDataException("Choose a local XML report of 8 MB or less.");
        using var reader = XmlReader.Create(stream, SafeXml.Settings(MaxBytes));
        var packs = new List<BatteryPack>();
        var path = new string[65];
        uint? design = null, full = null;
        bool inBattery = false;
        while (reader.Read())
        {
            if (reader.Depth > 64) throw new InvalidDataException("The XML is nested too deeply.");
            if (reader.NodeType == XmlNodeType.Element)
            {
                path[reader.Depth] = reader.LocalName;
                if (reader.Depth == 0 && reader.LocalName != "BatteryReport")
                    throw new InvalidDataException("Expected powercfg battery report XML. SleepStudy and HTML are different formats.");
                if (reader.Depth == 2 && path[1] == "Batteries" && path[2] == "Battery")
                {
                    if (reader.IsEmptyElement) throw new InvalidDataException("The report contains an empty battery entry.");
                    inBattery = true;
                    design = full = null;
                }
            }
            if (inBattery && reader.Depth == 4 && reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA &&
                path[3] is "DesignCapacity" or "FullChargeCapacity")
            {
                if (!uint.TryParse(reader.Value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out uint amount) ||
                    amount is 0 or uint.MaxValue)
                    throw new InvalidDataException("A capacity is missing or unknown.");
                ref var field = ref (path[3] == "DesignCapacity" ? ref design : ref full);
                if (field.HasValue) throw new InvalidDataException("Duplicate capacity fields are ambiguous.");
                field = amount;
            }
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == 2 && inBattery)
            {
                inBattery = false;
                if (design is null || full is null || packs.Count >= 16)
                    throw new InvalidDataException("Expected a design and full charge capacity for each battery.");
                packs.Add(new(design.Value, full.Value));
            }
        }
        if (packs.Count == 0) throw new InvalidDataException("No supported battery entries were found.");
        return [.. packs];
    }
}
