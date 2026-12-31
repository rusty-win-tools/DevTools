using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private static Windows.UI.Color Rgba(JsonElement c) =>
        Windows.UI.Color.FromArgb(c[3].GetByte(), c[0].GetByte(), c[1].GetByte(), c[2].GetByte());

    private void AddVisualPreview(StackPanel output, Result result, string id, StackPanel source)
    {
        var p = result.Preview;
        if (p.ValueKind != JsonValueKind.Object) return;
        string? kind = p.GetProperty("kind").GetString();
        if (kind is "qr" or "placeholder")
        {
            var visual = new StackPanel();
            var view = new ToggleSwitch { IsOn = true, OnContent = "Image", OffContent = "SVG source" };
            AutomationProperties.SetName(view, "Display image instead of SVG source");
            source.Visibility = Visibility.Collapsed;
            view.Toggled += (_, _) =>
            {
                source.Visibility = ShowIf(!view.IsOn);
                visual.Visibility = ShowIf(view.IsOn);
            };
            output.Children.Add(view);
            output.Children.Add(visual);
            output = visual;
        }
        switch (kind)
        {
            case "json":
                var treeArea = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, Visibility = Visibility.Collapsed };
                var toggle = new ToggleSwitch { OnContent = "Tree", OffContent = "JSON text" };
                AutomationProperties.SetName(toggle, "Display JSON structure instead of text");
                toggle.Toggled += async (_, _) =>
                {
                    if (toggle.IsOn && treeArea.Content == null)
                        await GuardAsync(() => WorkAsync(async () => treeArea.Content = await BuildTreeAsync(id, p.GetProperty("root"))));
                    if (treeArea.Content == null) toggle.IsOn = false;
                    treeArea.Visibility = ShowIf(toggle.IsOn);
                    source.Visibility = ShowIf(!toggle.IsOn);
                };
                output.Children.Add(toggle);
                output.Children.Add(treeArea);
                break;
            case "colors":
                var palette = new Grid { ColumnSpacing = 1 };
                foreach (var swatch in p.GetProperty("colors").EnumerateArray())
                {
                    var c = Rgba(swatch);
                    var chip = new Border { Background = new SolidColorBrush(c), Height = 48 };
                    var hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}{c.A:X2}";
                    AutomationProperties.SetName(chip, hex);
                    ToolTipService.SetToolTip(chip, hex);
                    Grid.SetColumn(chip, palette.ColumnDefinitions.Count);
                    palette.ColumnDefinitions.Add(new());
                    palette.Children.Add(chip);
                }
                output.Children.Add(palette);
                break;
            case "gradient":
                var colors = p.GetProperty("colors");
                var strip = new Border { Height = 76, CornerRadius = new(6) };
                IList<GradientStop> stops;
                if (p.GetProperty("degrees").ValueKind == JsonValueKind.Number)
                {
                    double angle = p.GetProperty("degrees").GetDouble() * Math.PI / 180;
                    double x = Math.Sin(angle), y = -Math.Cos(angle);
                    var linear = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute };
                    strip.SizeChanged += (_, e) =>
                    {
                        double cx = e.NewSize.Width / 2, cy = e.NewSize.Height / 2;
                        double length = Math.Abs(x) * cx + Math.Abs(y) * cy;
                        linear.StartPoint = new(cx - x * length, cy - y * length);
                        linear.EndPoint = new(cx + x * length, cy + y * length);
                    };
                    strip.Background = linear;
                    stops = linear.GradientStops;
                }
                else
                {
                    var radial = new RadialGradientBrush { MappingMode = BrushMappingMode.Absolute };
                    strip.SizeChanged += (_, e) =>
                    {
                        double cx = e.NewSize.Width / 2, cy = e.NewSize.Height / 2;
                        radial.Center = radial.GradientOrigin = new(cx, cy);
                        radial.RadiusX = radial.RadiusY = Math.Sqrt(cx * cx + cy * cy);
                    };
                    strip.Background = radial;
                    stops = radial.GradientStops;
                }
                foreach (var c in colors.EnumerateArray())
                    stops.Add(new GradientStop { Color = Rgba(c), Offset = (double)stops.Count / (colors.GetArrayLength() - 1) });
                output.Children.Add(strip);
                break;
            case "contrast":
            case "placeholder":
                bool shaped = p.TryGetProperty("size", out var dimensions);
                output.Children.Add(new Viewbox
                {
                    MaxHeight = 164,
                    Child = new Border
                    {
                        Background = new SolidColorBrush(Rgba(p.GetProperty("bg"))),
                        Width = shaped ? dimensions[0].GetInt32() : 320,
                        Height = shaped ? dimensions[1].GetInt32() : 72,
                        Child = new TextBlock
                        {
                            Text = shaped ? p.GetProperty("label").GetString() : "Aa  ·  Sample text",
                            Foreground = new SolidColorBrush(Rgba(p.GetProperty("fg"))),
                            FontSize = shaped ? p.GetProperty("font").GetDouble() : 23,
                            VerticalAlignment = VerticalAlignment.Center,
                            HorizontalAlignment = HorizontalAlignment.Center
                        }
                    }
                });
                break;
            case "qr":
                int side = p.GetProperty("size").GetInt32();
                string pattern = p.GetProperty("modules").GetString() ?? "";
                int scale = Math.Max(1, 246 / side);
                int pixels = side * scale;
                var image = new WriteableBitmap(pixels, pixels);
                var data = new byte[pixels * pixels * 4];
                for (int y = 0; y < pixels; y++)
                for (int x = 0; x < pixels; x++)
                {
                    int offset = (y * pixels + x) * 4;
                    byte shade = pattern[y / scale * side + x / scale] == '1' ? (byte)0 : (byte)255;
                    data[offset] = data[offset + 1] = data[offset + 2] = shade;
                    data[offset + 3] = 255;
                }
                using (var stream = image.PixelBuffer.AsStream()) stream.Write(data);
                image.Invalidate();
                var qr = new Image { Source = image, Width = pixels, Height = pixels };
                AutomationProperties.SetName(qr, "Generated QR code");
                output.Children.Add(qr);
                break;
        }
    }

    private async Task<TreeView> BuildTreeAsync(string id, JsonElement root)
    {
        var tree = new TreeView { SelectionMode = TreeViewSelectionMode.None, MaxHeight = 260 };
        AutomationProperties.SetName(tree, "JSON structure");
        var pending = new Dictionary<TreeViewNode, (int[] Path, int Offset)>();
        TreeViewNode Node(string label, int[] path, bool expand, int offset = 0)
        {
            var node = new TreeViewNode { Content = label, HasUnrealizedChildren = expand };
            if (expand) pending.Add(node, (path, offset));
            return node;
        }
        async Task ExpandAsync(TreeViewNode parent)
        {
            if (!pending.TryGetValue(parent, out var branch)) return;
            var reply = await CallAsync(new { op = "branch", id, path = branch.Path, offset = branch.Offset });
            if (!pending.Remove(parent)) return;
            int index = branch.Offset;
            foreach (var child in reply.GetProperty("rows").EnumerateArray())
            {
                parent.Children.Add(Node(child.GetProperty("label").GetString() ?? "", [.. branch.Path, index++],
                    child.GetProperty("expand").GetBoolean()));
            }
            if (branch.Offset == 0)
            {
                int chunk = reply.GetProperty("chunk").GetInt32(), total = reply.GetProperty("total").GetInt32();
                for (int i = chunk; i < total; i += chunk)
                    parent.Children.Add(Node($"Items {i + 1:N0}–{Math.Min(total, i + chunk):N0}", branch.Path, true, i));
            }
            parent.HasUnrealizedChildren = false;
        }
        tree.Expanding += async (_, e) => await GuardAsync(() => ExpandAsync(e.Node));
        var node = Node(root.GetProperty("label").GetString() ?? "Root", [], root.GetProperty("expand").GetBoolean());
        if (node.HasUnrealizedChildren)
        {
            await ExpandAsync(node);
            node.IsExpanded = true;
        }
        tree.RootNodes.Add(node);
        return tree;
    }
}
