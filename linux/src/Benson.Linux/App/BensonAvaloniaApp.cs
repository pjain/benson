using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Benson.Core.State;
using Benson.Linux.Platform;
using Benson.Linux.Platform.Security;
using Benson.Linux.UI;

namespace Benson.Linux.App;

/// <summary>The Avalonia application: dark Fluent theme, no main window, and the Benson host created once the UI thread runs.</summary>
internal sealed class BensonAvaloniaApp : Application
{
    public static LinuxPlatform? Platform { get; set; }
    /// <summary>Set instead of <see cref="Platform"/> when making it brings up the desktop's own question, which gets a word before it.</summary>
    public static Func<Task<LinuxPlatform>>? CreatePlatform { get; set; }
    public static LinuxSecretStore? Secrets { get; set; }
    public static AppState? State { get; set; }
    public static InstanceChannel? Channel { get; set; }

    private LinuxBensonApplication? _host;

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
        Name = "Benson";
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && Secrets is not null && State is not null)
        {
            desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnExplicitShutdown;
            if (Platform is not null) Start(desktop, Platform, Secrets, State);
            else if (CreatePlatform is { } create) _ = AskThenStartAsync(desktop, create, Secrets, State);
        }
        base.OnFrameworkInitializationCompleted();
    }

    private void Start(IClassicDesktopStyleApplicationLifetime desktop, LinuxPlatform platform, LinuxSecretStore secrets, AppState state)
    {
        _host = new LinuxBensonApplication(desktop, platform, secrets, state, Channel);
        desktop.Exit += (_, _) => _host?.Dispose();
        _host.Start();
    }

    private async Task AskThenStartAsync(IClassicDesktopStyleApplicationLifetime desktop, Func<Task<LinuxPlatform>> create, LinuxSecretStore secrets, AppState state)
    {
        if (!await DesktopQuestionWindow.AskAsync())
        {
            desktop.Shutdown();
            return;
        }
        LinuxPlatform platform;
        try { platform = await Task.Run(create); }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Benson could not start its desktop layer: {ex.Message}");
            desktop.Shutdown(1);
            return;
        }
        Start(desktop, platform, secrets, state);
    }
}
