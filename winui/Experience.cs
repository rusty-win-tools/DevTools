using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private sealed record Setting(string Name, string[]? Choices, bool Flag);
    private sealed record Tool(string Id, string Name, string Group, string Glyph, string Help, string Tags,
        string Input, string? Second, Setting[] Fields, string[] Defaults);
    private sealed record ResultPage(string Text, int Index, int Pages);
    private sealed record Result(int Bytes, int Ms, string Extension, bool Binary, bool Copy, bool Png,
        JsonElement Preview, ResultPage Page);

    private sealed class Workspace(Tool tool)
    {
        public Tool Tool { get; } = tool;
        public string[] Options { get; } = [.. tool.Defaults];
        public string Text { get; set; } = "";
        public string Second { get; set; } = "";
        public string? Attachment { get; set; }
        public Result? Output { get; set; }
        public bool Edited { get; set; }
        public bool Active => Edited || Output != null;
        public bool SecondFocused { get; set; }
        public string ExportName { get; set; } = tool.Id;
        public StackPanel? Body { get; set; }
        public StackPanel? HeldEditor { get; set; }
        public TextBox? FirstEditor { get; set; }
        public TextBox? SecondEditor { get; set; }
        public Button? Star { get; set; }
        public TextBlock State { get; } = Caption("");
        public InfoBar Problem { get; } = new() { Severity = InfoBarSeverity.Error, IsClosable = true };
        public ContentControl Primary { get; } = Slot();
        public ContentControl Secondary { get; } = Slot();
        public ContentControl ResultSlot { get; } = Slot();

        private static ContentControl Slot() => new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };

        public void MarkEdited()
        {
            Edited = true;
            Problem.IsOpen = false;
            State.Text = Output != null ? "Previous result · run to refresh" : "Ctrl+Enter to run";
        }

        public void Receive(JsonElement data, bool second = false)
        {
            if (data.TryGetProperty("file", out var name))
                Attachment = $"{name.GetString()}  ·  {data.GetProperty("bytes").GetInt32():N0} bytes";
            else if (second)
                Second = data.GetProperty("text").GetString() ?? "";
            else
            {
                Attachment = null;
                Text = data.GetProperty("text").GetString() ?? "";
            }
            SecondFocused = second;
            MarkEdited();
        }
    }

    private static readonly JsonSerializerOptions ToolJson = new(JsonSerializerDefaults.Web);
    private static readonly FontFamily CodeFont = new("Cascadia Mono, Consolas");
    private readonly TextBox findTool = new() { PlaceholderText = "Search by name or task, e.g. CSV, diff, time zone…", MaxLength = 256 };
    private readonly ComboBox category = new() { Width = 172 };
    private readonly ToolLibrary library = new();
    private readonly TextBlock libraryStatus = Caption("Loading tools…");
    private readonly ScrollViewer workbench = new();
    private readonly Dictionary<string, Workspace> drafts = [];
    private Tool[] tools = [];
    private HashSet<string> favorites = [];
    private Tool? selectedTool;
    private bool working;

    private void BuildPages()
    {
        ReceivePathsAsync = ReviewToolInputAsync;
        InstallToolInputs();
        CanClosePreviewAsync = async () =>
        {
            if (working) { Notify("Wait for the current operation to finish before closing."); return false; }
            return !drafts.Values.Any(d => d.Active) || await ConfirmAsync("Discard workspaces?",
                "Closing discards unsaved inputs, attachments and results. Favorites and exported files remain.", "Discard");
        };
        AutomationProperties.SetName(findTool, "Search tools");
        AutomationProperties.SetName(category, "Show tools in");
        category.ItemsSource = new[] { "All tools", "Favorites", "In use" };
        category.SelectedIndex = 0;
        findTool.TextChanged += (_, _) => FilterTools();
        category.SelectionChanged += (_, _) => FilterTools();
        findTool.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter && library.FirstMatch is string id)
            {
                e.Handled = true;
                Choose(tools.First(t => t.Id == id));
            }
        };
        library.OpenTool += id => Choose(tools.First(t => t.Id == id));
        library.FavoriteRequested += async id => await GuardAsync(() => ToggleFavoriteAsync(id));
        var browse = new Grid { RowSpacing = 12 };
        browse.RowDefinitions.Add(new() { Height = GridLength.Auto });
        browse.RowDefinitions.Add(new() { Height = GridLength.Auto });
        browse.RowDefinitions.Add(new());
        browse.Children.Add(Row(new FontIcon { Glyph = "\uE721", FontSize = 18 }, findTool, category));
        Grid.SetRow(libraryStatus, 1);
        Grid.SetRow(library, 2);
        browse.Children.Add(libraryStatus);
        browse.Children.Add(library);
        AddPage("Tool library", "\uE80F", browse, async () =>
        {
            await LoadToolsAsync();
            FilterTools();
        }, ActionButton("Clear workspaces", async () =>
        {
            if (working || !drafts.Values.Any(d => d.Active)) return;
            if (!await ConfirmAsync("Clear every workspace?", "This discards all drafts, attachments and results. Favorites, clipboard and saved files will not change.", "Clear all")) return;
            await CallAsync(new { op = "clearAll" });
            drafts.Clear();
            workbench.Content = null;
            FilterTools();
        }));
        AddPage("Workbench", "\uE943", workbench, async () =>
        {
            await LoadToolsAsync();
            selectedTool ??= tools.First();
            RenderWorkbench(Draft(selectedTool));
        }, WorkbenchActions());
        AddAccelerator(VirtualKey.K, VirtualKeyModifiers.Control, () =>
        {
            GoTo(0);
            findTool.Focus(FocusState.Keyboard);
            findTool.SelectAll();
        });
    }

    private async Task LoadToolsAsync()
    {
        if (tools.Length != 0) return;
        tools = (await CallAsync(new { op = "catalog" })).Deserialize<Tool[]>(ToolJson) ?? [];
        category.ItemsSource = new[] { "All tools", "Favorites", "In use" }.Concat(tools.Select(t => t.Group).Distinct()).ToArray();
        category.SelectedIndex = 0;
        await GuardAsync(async () =>
        {
            favorites = (await CallAsync(new { op = "favorites" })).Deserialize<HashSet<string>>() ?? [];
        });
    }

    private void FilterTools()
    {
        if (tools.Length == 0) return;
        string[] terms = findTool.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var matches = new List<ToolCard>();
        foreach (Tool tool in tools)
        {
            bool starred = favorites.Contains(tool.Id);
            bool active = drafts.TryGetValue(tool.Id, out var draft) && draft.Active;
            bool include = (category.SelectedItem as string) switch
            {
                null or "All tools" => true,
                "Favorites" => starred,
                "In use" => active,
                string name => tool.Group == name
            };
            if (!include || !terms.All(word => $"{tool.Name} {tool.Tags} {tool.Help} {tool.Group}".Contains(word, StringComparison.OrdinalIgnoreCase))) continue;
            matches.Add(new(tool.Id, tool.Name, tool.Glyph, tool.Group, tool.Help, starred, active));
        }
        library.ShowResults(matches);
        libraryStatus.Text = matches.Count == 0
            ? "No tools here. Try another search or choose All tools."
            : $"{matches.Count} of {tools.Length} tools  ·  Runs offline  ·  Drafts and results are discarded when you close the app";
    }

    private void Choose(Tool tool)
    {
        if (working) { Notify("Wait for the current operation to finish."); return; }
        selectedTool = tool;
        GoTo(1);
        workbench.ChangeView(null, 0, null);
    }

    private Task ToggleFavoriteAsync(string id) => WorkAsync(async () =>
    {
        favorites = (await CallAsync(new { op = "favorite", id, on = !favorites.Contains(id) })).Deserialize<HashSet<string>>() ?? [];
        if (workbench.Visibility == Visibility.Visible && selectedTool?.Id == id)
            RenderWorkbench(Draft(selectedTool));
        else FilterTools();
    });

    private Workspace Draft(Tool tool)
    {
        if (!drafts.TryGetValue(tool.Id, out var draft)) drafts.Add(tool.Id, draft = new Workspace(tool));
        return draft;
    }

    private async Task WorkAsync(Func<Task> operation)
    {
        if (working) return;
        var editor = workbench.Visibility == Visibility.Visible ? FocusManager.GetFocusedElement(Root.XamlRoot) as TextBox : null;
        working = true;
        workbench.IsEnabled = false;
        try { await operation(); }
        finally
        {
            working = false;
            workbench.IsEnabled = true;
            if (editor?.IsLoaded == true && !hostClosing && !hostDialog && workbench.Visibility == Visibility.Visible)
                editor.Focus(FocusState.Programmatic);
        }
    }

    private void FocusInput(Workspace draft)
    {
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (working || hostClosing || hostDialog || workbench.Visibility != Visibility.Visible ||
                !ReferenceEquals(draft.Body, workbench.Content) || draft.Attachment != null) return;
            var editor = draft.SecondFocused ? draft.SecondEditor : draft.FirstEditor;
            editor?.Focus(FocusState.Programmatic);
        });
    }

    private static StackPanel Toolbar(params UIElement[] items)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var item in items) row.Children.Add(item);
        return row;
    }

    private void RenderWorkbench(Workspace draft)
    {
        var tool = draft.Tool;
        string id = tool.Id;
        if (draft.Body != null)
        {
            if (draft.Star != null) draft.Star.Content = favorites.Contains(id) ? "Unfavorite" : "Favorite";
            if (!ReferenceEquals(workbench.Content, draft.Body)) workbench.Content = draft.Body;
            if (!working) FocusInput(draft);
            return;
        }
        string verb = tool.Input switch { "filter" => "Find", "none" => "Generate", _ => "Run" };
        var state = draft.State;
        state.VerticalAlignment = VerticalAlignment.Center;
        if (draft.Output == null) state.Text = "Ctrl+Enter to run";
        var content = new StackPanel { Spacing = 12, Padding = new(0, 0, 10, 12) };
        var info = new StackPanel { Spacing = 4, Children = { Heading(tool.Name),
            new TextBlock { Text = tool.Help, TextWrapping = TextWrapping.Wrap } } };
        var favorite = ActionButton(favorites.Contains(id) ? "Unfavorite" : "Favorite", () => ToggleFavoriteAsync(id));
        draft.Star = favorite;
        favorite.KeyboardAccelerators.Add(new KeyboardAccelerator { Key = VirtualKey.D, Modifiers = VirtualKeyModifiers.Control });
        content.Children.Add(Row(new FontIcon { Glyph = tool.Glyph, FontSize = 22 }, info, favorite));
        if (tool.Fields.Length != 0) content.Children.Add(OptionsGrid(draft, draft.MarkEdited));
        var run = ActionButton(verb, () => WorkAsync(() => RunToolAsync(draft)), true);
        run.KeyboardAccelerators.Add(new KeyboardAccelerator { Key = VirtualKey.Enter, Modifiers = VirtualKeyModifiers.Control });
        var sample = ActionButton("Sample", () => WorkAsync(() => LoadSampleAsync(draft)));
        sample.Visibility = ShowIf(tool.Input != "none");
        var reset = ActionButton("Clear", () => WorkAsync(async () =>
        {
            if (draft.Active && !await ConfirmAsync($"Clear {tool.Name}?", "Discard this tool’s draft, options and last result?", "Clear")) return;
            await CallAsync(new { op = "clear", id });
            drafts.Remove(id);
            RenderWorkbench(Draft(tool));
        }));
        content.Children.Add(Toolbar(run, sample, reset, state));
        content.Children.Add(draft.Problem);
        var panes = new Grid { ColumnSpacing = 12 };
        panes.ColumnDefinitions.Add(new());
        draft.ResultSlot.Content = OutputView(draft);
        var output = Card(draft.ResultSlot);
        if (tool.Input != "none")
        {
            panes.ColumnDefinitions.Add(new());
            var editors = new StackPanel { Spacing = 10 };
            draft.Primary.Content = InputPane(draft, false);
            editors.Children.Add(draft.Primary);
            if (tool.Second != null)
            {
                draft.Secondary.Content = InputPane(draft, true);
                editors.Children.Add(draft.Secondary);
            }
            panes.Children.Add(Card(editors));
            Grid.SetColumn(output, 1);
        }
        panes.Children.Add(output);
        content.Children.Add(panes);
        draft.Body = content;
        workbench.Content = content;
        if (!working) FocusInput(draft);
    }

    private Grid OptionsGrid(Workspace draft, Action edit)
    {
        var fields = draft.Tool.Fields;
        int columns = Math.Min(3, fields.Length);
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 8 };
        for (int i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new());
        for (int i = 0; i < fields.Length; i++)
        {
            int index = i;
            if (i % columns == 0) grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var field = fields[i];
            Control control;
            if (field.Choices != null)
            {
                var choice = new ComboBox { Header = field.Name, ItemsSource = field.Choices, SelectedItem = draft.Options[i], HorizontalAlignment = HorizontalAlignment.Stretch };
                choice.SelectionChanged += (_, _) =>
                {
                    if (choice.SelectedItem is string value && draft.Options[index] != value) { draft.Options[index] = value; edit(); }
                };
                control = choice;
            }
            else if (field.Flag)
            {
                var toggle = new CheckBox { Content = field.Name, IsChecked = draft.Options[i] == "true" };
                toggle.Click += (_, _) => { draft.Options[index] = toggle.IsChecked == true ? "true" : "false"; edit(); };
                control = toggle;
            }
            else
            {
                var value = new TextBox { Header = field.Name, Text = draft.Options[i], IsSpellCheckEnabled = false, IsTextPredictionEnabled = false };
                LimitEditor(value, 2048);
                value.TextChanging += (_, _) =>
                {
                    if (draft.Options[index] == value.Text) return;
                    draft.Options[index] = value.Text;
                    edit();
                };
                control = value;
            }
            control.VerticalAlignment = VerticalAlignment.Bottom;
            AutomationProperties.SetName(control, field.Name);
            Grid.SetColumn(control, i % columns);
            Grid.SetRow(control, i / columns);
            grid.Children.Add(control);
        }
        return grid;
    }

    private StackPanel InputPane(Workspace draft, bool second)
    {
        Tool tool = draft.Tool;
        string title = second ? tool.Second ?? "Second input" : tool.Input == "filter" ? "Filter" : tool.Second == null ? "Input" : "Input A";
        var body = new StackPanel { Spacing = 8 };
        RegisterToolDrop(body, draft, second);
        var open = ActionButton(tool.Input == "file" ? "Attach…" : "Open…", () => WorkAsync(async () =>
        {
            if (await OpenFileAsync() is not string path) return;
            await OpenToolFileAsync(draft, [path], second);
        }));
        AutomationProperties.SetName(open, $"Open file for {title}");
        body.Children.Add(Row(Label(title), new Grid(), open));
        if (!second && draft.Attachment != null)
        {
            body.Children.Add(new TextBlock { Text = draft.Attachment, TextWrapping = TextWrapping.Wrap });
            body.Children.Add(Caption("Raw bytes in memory · typed text on hold"));
            body.Children.Add(ActionButton("Detach file", () => WorkAsync(async () =>
            {
                await CallAsync(new { op = "detach", id = tool.Id });
                draft.Attachment = null;
                draft.MarkEdited();
                draft.Primary.Content = draft.HeldEditor ?? InputPane(draft, false);
                draft.HeldEditor = null;
                FocusInput(draft);
            })));
            return body;
        }
        var input = new TextBox
        {
            AcceptsReturn = true, Text = second ? draft.Second : draft.Text,
            TextWrapping = TextWrapping.Wrap, FontFamily = CodeFont, IsSpellCheckEnabled = false,
            IsTextPredictionEnabled = false, Height = tool.Second == null ? 290 : 124,
            PlaceholderText = tool.Input == "filter" ? "Leave blank to list all entries." : "Type, paste or open a local file…"
        };
        AutomationProperties.SetName(input, title);
        if (second) draft.SecondEditor = input; else draft.FirstEditor = input;
        input.GotFocus += (_, _) => draft.SecondFocused = second;
        LimitEditor(input, 128 * 1024);
        var bytes = Caption("");
        void UpdateSize() => bytes.Text = $"{Encoding.UTF8.GetByteCount(second ? draft.Second : draft.Text):N0} bytes  ·  128 KiB text" + (tool.Input == "file" ? "  ·  16 MiB file" : "");
        UpdateSize();
        // Keep exact original line endings until the user actually changes the WinUI buffer.
        string displayed = input.Text;
        input.TextChanging += (_, _) =>
        {
            if (!ReferenceEquals((second ? draft.Secondary : draft.Primary).Content, body) || input.Text == displayed) return;
            displayed = input.Text;
            if (second) draft.Second = displayed; else draft.Text = displayed;
            UpdateSize();
            draft.MarkEdited();
        };
        body.Children.Add(input);
        body.Children.Add(bytes);
        return body;
    }

    private StackPanel OutputView(Workspace draft)
    {
        var content = new StackPanel { Spacing = 10 };
        if (draft.Output is not Result result)
        {
            content.Children.Add(Heading("Result"));
            content.Children.Add(Caption(draft.Tool.Input switch
            {
                "none" => "Adjust the options, then generate a result.",
                "filter" => "Choose Find with an empty filter to see all entries.",
                _ when draft.Tool.Second != null => "Fill both inputs or try Sample.",
                _ => "Run the tool to see the result here."
            }));
            return content;
        }
        string id = draft.Tool.Id;
        var copy = ActionButton("Copy", () => WorkAsync(async () =>
        {
            string text = (await CallAsync(new { op = "copy", id })).GetString() ?? "";
            var data = new DataPackage();
            data.SetText(text);
            if (!Clipboard.SetContentWithOptions(data, new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false }))
                throw new InvalidOperationException("Clipboard unavailable. Try copying again.");
            Notify("Copied the full result.", InfoBarSeverity.Success);
        }));
        copy.Visibility = ShowIf(result.Copy);
        if (result.Copy) copy.KeyboardAccelerators.Add(new KeyboardAccelerator { Key = VirtualKey.C, Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift });
        content.Children.Add(Row(Label(result.Binary ? "Binary result" : "Result"), new Grid(), copy));
        content.Children.Add(Caption($"{result.Bytes:N0} bytes  ·  {result.Ms:N0} ms  ·  {result.Extension.ToUpperInvariant()}"));
        var source = new StackPanel { Spacing = 10 };
        AddVisualPreview(content, result, id, source);
        content.Children.Add(source);
        var viewer = new TextBox
        {
            AcceptsReturn = true, Text = result.Page.Text.Replace('\0', '␀'), IsReadOnly = true,
            IsSpellCheckEnabled = false, TextWrapping = TextWrapping.Wrap, Height = 246, FontFamily = CodeFont,
            PlaceholderText = "The result is empty."
        };
        AutomationProperties.SetName(viewer, "Result text");
        source.Children.Add(viewer);
        if (result.Page.Pages > 1)
        {
            ResultPage current = result.Page;
            var position = Caption("");
            position.VerticalAlignment = VerticalAlignment.Center;
            var nav = Toolbar();
            void ShowPage()
            {
                position.Text = $"{current.Index + 1:N0} / {current.Pages:N0}";
                viewer.Text = current.Text.Replace('\0', '␀');
                nav.Children.Clear();
                foreach (int step in new[] { -1, 1 })
                {
                    int index = current.Index + step;
                    var next = ActionButton(step < 0 ? "Previous" : "Next", () => WorkAsync(async () =>
                    {
                        current = (await CallAsync(new { op = "page", id, index })).Deserialize<ResultPage>(ToolJson) ?? current;
                        ShowPage();
                    }));
                    next.IsEnabled = index >= 0 && index < current.Pages;
                    nav.Children.Add(next);
                }
                nav.Children.Add(position);
            }
            ShowPage();
            source.Children.Add(nav);
        }
        var fileName = new TextBox { Text = draft.ExportName, MaxLength = 100 };
        fileName.TextChanging += (_, _) => draft.ExportName = fileName.Text;
        AutomationProperties.SetName(fileName, "New export name without extension");
        async Task ExportAsync(bool png)
        {
            string name = fileName.Text.Trim();
            if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new ArgumentException("Enter a valid file name.");
            if (await OpenFolderAsync() is not string folder) return;
            string path = Path.Combine(folder, name + "." + (png ? "png" : result.Extension));
            if (await RunJobAsync(new { op = "save", id, path, png, background = true }, "Saving") != null)
                Notify($"Created {path}", InfoBarSeverity.Success);
        }
        content.Children.Add(Row(Caption("Name"), fileName, Caption("." + result.Extension)));
        var save = ActionButton("Save new in…", () => WorkAsync(() => ExportAsync(false)));
        save.KeyboardAccelerators.Add(new KeyboardAccelerator { Key = VirtualKey.S, Modifiers = VirtualKeyModifiers.Control });
        var exports = Toolbar(save);
        if (result.Png) exports.Children.Add(ActionButton("Save PNG in…", () => WorkAsync(() => ExportAsync(true))));
        content.Children.Add(exports);
        var destinations = tools.Where(t => result.Binary
            ? t.Input == "file" && result.Bytes <= 16 * 1024 * 1024
            : result.Copy && t.Input != "none" && result.Bytes <= (t.Input == "filter" ? 256 : 128 * 1024)).ToArray();
        if (destinations.Length > 0)
        {
            var reuse = ActionButton("Use as input", () => WorkAsync(() => SendAsync(draft, draft.Tool, draft.SecondFocused)));
            reuse.Visibility = ShowIf(destinations.Contains(draft.Tool));
            var send = ActionButton("Send…", () => WorkAsync(async () =>
            {
                var choice = await PickDestinationAsync("Send to another tool", "Transfer the result directly in memory, without the clipboard.",
                    destinations.Where(t => t.Id != id), result.Binary);
                if (choice != null) await SendAsync(draft, choice.Tool, choice.Second);
            }));
            send.Visibility = ShowIf(destinations.Any(t => t.Id != id));
            content.Children.Add(Toolbar(reuse, send));
        }
        return content;
    }
}
