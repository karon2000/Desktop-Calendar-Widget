using DesktopCalendarWidget.Core.Settings;
using Xunit;

namespace DesktopCalendarWidget.Core.Tests;

public class SettingsToolsTests
{
    [Fact]
    public void Clone_then_CopyInto_restores_values_in_same_object()
    {
        var settings = new AppSettings();
        var appearance = settings.Appearance;
        var snapshot = SettingsTools.Clone(appearance);

        appearance.WeekdayBackground = "#000000";
        appearance.BackgroundOpacity = 0.1;
        appearance.FirstDayOfWeek = System.DayOfWeek.Monday;
        appearance.ShowLunar = false;

        SettingsTools.CopyInto(snapshot, appearance);

        Assert.Same(appearance, settings.Appearance);
        Assert.Equal("#2A7FA8", appearance.WeekdayBackground);
        Assert.Equal(0.55, appearance.BackgroundOpacity);
        Assert.Equal(System.DayOfWeek.Sunday, appearance.FirstDayOfWeek);
        Assert.True(appearance.ShowLunar);
    }

    [Fact]
    public void Clone_is_independent()
    {
        var b = new BehaviorSettings { Modifier = ModifierCombo.Ctrl | ModifierCombo.Alt };
        var copy = SettingsTools.Clone(b);
        b.Modifier = ModifierCombo.Win;
        Assert.Equal(ModifierCombo.Ctrl | ModifierCombo.Alt, copy.Modifier);
    }

    [Theory]
    [InlineData(ModifierCombo.None, true)]
    [InlineData(ModifierCombo.Ctrl, true)]
    [InlineData(ModifierCombo.Alt, true)]
    [InlineData(ModifierCombo.Win, true)]
    [InlineData(ModifierCombo.Shift, true)]
    [InlineData(ModifierCombo.Ctrl | ModifierCombo.Shift, true)]
    [InlineData(ModifierCombo.Ctrl | ModifierCombo.Alt, false)]
    [InlineData(ModifierCombo.Alt | ModifierCombo.Shift, false)]
    [InlineData(ModifierCombo.Ctrl | ModifierCombo.Win, false)]
    public void ModifierWarning_flags_conflicting_combos(ModifierCombo combo, bool warns)
    {
        Assert.Equal(warns, SettingsTools.ModifierWarning(combo) is not null);
    }
}
