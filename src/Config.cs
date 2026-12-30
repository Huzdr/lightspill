using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Lightspill;

enum LightMode { Screen, Static, Breathing, Rainbow }
enum LampBack { Strip, Color, Own } // задня підсвітка лампи: як стрічка, окремий колір, не чіпати
enum Corner { BottomLeft, TopLeft, TopRight, BottomRight }

/// Чернетка налаштувань для вікна. Рушій отримує лише незмінні копії через Snapshot().
sealed class Config : INotifyPropertyChanged
{
    public string Port { get; set; } = "";
    public int Baud { get; set; } = 115200;
    public string ColorOrder { get; set; } = "RGB";

    public int Left { get; set; } = 10;
    public int Top { get; set; } = 20;
    public int Right { get; set; } = 10;
    public int Bottom { get; set; }
    public Corner Start { get; set; } = Corner.BottomLeft; // кут екрана, де починається стрічка
    public bool Reverse { get; set; }                      // true: стрічка йде проти годинникової стрілки
    public int Offset { get; set; }                        // зсув першого діода вздовж стрічки

    public bool Enabled { get; set; } = true;
    public LightMode Mode { get; set; } = LightMode.Screen;
    public string Color { get; set; } = "#FF8C28";
    public float Speed { get; set; } = 1;
    public float Brightness { get; set; } = 1;
    public float Boost { get; set; } = 25; // у скільки разів яскравішають найтемніші кольори екрана; 1 — без змін

    public string Monitor { get; set; } = ""; // "" — основний
    public float Depth { get; set; } = 0.05f; // частка екрана, з якої береться колір
    public float SmoothingMs { get; set; } = 60;
    public float Gamma { get; set; } = 2.2f;
    public int Fps { get; set; } = 50;

    public bool Lamp { get; set; } // підключатися до лампи Yeelight
    public LampBack LampBack { get; set; } = LampBack.Strip;
    public string LampColor { get; set; } = "#FF8C28";
    public float LampBrightness { get; set; } = 1;

    public string Language { get; set; } = ""; // "" — як у Windows, "uk", "en"

    [JsonIgnore] public int Count => Left + Top + Right + Bottom;

    public event PropertyChangedEventHandler? PropertyChanged;
    /// Перемалювати всі прив'язки після зміни не з вікна.
    public void Refresh() => PropertyChanged?.Invoke(this, new(""));

    public Config Snapshot()
    {
        var c = (Config)MemberwiseClone();
        c.PropertyChanged = null;
        c.Normalize();
        return c;
    }

    public void Normalize()
    {
        Left = Math.Clamp(Left, 0, 500);
        Top = Math.Clamp(Top, 0, 500);
        Right = Math.Clamp(Right, 0, 500);
        Bottom = Math.Clamp(Bottom, 0, 500);
        Offset = Math.Clamp(Offset, -Count, Count);
        Baud = Math.Clamp(Baud, 9600, 4_000_000);
        Fps = Math.Clamp(Fps, 5, 120);
        Speed = Math.Clamp(Speed, 0.1f, 10);
        Brightness = Math.Clamp(Brightness, 0, 1);
        Boost = Math.Clamp(Boost, 1, 50);
        LampBrightness = Math.Clamp(LampBrightness, 0, 1);
        Depth = Math.Clamp(Depth, 0.01f, 0.5f);
        SmoothingMs = Math.Clamp(SmoothingMs, 0, 2000);
        Gamma = Math.Clamp(Gamma, 0.5f, 4);
        Port ??= ""; Monitor ??= ""; Language ??= "";
        Color = Hex(Color); LampColor = Hex(LampColor);
        if (ColorOrder is not { Length: 3 } || !"RGB".All(ColorOrder.Contains)) ColorOrder = "RGB";
    }

    static string Hex(string? s) => s != null && Regex.IsMatch(s, "^#[0-9A-Fa-f]{6}$") ? s : "#FF8C28";

    static readonly JsonSerializerOptions Opt = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    public static string FilePath { get; set; } = Path.Combine(AppContext.BaseDirectory, "config.json");

    public static Config Load()
    {
        if (!File.Exists(FilePath)) return new Config();
        var c = JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath), Opt) ?? new Config();
        c.Normalize();
        return c;
    }

    public void Save()
    {
        // через тимчасовий файл, щоб збій посеред запису не зіпсував налаштування
        File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(Snapshot(), Opt));
        File.Move(FilePath + ".tmp", FilePath, true);
    }
}
