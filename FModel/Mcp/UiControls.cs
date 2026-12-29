using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;

namespace FModel.Mcp;

/// <summary>
/// describes the controls that are on screen and uses them, without moving the mouse.
/// Everything here must run on the interface thread.
/// </summary>
public static class UiControls
{
    private const int MaxNameLength = 120;

    private sealed class Id(int value)
    {
        public int Value { get; } = value;
    }

    private static readonly ConditionalWeakTable<UIElement, Id> _ids = new();
    private static readonly Dictionary<int, WeakReference<UIElement>> _elements = new();

    /// <summary>the automation peers of check boxes change their state without raising Click, this behaves like the mouse</summary>
    private static readonly Action<ButtonBase> _onClick = typeof(ButtonBase)
        .GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.CreateDelegate<Action<ButtonBase>>();

    private static int _lastId;

    public static string Describe(string window, string filter, int maxItems)
    {
        var sb = new StringBuilder();
        var count = 0;
        var found = false;
        foreach (var root in Roots())
        {
            var title = root is Window w ? w.Title : "Menu or popup";
            if (!string.IsNullOrEmpty(window) && root is Window && !title.Contains(window, StringComparison.OrdinalIgnoreCase)) continue;

            found = true;
            sb.AppendLine($"# {title}");
            Walk(root, 1, false);
        }

        if (!found) return $"No open window contains '{window}'.";
        if (count >= maxItems) sb.AppendLine($"... stopped after {maxItems} items, use filter or window to narrow this down.");
        return sb.ToString().TrimEnd();

        void Walk(DependencyObject node, int depth, bool named)
        {
            if (count >= maxItems || node is UIElement { IsVisible: false } or ScrollBar) return;

            var line = node is UIElement element ? DescribeElement(element, named) : null;
            if (line != null)
            {
                named |= node is not (ListBox or TabControl or ToolBar);
                if (string.IsNullOrEmpty(filter) || line.Contains(filter, StringComparison.OrdinalIgnoreCase))
                {
                    sb.Append(' ', depth * 2).AppendLine(line);
                    count++;
                }
                depth++;
            }

            if (node is TextBoxBase or TextEditor) return;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                Walk(VisualTreeHelper.GetChild(node, i), depth, named);
        }
    }

    /// <summary>windows, then the menus and popups that are open</summary>
    private static IEnumerable<UIElement> Roots()
    {
        var windows = Application.Current.Windows.OfType<Window>().Where(x => x.IsVisible).ToArray();
        var popups = PresentationSource.CurrentSources.OfType<PresentationSource>()
            .Select(x => x.RootVisual).OfType<UIElement>().Where(x => x is not Window && x.IsVisible && x.GetType().Name == "PopupRoot");
        return windows.Concat(popups).ToArray();
    }

    private static string DescribeElement(UIElement element, bool named)
    {
        var (type, value) = element switch
        {
            CheckBox x => ("checkbox", x.IsChecked == true ? "checked" : "unchecked"),
            RadioButton x => ("radio button", x.IsChecked == true ? "selected" : "not selected"),
            ToggleButton x => ("toggle button", x.IsChecked == true ? "on" : "off"),
            ButtonBase => ("button", null),
            TextBox x => ("text box", $"\"{Shorten(x.Text)}\""),
            TextEditor x => ("document", $"{x.Document?.TextLength ?? 0} characters, use read_tab"),
            ComboBox x => ("combo box", $"\"{Shorten(x.SelectedItem is ComboBoxItem item ? TextOf(item) : x.SelectedItem?.ToString())}\", {x.Items.Count} items"),
            Slider x => ("slider", FormattableString.Invariant($"{x.Value} from {x.Minimum} to {x.Maximum}")),
            MenuItem x => ("menu item", x.IsCheckable ? x.IsChecked ? "checked" : "unchecked" : x.HasItems ? "submenu" : null),
            TabItem x => ("tab", x.IsSelected ? "selected" : null),
            ListBoxItem x => ("item", x.IsSelected ? "selected" : null),
            TreeViewItem x => ("tree item", x.IsExpanded ? "expanded" : x.HasItems ? "collapsed" : null),
            ListBox x => ("list", $"{x.Items.Count} items"),
            Expander x => ("expander", x.IsExpanded ? "expanded" : "collapsed"),
            TextBlock when !named => ("text", null),
            _ => (null, null)
        };
        if (type == null) return null;

        var name = Shorten(NameOf(element));
        if (element is TextBlock) return name.Length > 0 ? $"text: {name}" : null;

        var line = new StringBuilder($"[{GetId(element)}] {type}");
        if (name.Length > 0) line.Append($" \"{name}\"");
        if (value != null) line.Append($": {value}");
        if (!element.IsEnabled) line.Append(" (disabled)");
        return line.ToString();
    }

    private static string NameOf(UIElement element)
    {
        if (AutomationProperties.GetName(element) is { Length: > 0 } name) return name;

        var text = element switch
        {
            TextBlock x => TextOf(x),
            HeaderedItemsControl { Header: string x } => x,
            HeaderedContentControl { Header: string x } => x,
            ContentControl { Content: string x } => x,
            TextBoxBase or ComboBox or Slider or TextEditor or ListBox => null,
            _ => TextOf(element)
        };
        if (!string.IsNullOrWhiteSpace(text)) return text;

        return element is FrameworkElement framework
            ? framework.ToolTip as string ?? (framework is ContentControl { Content: { } content } and not Expander && content is not UIElement ? content.ToString() : framework.Name)
            : string.Empty;
    }

    private static string TextOf(DependencyObject node)
    {
        var parts = new List<string>();
        Collect(node);
        return string.Join(" ", parts);

        void Collect(DependencyObject current)
        {
            if (current is UIElement { IsVisible: false } || parts.Count > 8) return;
            if (current is TextBlock block)
            {
                // Text is empty when the block is made of several runs
                var text = block.Text.Length > 0 ? block.Text : new System.Windows.Documents.TextRange(block.ContentStart, block.ContentEnd).Text;
                if (!string.IsNullOrWhiteSpace(text)) parts.Add(text.Trim());
                return;
            }
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(current); i++)
                Collect(VisualTreeHelper.GetChild(current, i));
        }
    }

    private static string Shorten(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        text = text.ReplaceLineEndings(" ").Trim();
        return text.Length > MaxNameLength ? text[..MaxNameLength] + "..." : text;
    }

    private static int GetId(UIElement element)
    {
        if (_ids.TryGetValue(element, out var id)) return id.Value;

        id = new Id(++_lastId);
        _ids.Add(element, id);
        _elements[id.Value] = new WeakReference<UIElement>(element);
        if (_lastId % 5000 == 0)
        {
            foreach (var dead in _elements.Where(x => !x.Value.TryGetTarget(out _)).Select(x => x.Key).ToArray())
                _elements.Remove(dead);
        }
        return id.Value;
    }

    public static UIElement Find(int id)
    {
        if (!_elements.TryGetValue(id, out var reference) || !reference.TryGetTarget(out var element) || !element.IsVisible)
            throw new McpException($"Control {id} is not on screen anymore. Call ui_snapshot again.");
        return element;
    }

    public static void Use(UIElement element, string action, string value)
    {
        if (!element.IsEnabled && action is not ("scroll_up" or "scroll_down"))
            throw new McpException("This control is disabled.");

        switch (action)
        {
            case "click":
                Click(element);
                break;
            case "double_click":
                Click(element);
                DoubleClick(element);
                break;
            case "right_click":
                OpenContextMenu(element);
                break;
            case "set_value":
                SetValue(element, value ?? throw new McpException("'value' is required."));
                break;
            case "expand":
            case "collapse":
                Expand(element, action == "expand");
                break;
            case "focus":
                Window.GetWindow(element)?.Activate();
                element.Focus();
                break;
            case "scroll_up":
            case "scroll_down":
                var viewer = Descendant<ScrollViewer>(element) ?? Ancestor<ScrollViewer>(element) ?? throw new McpException("Nothing scrolls here.");
                if (action == "scroll_up") viewer.PageUp();
                else viewer.PageDown();
                break;
            default:
                throw new McpException($"Unknown action '{action}'.");
        }
    }

    private static void Click(UIElement element)
    {
        switch (element)
        {
            case ListBoxItem item:
                if (ItemsControl.ItemsControlFromItemContainer(item) is ListBox { SelectionMode: not SelectionMode.Single } list) list.UnselectAll();
                item.IsSelected = true;
                item.Focus();
                return;
            case TabItem tab:
                tab.IsSelected = true;
                return;
            case TreeViewItem tree:
                tree.IsSelected = true;
                return;
            case ComboBox combo:
                combo.IsDropDownOpen = !combo.IsDropDownOpen;
                return;
            case Expander expander:
                expander.IsExpanded = !expander.IsExpanded;
                return;
            case TextBoxBase or TextEditor:
                element.Focus();
                return;
            case ButtonBase button:
                _onClick(button);
                return;
        }

        var peer = UIElementAutomationPeer.CreatePeerForElement(element) ?? throw new McpException("This control cannot be clicked, try window_input.");
        if (peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke) invoke.Invoke();
        else if (peer.GetPattern(PatternInterface.Toggle) is IToggleProvider toggle) toggle.Toggle();
        else if (peer.GetPattern(PatternInterface.SelectionItem) is ISelectionItemProvider selection) selection.Select();
        else if (peer.GetPattern(PatternInterface.ExpandCollapse) is IExpandCollapseProvider expand)
        {
            if (expand.ExpandCollapseState == ExpandCollapseState.Expanded) expand.Collapse();
            else expand.Expand();
        }
        else throw new McpException("This control cannot be clicked, try window_input.");
    }

    private static void DoubleClick(UIElement element)
    {
        Raise(element);
        // the app listens on the list, not on its items
        if (ItemsControl.ItemsControlFromItemContainer(element) is { } owner) Raise(owner);

        void Raise(UIElement target) => target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = Control.MouseDoubleClickEvent,
            Source = element
        });
    }

    private static void OpenContextMenu(UIElement element)
    {
        if (element is ListBoxItem { IsSelected: false }) Click(element);

        for (DependencyObject current = element; current != null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is not FrameworkElement { ContextMenu: { } menu } owner) continue;

            menu.PlacementTarget = owner;
            menu.Placement = PlacementMode.Center;
            menu.IsOpen = true;
            return;
        }

        throw new McpException("This control has no right click menu.");
    }

    private static void SetValue(UIElement element, string value)
    {
        switch (element)
        {
            case TextBox { IsReadOnly: false } box:
                box.Focus();
                box.Text = value;
                box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
                break;
            case Slider slider when double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var number):
                slider.Value = Math.Clamp(number, slider.Minimum, slider.Maximum);
                break;
            case ToggleButton toggle when bool.TryParse(value, out var state):
                if (toggle.IsChecked != state) Click(toggle); // a click also runs what the app does when it changes
                break;
            case ComboBox combo:
            {
                var items = combo.Items.Cast<object>().ToArray();
                var index = Array.FindIndex(items, x => string.Equals(DisplayOf(x), value, StringComparison.OrdinalIgnoreCase));
                if (index < 0) index = Array.FindIndex(items, x => DisplayOf(x)?.Contains(value, StringComparison.OrdinalIgnoreCase) == true);
                if (index < 0) throw new McpException($"No item matches '{value}'. Items: {string.Join(", ", items.Take(60).Select(DisplayOf))}");
                combo.SelectedIndex = index;
                break;
            }
            default:
                throw new McpException("This value cannot be set here.");
        }

        static string DisplayOf(object item) => item is ContentControl { Content: { } content } ? content.ToString() : item?.ToString();
    }

    private static void Expand(UIElement element, bool expand)
    {
        switch (element)
        {
            case Expander expander:
                expander.IsExpanded = expand;
                break;
            case TreeViewItem tree:
                tree.IsExpanded = expand;
                break;
            case ComboBox combo:
                combo.IsDropDownOpen = expand;
                break;
            case MenuItem { HasItems: true } menu:
                menu.IsSubmenuOpen = expand;
                break;
            default:
                throw new McpException("This control cannot be expanded.");
        }
    }

    private static T Ancestor<T>(DependencyObject node) where T : DependencyObject
    {
        for (node = VisualTreeHelper.GetParent(node); node != null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is T match) return match;
        }
        return null;
    }

    private static T Descendant<T>(DependencyObject node) where T : DependencyObject
    {
        if (node is T self) return self;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            if (Descendant<T>(VisualTreeHelper.GetChild(node, i)) is { } match) return match;
        }
        return null;
    }
}
