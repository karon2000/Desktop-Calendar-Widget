using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopCalendarWidget.PoC.Infrastructure;

[Flags]
public enum ModifierCombo
{
    None = 0,
    Ctrl = 1,
    Alt = 2,
    Shift = 4,
    Win = 8,
}

public sealed class SavedPlacement
{
    public string MonitorDevice { get; set; } = "";
    /// <summary>모니터 왼쪽 위 기준 상대 위치 (물리 픽셀)</summary>
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public uint Dpi { get; set; } = 96;
}

public sealed class PocSettings
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ModifierCombo Modifier { get; set; } = ModifierCombo.Ctrl | ModifierCombo.Alt;

    public double BackgroundOpacity { get; set; } = 0.55;

    public SavedPlacement? Placement { get; set; }

    /// <summary>점검표 체크 상태 (항목 키 → 결과)</summary>
    public Dictionary<string, string> Checklist { get; set; } = new();

    private static string FilePath => Path.Combine(AppPaths.DataDirectory, "poc-settings.json");

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static PocSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<PocSettings>(File.ReadAllText(FilePath), Options) ?? new PocSettings();
        }
        catch (Exception ex)
        {
            PocLog.Error("설정 읽기 실패, 기본값 사용", ex);
        }
        return new PocSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDirectory);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Options));
        }
        catch (Exception ex)
        {
            PocLog.Error("설정 저장 실패", ex);
        }
    }
}
