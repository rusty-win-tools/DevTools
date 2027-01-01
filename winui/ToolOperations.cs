using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private sealed record Destination(Tool Tool, bool Second, bool Raw)
    {
        public string Label => Tool.Name + (Tool.Second != null ? $"  ·  {(Second ? Tool.Second : "Input A")}"
            : Tool.Input == "file" ? Raw ? "  ·  Raw bytes" : "  ·  Text" : "");
    }

    private readonly Button cancelJob = new() { Content = "Cancel", Visibility = Visibility.Collapsed };
    private readonly TextBlock jobStatus = Caption("");
    private bool cancelRequested;

    private Panel WorkbenchActions()
    {
        jobStatus.VerticalAlignment = VerticalAlignment.Center;
        cancelJob.Click += (_, _) => RequestCancellation();
        return RustyUi.Toolbar(jobStatus, cancelJob, ActionButton("Find a tool", () => { FindTool(); return Task.CompletedTask; }));
    }

    private void RequestCancellation()
    {
        if (cancelJob.Visibility != Visibility.Visible) return;
        cancelRequested = true;
        cancelJob.IsEnabled = false;
        jobStatus.Text = "Cancelling…";
    }

    private async Task<JsonElement?> RunJobAsync(object request, string label)
    {
        var timer = Stopwatch.StartNew();
        cancelRequested = false;
        cancelJob.IsEnabled = true;
        cancelJob.Visibility = Visibility.Visible;
        jobStatus.Text = $"{label}…";
        try
        {
            long job = (await CallAsync(request)).GetProperty("job").GetInt64();
            bool cancelling = false;
            while (true)
            {
                if (cancelRequested && !cancelling)
                {
                    await CallAsync(new { op = "cancel", job });
                    cancelling = true;
                }
                var result = await CallAsync(new { op = "progress", job });
                if (result.ValueKind != JsonValueKind.Object) return result;
                if (result.TryGetProperty("cancelled", out _))
                {
                    Notify("Cancelled. The previous input and result are unchanged.");
                    return null;
                }
                if (!result.TryGetProperty("pending", out _)) return result;
                jobStatus.Text = $"{(cancelling ? "Cancelling" : label)}  ·  {timer.Elapsed.TotalSeconds:N1} s";
                await Task.Delay(timer.ElapsedMilliseconds < 120 ? 12 : 80);
            }
        }
        finally
        {
            cancelJob.Visibility = Visibility.Collapsed;
            jobStatus.Text = "";
        }
    }

    private async Task RunToolAsync(Workspace draft, bool sample = false)
    {
        var job = new
        {
            op = "run", id = draft.Tool.Id, text = draft.Text, second = draft.Second,
            options = draft.Options, background = true, sample, attached = draft.Attachment != null
        };
        Result result;
        try
        {
            if (await RunJobAsync(job, "Running") is not JsonElement response) return;
            result = response.Deserialize<Result>(ToolJson) ?? throw new InvalidDataException("No result was returned.");
        }
        catch (PreviewException error) when (!error.Disconnected && !sample)
        {
            draft.Problem.Message = error.Message;
            draft.Problem.IsOpen = true;
            draft.State.Text = draft.Output == null ? "Check the input" : "Previous result · check input";
            if (workbench.Visibility != Visibility.Visible)
                Notify($"Reopen {draft.Tool.Name} to review the error.", InfoBarSeverity.Error);
            return;
        }
        draft.Problem.IsOpen = false;
        draft.Output = result;
        draft.Edited = false;
        draft.State.Text = $"Completed  ·  {result.Ms:N0} ms";
        if (sample)
        {
            drafts[draft.Tool.Id] = draft;
            RenderWorkbench(draft);
        }
        else draft.ResultSlot.Content = OutputView(draft);
        if (workbench.Visibility != Visibility.Visible)
        {
            FilterTools();
            Notify($"{draft.Tool.Name} result ready.", InfoBarSeverity.Success);
        }
    }

    private async Task LoadSampleAsync(Workspace previous)
    {
        var tool = previous.Tool;
        if (previous.Active && !await ConfirmAsync("Load the sample?", "This replaces this tool’s inputs, options and result.", "Load and run")) return;
        var example = await CallAsync(new { op = "sample", id = tool.Id });
        var replacement = new Workspace(tool)
        {
            Text = example.GetProperty("text").GetString() ?? "",
            Second = example.GetProperty("second").GetString() ?? "",
            Edited = true
        };
        await RunToolAsync(replacement, sample: true);
    }

    private void LimitEditor(TextBox input, int maximum)
    {
        input.BeforeTextChanging += (_, args) =>
        {
            if (Encoding.UTF8.GetByteCount(args.NewText) <= maximum && !args.NewText.Contains('\0')) return;
            args.Cancel = true;
            Notify($"Input unchanged. Enter up to {maximum:N0} UTF-8 bytes without null characters.", InfoBarSeverity.Warning);
        };
    }

    private void InstallToolInputs()
    {
        RegisterToolDrop(Root);
        AddAccelerator(VirtualKey.F, VirtualKeyModifiers.Control, FindTool);
        AddAccelerator(VirtualKey.Escape, VirtualKeyModifiers.None, () =>
        {
            if (cancelJob.Visibility == Visibility.Visible) RequestCancellation();
            else if (workbench.Visibility == Visibility.Visible) GoTo(0);
            else if (findTool.FocusState != FocusState.Unfocused) findTool.Text = "";
        });
        AddAccelerator(VirtualKey.O, VirtualKeyModifiers.Control, async () => await GuardAsync(OpenToolInputAsync));
    }

    private async Task OpenToolInputAsync()
    {
        if (!working && await OpenFileAsync() is string path) await ReviewToolInputAsync([path]);
    }

    private void RegisterToolDrop(UIElement target, Workspace? destination = null, bool second = false)
    {
        target.AllowDrop = true;
        target.DragOver += (_, args) =>
        {
            if (!args.DataView.Contains(StandardDataFormats.StorageItems)) return;
            args.AcceptedOperation = working || hostDialog ? DataPackageOperation.None : DataPackageOperation.Copy;
            args.Handled = true;
        };
        target.Drop += async (_, args) =>
        {
            if (!args.DataView.Contains(StandardDataFormats.StorageItems)) return;
            args.Handled = true;
            if (working || hostDialog) return;
            string? path = null;
            var deferral = args.GetDeferral();
            try
            {
                await GuardAsync(async () =>
                {
                    var dropped = await args.DataView.GetStorageItemsAsync();
                    if (dropped.Count != 1 || dropped[0] is not StorageFile file)
                        throw new ArgumentException("Drop one local file, not a folder.");
                    path = file.Path;
                });
            }
            finally { deferral.Complete(); }
            if (path != null) await GuardAsync(() => destination == null
                ? ReviewToolInputAsync([path]) : WorkAsync(() => OpenToolFileAsync(destination, [path], second)));
        };
    }

    private async Task ReviewToolInputAsync(string[] inputs)
    {
        if (working) throw new InvalidOperationException("Finish or cancel the current operation first.");
        if (inputs.Length != 1) throw new ArgumentException("Choose one file per input.");
        await WorkAsync(async () =>
        {
            await LoadToolsAsync();
            if (workbench.Visibility == Visibility.Visible && selectedTool is { Input: not "none" } active)
            {
                var draft = Draft(active);
                await OpenToolFileAsync(draft, inputs, draft.SecondFocused);
                return;
            }
            var choice = await PickDestinationAsync("Open file with a tool",
                $"{Path.GetFileName(inputs[0])}  ·  Choose a destination before reading the file. UTF-8 text up to 128 KiB; raw bytes up to 16 MiB.",
                tools.Where(t => t.Input is "text" or "file"), raw: true);
            if (choice != null) await OpenToolFileAsync(Draft(choice.Tool), inputs, choice.Second);
        });
    }

    private static bool Occupied(Workspace draft, bool second) =>
        second ? draft.Second.Length != 0 : draft.Text.Length != 0 || draft.Attachment != null;

    private async Task OpenToolFileAsync(Workspace draft, string[] paths, bool second)
    {
        bool replacing = draft.Tool.Input == "file" && !second ? draft.Attachment != null : Occupied(draft, second);
        if (replacing && !await ConfirmAsync($"Replace input for {new Destination(draft.Tool, second, true).Label}?",
            "The selected input changes only after the file loads successfully.", "Open")) return;
        var request = new { op = "open", id = draft.Tool.Id, paths, background = true };
        if (await RunJobAsync(request, "Opening") is not JsonElement result) return;
        ReceiveInput(draft, result, second);
    }

    private async Task SendAsync(Workspace source, Tool target, bool second)
    {
        var destination = Draft(target);
        if (Occupied(destination, second) && !await ConfirmAsync($"Replace input for {new Destination(target, second, source.Output?.Binary == true).Label}?",
            !second && destination.Attachment != null && source.Output?.Binary == false
                ? "This discards the attached file and any typed text on hold. The original file stays unchanged."
                : "This replaces the selected input directly in memory, without touching the clipboard.", "Replace")) return;
        var data = await CallAsync(new { op = "send", id = source.Tool.Id, target = target.Id, second });
        ReceiveInput(destination, data, second);
    }

    private void ReceiveInput(Workspace draft, JsonElement data, bool second)
    {
        if (!second)
        {
            if (!data.TryGetProperty("file", out _)) draft.HeldEditor = null;
            else if (draft.Attachment == null) draft.HeldEditor = draft.Primary.Content as StackPanel;
        }
        draft.Receive(data, second);
        if (draft.Body != null)
        {
            var slot = second ? draft.Secondary : draft.Primary;
            slot.Content = InputPane(draft, second);
        }
        selectedTool = draft.Tool;
        if (workbench.Visibility != Visibility.Visible) GoTo(1);
        else RenderWorkbench(draft);
        workbench.ChangeView(null, 0, null);
        FocusInput(draft);
        string message = data.TryGetProperty("bom", out var bom) && bom.GetBoolean()
            ? "Loaded without the UTF-8 byte order mark. Review the options before running."
            : "Input loaded. Review the options before running.";
        Notify(message, InfoBarSeverity.Success);
    }

    private async Task<Destination?> PickDestinationAsync(string title, string message, IEnumerable<Tool> candidates, bool raw)
    {
        if (hostDialog || hostClosing) return null;
        var options = candidates.SelectMany(t => t.Second == null
            ? new[] { new Destination(t, false, raw) }
            : new[] { new Destination(t, false, raw), new Destination(t, true, false) }).ToArray();
        var query = new TextBox { PlaceholderText = "Find a destination…", MaxLength = 256, IsSpellCheckEnabled = false };
        var list = new ListView { MaxHeight = 245, ItemContainerStyle = StyleFor("ResultItem") };
        var empty = RustyUi.Empty("\uE721", "No matching inputs", "Try another tool name or clear the search.");
        AutomationProperties.SetName(query, "Find a destination");
        AutomationProperties.SetName(list, "Compatible tool inputs");
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme, Title = title, PrimaryButtonText = "Use selection", CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            Content = new StackPanel { Spacing = 10, Children =
            {
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, query, list, empty
            }}
        };
        Destination[] matches = [];
        void Update()
        {
            string[] terms = query.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            matches = options.Where(d => terms.All(term => $"{d.Label} {d.Tool.Tags} {d.Tool.Group} {d.Tool.Help}"
                .Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray();
            list.ItemsSource = matches.Select(d => d.Label).ToArray();
            list.SelectedIndex = matches.Length == 0 ? -1 : 0;
            list.Visibility = ShowIf(matches.Length != 0);
            empty.Visibility = ShowIf(matches.Length == 0);
            dialog.IsPrimaryButtonEnabled = matches.Length > 0;
        }
        query.TextChanged += (_, _) => Update();
        dialog.Opened += (_, _) => query.Focus(FocusState.Programmatic);
        Update();
        hostDialog = true;
        try
        {
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || list.SelectedIndex < 0) return null;
            return matches[list.SelectedIndex];
        }
        finally { hostDialog = false; }
    }
}
