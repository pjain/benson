using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Benson.Core.State;
using Benson.Core.Updates;

namespace Benson.Linux.UI;

/// <summary>
/// Asks someone who already finished setup, once, whether Benson may update itself. It never takes the keyboard from
/// the app in front, and closing it is a no. New users find the same switch in the Setup page.
/// </summary>
internal sealed class UpdateQuestionWindow : Window
{
    public UpdateQuestionWindow(AppState state, bool installsWhenIdle)
    {
        Title = "Benson Updates";
        Width = 400;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowActivated = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = UiKit.PanelBg;
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        bool isOn = true;
        var goOn = UiKit.Button(UpdateText.GoOn, () =>
        {
            state.UpdatesAutomatically = isOn;
            Close();
        }, primary: true);
        goOn.Name = "UpdatesContinue";
        goOn.Margin = new Thickness(0, 4, 0, 0);
        Content = new StackPanel
        {
            Margin = new Thickness(18, 16),
            Spacing = 8,
            Children =
            {
                UiKit.Text(UpdateText.Question, 15, UiKit.White, FontWeight.SemiBold, wrap: true),
                Switch(isOn, on => isOn = on, installsWhenIdle),
                goOn
            }
        };
    }

    /// <summary>The detail line and the switch. It starts on, and counts only once they go on with it.</summary>
    public static Control Switch(bool isOn, Action<bool> onChange, bool installsWhenIdle)
    {
        var toggle = UiKit.Toggle(isOn, onChange);
        toggle.Name = "UpdatesSwitch";
        return new StackPanel
        {
            Spacing = 12,
            Children =
            {
                UiKit.Text(UpdateText.QuestionDetail(installsWhenIdle), 12, UiKit.Muted, wrap: true),
                UiKit.Row(UpdateText.SwitchTitle, toggle)
            }
        };
    }
}
