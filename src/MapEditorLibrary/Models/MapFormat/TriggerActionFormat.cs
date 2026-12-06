using System.Globalization;

namespace MapEditorLibrary.Models.MapFormat;

/// <summary>Reads the fixed-width action records shared by TS, RA2 and YR sections.</summary>
public static class TriggerActionFormat
{
    public const int ParameterCount = 7;
    public const int FieldCount = ParameterCount + 1;

    public static (int Id, string[] Parameters)? Parse(string[] fields, int startIndex)
    {
        if (startIndex < 0 || startIndex > fields.Length - FieldCount)
            return null;

        int id = int.Parse(fields[startIndex], CultureInfo.InvariantCulture);

        return (id, fields[(startIndex + 1)..(startIndex + FieldCount)]);
    }
}
