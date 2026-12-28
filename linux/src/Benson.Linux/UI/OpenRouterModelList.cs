using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Benson.Core.Networking;

namespace Benson.Linux.UI;

/// <summary>Every model on OpenRouter that Benson can use, with its price, and a search over them.</summary>
internal sealed class OpenRouterModelList : StackPanel
{
    /// <summary>Kept while Benson runs, because the settings pages are built anew on every change.</summary>
    private static OpenRouterCatalog.Catalog? _catalog;

    private readonly Func<Task<OpenRouterCatalog.Catalog>> _load;
    private readonly Action<string> _onChoose;
    private readonly TextBox _search = new() { Watermark = "Search by name or model ID", FontSize = 12 };
    private readonly ListBox _list = new() { Height = 180, Background = UiKit.FieldBg, CornerRadius = new CornerRadius(6) };
    private readonly TextBlock _caption = UiKit.Text(string.Empty, 11, UiKit.Muted, wrap: true);
    private readonly Button _refresh;
    private string _chosen;
    private bool _isLoading, _failed, _isFilling;

    public OpenRouterModelList(string chosen, Func<Task<OpenRouterCatalog.Catalog>> load, Action<string> onChoose)
    {
        _chosen = chosen;
        _load = load;
        _onChoose = onChoose;
        _refresh = UiKit.Button("\u21BB", () => _ = LoadAsync(), tip: "Refresh OpenRouter model catalog");
        Name = "OpenRouterModels";
        Spacing = 6;
        var top = new DockPanel();
        DockPanel.SetDock(_refresh, Dock.Right);
        _refresh.Margin = new Thickness(6, 0, 0, 0);
        top.Children.Add(_refresh);
        top.Children.Add(_search);
        Children.Add(top);
        Children.Add(_list);
        Children.Add(_caption);

        _list.ItemTemplate = new FuncDataTemplate<OpenRouterCatalog.Model>((model, _) => Row(model));
        _search.TextChanged += (_, _) => Fill();
        _list.SelectionChanged += (_, _) =>
        {
            if (_isFilling || _list.SelectedItem is not OpenRouterCatalog.Model picked || picked.Id == _chosen) return;
            _chosen = picked.Id;
            _onChoose(picked.Id);
        };
        Fill();
        AttachedToVisualTree += (_, _) =>
        {
            if (_catalog is null) _ = LoadAsync();
        };
    }

    private static Control Row(OpenRouterCatalog.Model? model)
    {
        if (model is null) return new Panel();
        var row = new DockPanel();
        var price = UiKit.Text(model.ChatPriceLabel ?? string.Empty, 11, UiKit.Muted);
        price.Margin = new Thickness(10, 0, 0, 0);
        DockPanel.SetDock(price, Dock.Right);
        row.Children.Add(price);
        row.Children.Add(UiKit.Text(model.Name, 12));
        ToolTip.SetTip(row, model.Pricing?.ChatPriceDetail is { Length: > 0 } detail ? $"{model.Id}\n{detail}" : model.Id);
        return row;
    }

    private async Task LoadAsync()
    {
        if (_isLoading) return;
        _isLoading = true;
        _failed = false;
        _refresh.IsEnabled = false;
        ShowCaption(0);
        try
        {
            _catalog = await _load();
        }
        catch
        {
            _failed = true;
        }
        _isLoading = false;
        _refresh.IsEnabled = true;
        Fill();
    }

    private void Fill()
    {
        string query = (_search.Text ?? string.Empty).Trim();
        var shown = _catalog?.ChatModels.Where(model => model.Matches(query)).ToList() ?? [];
        _isFilling = true;
        _list.ItemsSource = shown;
        _list.SelectedItem = shown.FirstOrDefault(model => model.Id.Equals(_chosen, StringComparison.OrdinalIgnoreCase));
        _isFilling = false;
        // The list is long, and the chosen model can be far down in it.
        if (query.Length == 0 && _list.SelectedItem is { } selected) _list.ScrollIntoView(selected);
        ShowCaption(shown.Count);
    }

    private void ShowCaption(int shown)
    {
        int all = _catalog?.ChatModels.Count ?? 0;
        _caption.Foreground = _failed ? UiKit.Amber : UiKit.Muted;
        _caption.Text = _isLoading && all == 0 ? "Loading OpenRouter models..."
            : _failed ? "Could not refresh the OpenRouter catalog. Your current model ID will still be used."
            : all == 0 ? "No compatible models loaded yet."
            : shown == all ? $"{all} models with image input and tool calling"
            : $"{shown} of {all} models with image input and tool calling";
    }
}
