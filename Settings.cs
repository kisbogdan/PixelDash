using System.Text.Json;
using System.Text.Json.Serialization;

namespace PixelDash;

/// <summary>Megjegyzett beállítások: %LOCALAPPDATA%\PixelDash\settings.json.</summary>
public sealed class Settings
{
    public TopItem Top { get; set; } = TopItem.Clock;
    public DashMetric[] Rows { get; set; } = DashMetrics.Default;
    public int Brightness { get; set; } = 60;
    public LedEffect LedEffect { get; set; } = LedEffect.Thermal;

    static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PixelDash", "settings.json");

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }, // olvasható: "CpuTemp", nem 3
    };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Json) ?? new();
                // pontosan 4 sor kell; ami hiányzik, az alapértelmezettből jön
                s.Rows = Enumerable.Range(0, 4)
                    .Select(i => s.Rows is { } r && i < r.Length ? r[i] : DashMetrics.Default[i])
                    // a ventilátor nem olvasható a Steam Machine-en: helyette az alapértelmezett
                    .Select((m, i) => m == DashMetric.Fan ? DashMetrics.Default[i] : m).ToArray();
                return s;
            }
        }
        catch (Exception ex)
        {
            Log.Write("Beállítások betöltése sikertelen, alapértelmezettek: " + ex.Message);
        }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch (Exception ex)
        {
            Log.Write("Beállítások mentése sikertelen: " + ex.Message);
        }
    }
}
