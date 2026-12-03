using System.Reflection;
using System.Text.Json;

namespace DesktopCalendarWidget.Core.Settings;

/// <summary>설정 창의 "취소"(원래 값 복원)와 조작 키 충돌 안내</summary>
public static class SettingsTools
{
    /// <summary>깊은 복사 (JSON 왕복)</summary>
    public static T Clone<T>(T source) where T : class, new() =>
        JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(source)) ?? new T();

    /// <summary>
    /// source의 공개 속성 값을 target에 그대로 넣음. target 객체 자체는 바꾸지 않으므로
    /// 그 객체를 들고 있는 곳(동기화 엔진 등)도 복원된 값을 본다.
    /// </summary>
    public static void CopyInto<T>(T source, T target) where T : class
    {
        foreach (PropertyInfo p in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!p.CanRead || !p.CanWrite || p.GetIndexParameters().Length > 0) continue;
            p.SetValue(target, p.GetValue(source));
        }
    }

    /// <summary>조작 키 조합의 문제점. 문제 없으면 null.</summary>
    public static string? ModifierWarning(ModifierCombo combo) => combo switch
    {
        ModifierCombo.None => "키를 하나 이상 고르세요.",
        ModifierCombo.Ctrl => "Ctrl+클릭은 바탕화면 아이콘 여러 개 선택과 겹칩니다.",
        ModifierCombo.Shift => "Shift+클릭은 바탕화면 아이콘 범위 선택과 겹칩니다.",
        ModifierCombo.Ctrl | ModifierCombo.Shift => "Ctrl+Shift+클릭은 바탕화면 아이콘 범위 선택과 겹칩니다.",
        ModifierCombo.Alt => "Alt만 누르면 다른 프로그램의 메뉴가 활성화될 수 있습니다.",
        ModifierCombo.Win => "Win만 누르면 시작 메뉴가 열립니다.",
        _ => null,
    };
}
