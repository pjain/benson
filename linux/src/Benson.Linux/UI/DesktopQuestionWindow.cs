using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Benson.Linux.Platform;

namespace Benson.Linux.UI;

/// <summary>
/// On Wayland the desktop itself asks whether Benson may see and use the screen. During setup this window comes first and
/// says so, as that question would otherwise be the first thing anyone sees of Benson. Closing it starts nothing.
/// </summary>
internal sealed class DesktopQuestionWindow : Window
{
    public const string Question = "Let Benson see and use your screen";
    private bool _goesOn;

    /// <param name="onAnswer">False when the window was closed.</param>
    public DesktopQuestionWindow(Action<bool> onAnswer)
    {
        Title = "Benson Setup";
        Width = 420;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = UiKit.PanelBg;
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        var goOn = UiKit.Button("Continue", () =>
        {
            _goesOn = true;
            Close();
        }, primary: true);
        goOn.Name = "DesktopQuestionContinue";
        goOn.Margin = new Thickness(0, 4, 0, 0);
        Content = new StackPanel
        {
            Margin = new Thickness(18, 16),
            Spacing = 8,
            Children =
            {
                UiKit.Text(Question, 15, UiKit.White, FontWeight.SemiBold, wrap: true),
                UiKit.Text("Benson looks at your screen to know where to click and type. Your desktop asks for that next.", 12, UiKit.Muted, wrap: true),
                UiKit.Text("Pick your screen, allow remote interaction, and let it remember the choice. Then it does not ask again.", 12, UiKit.Muted, wrap: true),
                goOn
            }
        };
        Closed += (_, _) => onAnswer(_goesOn);
    }

    /// <summary>Only during setup, and only when the desktop is really going to ask: an answer it remembers is not asked for again.</summary>
    public static bool IsNeeded(LinuxSession session, bool isSetupDone, bool remembersAnswer) =>
        session.Backend == BackendKind.Portal && !isSetupDone && !remembersAnswer;

    /// <summary>True for Continue, false when the window was closed.</summary>
    public static Task<bool> AskAsync()
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        new DesktopQuestionWindow(answer.SetResult).Show();
        return answer.Task;
    }
}
