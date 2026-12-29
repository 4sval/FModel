using System;
using System.Linq;
using FModel.Mcp;

namespace FModel;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // started by an MCP client (Claude Desktop, ...): no window, only relays messages to the running CModel
        if (args.Contains(McpStdioBridge.Argument))
            return McpStdioBridge.Run();

        App.Main();
        return 0;
    }
}
