using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;

namespace FModel.Mcp;

public static partial class McpTools
{
    private static IEnumerable<McpTool> InterfaceTools() =>
    [
        Write("open_window", "Opens one of CModel's windows, or brings it to the front.",
            Schema.Object(("window", Schema.Enum("Which window",
                ["search", "references", "game_selector", "aes_manager", "backup_manager", "archives_info", "3d_viewer", "export_session", "audio_player", "image_merger", "settings", "releases", "about", "claude"]).Required())), OpenWindowAsync),
        Destructive("close_window", "Closes a window other than the main one, like its close button.",
            Schema.Object(("window", Schema.String("Title, or part of it").Required())), CloseWindowAsync),
        Read("screenshot", "Takes a picture of one of CModel's windows, including the 3D viewer and file dialogs.",
            Schema.Object(
                ("window", Schema.String("Title, or part of it. The front window by default")),
                ("max_size", Schema.Int("Longest side in pixels, 1400 by default, up to 2048"))), ScreenshotAsync),
        Read("ui_snapshot", "Lists the controls on screen in CModel's windows, menus and message boxes, with the number to give to ui_action.",
            Schema.Object(
                ("window", Schema.String("Only windows whose title contains this")),
                ("filter", Schema.String("Only controls whose description contains this")),
                ("max_items", Schema.Int("Maximum number of controls, 250 by default, up to 1000"))), SnapshotAsync),
        Destructive("ui_action", "Uses a control from ui_snapshot, without moving the user's mouse. Take a new snapshot afterwards to see the result.",
            Schema.Object(
                ("control", Schema.Int("Control number from ui_snapshot").Required()),
                ("action", Schema.Enum("set_value works on text boxes, combo boxes, sliders, and check boxes (true or false)",
                    ["click", "double_click", "right_click", "set_value", "expand", "collapse", "focus", "scroll_up", "scroll_down"]).Required()),
                ("value", Schema.String("Value for set_value"))), UseControlAsync),
        Destructive("window_input", "Sends real mouse or keyboard input to one of CModel's windows. Meant for the 3D viewer and Windows file dialogs, prefer ui_action elsewhere. This moves the user's mouse and brings the window to the front.",
            Schema.Object(
                ("window", Schema.String("Title, or part of it. The front window by default")),
                ("action", Schema.Enum("What to send", ["click", "double_click", "right_click", "drag", "scroll", "type", "key"]).Required()),
                ("x", Schema.Int("Horizontal position, in pixels of the last screenshot of this window")),
                ("y", Schema.Int("Vertical position, in pixels of the last screenshot of this window")),
                ("to_x", Schema.Int("Where a drag ends")),
                ("to_y", Schema.Int("Where a drag ends")),
                ("button", Schema.Enum("Button for a drag, left by default. In the 3D viewer the right button looks around", ["left", "right", "middle"])),
                ("amount", Schema.Int("Scroll steps, positive is up")),
                ("text", Schema.String("Text to type")),
                ("keys", Schema.String("Key or combination, such as Enter, W or Ctrl+Shift+F")),
                ("hold_ms", Schema.Int("How long to hold the keys, 50 by default, up to 5000"))), SendInputAsync)
    ];

    /// <summary>screenshots can be smaller than the window, positions are converted back with this</summary>
    private static readonly Dictionary<IntPtr, double> _screenshotScales = new();

    private static async Task<McpResult> OpenWindowAsync(McpArguments args)
    {
        RequireWindow();
        var window = args.Required("window");
        var command = window switch
        {
            "game_selector" => "Directory_Selector",
            "aes_manager" => "Directory_AES",
            "backup_manager" => "Directory_Backup",
            "archives_info" => "Directory_ArchivesInfo",
            "3d_viewer" => "Views_3dViewer",
            "export_session" => "Views_ExportSession",
            "audio_player" => "Views_AudioPlayer",
            "image_merger" => "Views_ImageMerger",
            "settings" => "Settings",
            "releases" => "Help_Releases",
            "about" => "Help_About",
            "claude" => "Claude",
            "search" or "references" => null,
            _ => throw new McpException($"Unknown window '{window}'.")
        };

        return await PostAsync(() =>
        {
            if (command != null)
            {
                Main.MenuCommand.Execute(command);
                return;
            }

            Helper.GetWindow<Views.SearchView>("Search For Packages", () => new Views.SearchView().Show())
                .FocusTab(window == "search" ? Views.ESearchViewTab.SearchView : Views.ESearchViewTab.RefView);
        }).ConfigureAwait(false);
    }

    private static async Task<McpResult> CloseWindowAsync(McpArguments args)
    {
        var title = args.Required("window");
        return await PostAsync(() =>
        {
            var window = System.Windows.Application.Current.Windows.OfType<System.Windows.Window>()
                .FirstOrDefault(x => x.IsVisible && x is not MainWindow && x.Title.Contains(title, StringComparison.OrdinalIgnoreCase));
            (window ?? throw new McpException($"No window other than the main one contains '{title}' in its title.")).Close();
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// runs something that may open a dialog, which only returns once the dialog is closed.
    /// So this only waits long enough to report an error, and tells which windows are open.
    /// </summary>
    private static async Task<McpResult> PostAsync(Action action)
    {
        var work = OnUi(action);
        if (await Task.WhenAny(work, Task.Delay(1500)).ConfigureAwait(false) == work)
        {
            await work.ConfigureAwait(false);
            await FlushUiAsync().ConfigureAwait(false);
        }

        var windows = NativeWindows.List().Select(x => x.Title);
        return McpResult.Text($"Done. Open windows: {string.Join(", ", windows)}");
    }

    private static Task<McpResult> ScreenshotAsync(McpArguments args) => Task.Run(() =>
    {
        var window = NativeWindows.Find(args.String("window"));
        var png = NativeWindows.Capture(window, args.Int("max_size", 1400, 200, 2048), out var scale);
        lock (_screenshotScales) _screenshotScales[window.Handle] = scale;
        return McpResult.Text($"{window.Title}. Other windows: {string.Join(", ", NativeWindows.List().Where(x => x.Handle != window.Handle).Select(x => x.Title))}").AddPng(png);
    });

    private static async Task<McpResult> SnapshotAsync(McpArguments args)
        => McpResult.Text(await OnUi(() => UiControls.Describe(args.String("window"), args.String("filter"), args.Int("max_items", 250, 1, 1000))).ConfigureAwait(false));

    private static async Task<McpResult> UseControlAsync(McpArguments args)
    {
        args.Required("control");
        var control = args.Int("control", 0);
        var action = args.Required("action");
        var value = args.String("value");
        return await PostAsync(() => UiControls.Use(UiControls.Find(control), action, value)).ConfigureAwait(false);
    }

    private static Task<McpResult> SendInputAsync(McpArguments args)
    {
        var action = args.Required("action");
        var keys = action == "key" ? ParseKeys(args.Required("keys")) : null;
        var text = action == "type" ? args.Required("text") : null;

        return Task.Run(async () =>
        {
            var window = NativeWindows.Find(args.String("window"));
            double scale;
            lock (_screenshotScales) scale = _screenshotScales.GetValueOrDefault(window.Handle, 1);

            int Position(string name)
            {
                args.Required(name);
                return (int) Math.Round(args.Int(name, 0) / scale);
            }

            NativeWindows.Activate(window);
            window = NativeWindows.List().FirstOrDefault(x => x.Handle == window.Handle) ?? window; // it may have been minimized
            switch (action)
            {
                case "type":
                    NativeWindows.Type(text);
                    break;
                case "key":
                    NativeWindows.Press(keys, args.Int("hold_ms", 50, 0, 5000));
                    break;
                case "click":
                case "double_click":
                    NativeWindows.Mouse(window, Position("x"), Position("y"), "left", action == "click" ? 1 : 2, 0, null);
                    break;
                case "right_click":
                    NativeWindows.Mouse(window, Position("x"), Position("y"), "right", 1, 0, null);
                    break;
                case "scroll":
                    NativeWindows.Mouse(window, Position("x"), Position("y"), "left", 0, args.Int("amount", -3, -50, 50), null);
                    break;
                case "drag":
                    NativeWindows.Mouse(window, Position("x"), Position("y"), args.String("button", "left"), 0, 0, new Point(Position("to_x"), Position("to_y")));
                    break;
                default:
                    throw new McpException($"Unknown action '{action}'.");
            }

            await Task.Delay(200).ConfigureAwait(false);
            return McpResult.Text($"Done. Open windows: {string.Join(", ", NativeWindows.List().Select(x => x.Title))}");
        });
    }

    private static ushort[] ParseKeys(string combination) => combination.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(name =>
    {
        var key = name.ToLowerInvariant() switch
        {
            "ctrl" or "control" => Key.LeftCtrl,
            "shift" => Key.LeftShift,
            "alt" => Key.LeftAlt,
            "enter" => Key.Return,
            "esc" => Key.Escape,
            "backspace" => Key.Back,
            { Length: 1 } digit when char.IsAsciiDigit(digit[0]) => Key.D0 + (digit[0] - '0'),
            "win" or "windows" or "lwin" or "rwin" => throw new McpException("The Windows key is not allowed, input is only meant for CModel."),
            _ => Enum.TryParse<Key>(name, true, out var parsed) ? parsed : throw new McpException($"Unknown key '{name}'.")
        };
        return (ushort) KeyInterop.VirtualKeyFromKey(key);
    }).ToArray();
}
