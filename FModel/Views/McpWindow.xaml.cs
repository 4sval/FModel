using System;
using System.Runtime.InteropServices;
using System.Windows;
using FModel.Mcp;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FModel.Views;

public partial class McpWindow
{
    private static McpServer Server => McpServer.Instance;

    public McpWindow()
    {
        DataContext = Server;
        InitializeComponent();

        EnabledCheckBox.IsChecked = Server.Config.Enabled;
        PortTextBox.Text = Server.Config.Port.ToString();
    }

    private void OnEnabledClick(object sender, RoutedEventArgs e)
    {
        Server.Config.Enabled = EnabledCheckBox.IsChecked == true;
        Server.Config.Save();
        Server.Restart();
    }

    private void OnPortClick(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(PortTextBox.Text, out var port) || port is < 1024 or > 65535)
        {
            Feedback.Text = "The port must be a number between 1024 and 65535.";
            return;
        }

        Server.Config.Port = port;
        Server.Config.Save();
        Server.Restart();
        Feedback.Text = "Port changed. If you use Claude Code, copy and run the command again.";
    }

    private void OnNewToken(object sender, RoutedEventArgs e)
    {
        Server.Config.RenewToken();
        Server.Config.Save();
        Feedback.Text = "New key created. If you use Claude Code, copy and run the command again.";
    }

    private void OnCopyCommand(object sender, RoutedEventArgs e)
        => Copy($"claude mcp add --scope user --transport http cmodel {Server.Config.Url} --header \"Authorization: Bearer {Server.Config.Token}\"", "Command copied.");

    private void OnCopyConfig(object sender, RoutedEventArgs e) => Copy(new JObject
    {
        ["mcpServers"] = new JObject
        {
            ["cmodel"] = new JObject
            {
                ["command"] = Environment.ProcessPath,
                ["args"] = new JArray(McpStdioBridge.Argument)
            }
        }
    }.ToString(Formatting.Indented), "Config copied.");

    private void Copy(string text, string feedback)
    {
        try
        {
            Clipboard.SetText(text);
            Feedback.Text = feedback;
        }
        catch (ExternalException)
        {
            Feedback.Text = "The clipboard is used by another program, try again.";
        }
    }
}
