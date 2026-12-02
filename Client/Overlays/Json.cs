using System.Globalization;
using System.Text;

namespace SatelliteOverlay.Client.Overlays;

/// <summary>The bits of JSON the mod writes by hand for its pages.</summary>
internal static class Json
{
    /// <summary>The text as a JSON string, quotes included.</summary>
    internal static string String(string text)
    {
        text ??= "";
        var json = new StringBuilder(text.Length + 2).Append('"');
        foreach (char c in text)
        {
            if (c == '"' || c == '\\')
                json.Append('\\').Append(c);
            else if (c < ' ')
                json.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
            else
                json.Append(c);
        }

        return json.Append('"').ToString();
    }
}
