using System;
using System.IO;
using System.Text.Json;
using DesktopCalendarWidget.Core.Settings;

namespace DesktopCalendarWidget.Infrastructure;

/// <summary>%AppData%\DesktopCalendarWidget\settings.json 읽기·쓰기</summary>
internal static class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static string FilePath => Path.Combine(AppPaths.DataDirectory, "settings.json");

    public static AppSettings Load()
    {
        AppSettings settings;
        try
        {
            settings = File.Exists(FilePath)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Options) ?? new AppSettings()
                : new AppSettings();
        }
        catch (Exception ex)
        {
            AppLog.Error("settings.json 읽기 실패 → 기본값 사용 (기존 파일은 .bad로 보관)", ex);
            TryBackupBadFile();
            settings = new AppSettings();
        }
        settings.Normalize();
        return settings;
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDirectory);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Options));
            File.Move(tmp, FilePath, overwrite: true); // 쓰는 도중 꺼져도 기존 파일이 깨지지 않게
        }
        catch (Exception ex)
        {
            AppLog.Error("settings.json 저장 실패", ex);
        }
    }

    private static void TryBackupBadFile()
    {
        try { File.Copy(FilePath, FilePath + ".bad", overwrite: true); } catch { /* 무시 */ }
    }
}
