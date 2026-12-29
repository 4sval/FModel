using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace FModel.Mcp;

/// <summary>
/// plain text copy of the log panel, so a tool can report what CModel printed while it was working
/// </summary>
public static class McpLog
{
    private const int MaxLines = 1000;

    private static readonly object _lock = new();
    private static readonly Queue<string> _lines = new();
    private static readonly StringBuilder _current = new();
    private static long _total;

    public static void Write(string message, bool newLine)
    {
        lock (_lock)
        {
            _current.Append(message);
            if (!newLine) return;

            _lines.Enqueue(_current.ToString().TrimEnd());
            _current.Clear();
            _total++;
            while (_lines.Count > MaxLines) _lines.Dequeue();
        }
    }

    public static long Mark()
    {
        lock (_lock) return _total;
    }

    public static string[] Since(long mark)
    {
        lock (_lock) return _lines.TakeLast((int) Math.Clamp(_total - mark, 0, _lines.Count)).ToArray();
    }

    public static string[] Last(int count)
    {
        lock (_lock) return _lines.TakeLast(count).ToArray();
    }
}
