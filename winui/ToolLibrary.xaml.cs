using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace RustyPreview;

internal sealed record ToolCard(string Id, string Name, string Glyph, string Group, string Help,
    bool Favorite, bool Active)
{
    public string Detail => Active ? $"{Group}  ·  In use" : Group;
    public string AccessibleName => $"{Name}. {Detail}. {(Favorite ? "Favorite. " : "")}{Help}";
    public string StarGlyph => Favorite ? "\uE735" : "\uE734";
    public string FavoriteAction => Favorite ? $"Remove {Name} from favorites" : $"Add {Name} to favorites";
    public string Badge => Id switch
    {
        "json" => "{ }", "pointer" => "#/", "paths" => "$.", "json-diff" or "diff" => "+/-",
        "merge" => "{+}", "ndjson" => "[]", "typescript" => "TS", "yaml-json" or "yaml" => "YAML",
        "toml-json" or "toml" => "TOML", "csv-json" or "csv" => "CSV", "xml-json" or "xml" => "</>",
        "sql" => "SQL", "csv-select" => "[,]", "csv-table" => "|-|",
        "regex" or "regex-guide" => ".*", "case" => "Aa", "sort" => "A-Z", "unicode" or "code-points" => "U+",
        "base64" or "base64-file" => "B64", "hex" or "hex-view" => "0x", "binary" or "bits" => "01",
        "markdown" => "MD", "url" or "url-codec" => "://", "color" => "#", "percent" => "%",
        _ => Glyph
    };
    public FontFamily BadgeFont => Badge == Glyph ? SymbolFont : CodeFont;
    public double BadgeSize => Badge == Glyph ? 19 : Badge.Length == 4 ? 12 : 14;
    private static readonly FontFamily SymbolFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly FontFamily CodeFont = new("Cascadia Mono, Consolas");
}

public sealed partial class ToolLibrary : UserControl
{
    private readonly UISettings settings = new();
    internal event Action<string>? OpenTool;
    internal event Action<string>? FavoriteRequested;
    internal string? FirstMatch => (Cards.Items.FirstOrDefault() as ToolCard)?.Id;

    public ToolLibrary() => InitializeComponent();

    internal void ShowResults(List<ToolCard> matches)
    {
        if (Cards.ItemsSource is ObservableCollection<ToolCard> current &&
            current.Select(c => c.Id).SequenceEqual(matches.Select(c => c.Id)))
        {
            for (int i = 0; i < matches.Count; i++)
                if (current[i] != matches[i]) current[i] = matches[i];
        }
        else Cards.ItemsSource = new ObservableCollection<ToolCard>(matches);
        SizeCards();
    }

    private void OpenCard(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is ToolCard card) OpenTool?.Invoke(card.Id);
    }

    private void FavoriteClick(object sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: ToolCard card }) FavoriteRequested?.Invoke(card.Id);
    }

    private void CardsLoaded(object sender, RoutedEventArgs args) => SizeCards();
    private void CardsResized(object sender, SizeChangedEventArgs args) => SizeCards();

    private void SizeCards()
    {
        if (Cards.ItemsPanelRoot is not ItemsWrapGrid panel || Cards.ActualWidth < 32) return;
        double scale = settings.TextScaleFactor;
        double available = Cards.ActualWidth - 14;
        int columns = Math.Max(1, (int)(available / (290 * scale)));
        panel.ItemWidth = Math.Floor(available / columns);
        panel.ItemHeight = Math.Ceiling(52 + 110 * scale);
    }
}
