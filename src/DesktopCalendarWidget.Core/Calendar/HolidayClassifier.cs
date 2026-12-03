using DesktopCalendarWidget.Core.Domain;

namespace DesktopCalendarWidget.Core.Calendar;

/// <summary>
/// 구글 "대한민국의 휴일" 캘린더 일정을 공휴일/기념일로 나눈다. 위젯은 공휴일만 표시.
///
/// 구글은 일정 설명(description)의 첫 줄에 종류를 적는다:
///   공휴일 → "공휴일" (영어 계정이면 "Public holiday")
///   기념일 → "기념일" + 숨기는 방법 안내 (영어: "Observance ...")
/// 설명이 없거나 형식이 다르면 법정 공휴일 이름 목록으로 판단한다.
/// (실제 응답 형식은 3-2 단계에서 로그로 확인 후 필요하면 보정)
/// </summary>
public static class HolidayClassifier
{
    /// <summary>관공서의 공휴일에 관한 규정 기준 이름 조각 (설명이 없을 때만 사용)</summary>
    private static readonly string[] PublicHolidayKeywords =
    {
        "신정", "새해", "설날", "삼일절", "3·1절", "3.1절", "어린이날", "부처님", "석가탄신일",
        "현충일", "광복절", "추석", "개천절", "한글날", "기독탄신일", "크리스마스", "성탄절",
        "대체", "임시공휴일", "선거",
    };

    public static HolidayKind Classify(string name, string? description)
    {
        string firstLine = (description ?? "").Trim().Split('\n', 2)[0].Trim();

        if (firstLine.StartsWith("공휴일", StringComparison.Ordinal) ||
            firstLine.StartsWith("Public holiday", StringComparison.OrdinalIgnoreCase))
            return HolidayKind.Public;

        if (firstLine.StartsWith("기념일", StringComparison.Ordinal) ||
            firstLine.StartsWith("Observance", StringComparison.OrdinalIgnoreCase))
            return HolidayKind.Observance;

        foreach (string keyword in PublicHolidayKeywords)
            if (name.Contains(keyword, StringComparison.Ordinal))
                return HolidayKind.Public;

        return HolidayKind.Observance;
    }
}
