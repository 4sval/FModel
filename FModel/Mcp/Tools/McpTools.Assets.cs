using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FModel.ViewModels;

namespace FModel.Mcp;

public static partial class McpTools
{
    private const int DefaultTextLength = 20000;
    private const int MaxTextLength = 100000;

    private static IEnumerable<McpTool> AssetTools() =>
    [
        Write("open_asset", "Opens a package or file in a tab and returns its content (packages are shown as JSON). Also previews it like a double click does: textures appear as tab images (get_tab_image), sounds start in the audio player, and meshes, materials, animations or maps open in the 3D viewer if their preview setting is on.",
            Schema.Object(
                ("path", Schema.String("File path, or just its name if it is unique").Required()),
                ("view", Schema.Enum("properties (default), metadata: package header, decompile: Blueprint or Verse code as pseudo C++", ["properties", "metadata", "decompile"])),
                ("object", Schema.String("Name or index of one export to focus on, useful for huge packages")),
                ("new_tab", Schema.Bool("Open in a new tab instead of replacing the current one")),
                ("offset", Schema.Int("First character to return")),
                ("max_chars", Schema.Int($"Maximum characters to return, {DefaultTextLength} by default, up to {MaxTextLength}")),
                WaitSeconds), OpenAssetAsync),
        Read("read_tab", "Reads the text of an open tab, or finds text in it. Use offset to continue a long document.",
            Schema.Object(
                ("tab", TabIndex),
                ("offset", Schema.Int("First character to return")),
                ("max_chars", Schema.Int($"Maximum characters to return, {DefaultTextLength} by default, up to {MaxTextLength}")),
                ("find", Schema.String("Return only the lines matching this text or regular expression, with line numbers")),
                ("context_lines", Schema.Int("Lines to show around each match, 0 by default"))), ReadTabAsync),
        Read("get_tab_image", "Returns an image of an open tab (textures, sprites, icons) as a picture.",
            Schema.Object(
                ("tab", TabIndex),
                ("image", Schema.Int("Image index in the tab, the selected image by default")),
                ("max_size", Schema.Int("Longest side in pixels, 1024 by default, up to 2048"))), GetTabImageAsync),
        Destructive("manage_tabs", "Selects, opens or closes tabs, or changes the image shown in a tab. Returns the tab list.",
            Schema.Object(
                ("action", Schema.Enum("What to do", ["list", "select", "new", "close", "close_others", "close_all", "select_image"]).Required()),
                ("tab", TabIndex),
                ("image", Schema.Int("Image index, for select_image"))), ManageTabsAsync),
        Destructive("save_tab", "Saves what a tab shows. Without a path it goes to the user's export folders, like the Save buttons.",
            Schema.Object(
                ("content", Schema.Enum("What to save", ["text", "image", "all_images"]).Required()),
                ("tab", TabIndex),
                ("path", Schema.String("Optional full path. Text: .json, .txt, .cpp, .ini, .xml, .csv, .lua or .verse. Image: .png")),
                ("overwrite", Schema.Bool("Replace the file at path if it exists"))), SaveTabAsync)
    ];

    private static Newtonsoft.Json.Linq.JObject TabIndex => Schema.Int("Tab index from get_status, the selected tab by default");

    /// <summary>must run on the interface thread</summary>
    private static object[] DescribeTabs() => Cue.TabControl.TabsItems.Select((x, i) => (object) new
    {
        Index = i,
        Title = x.Header,
        Path = x.Entry?.Path,
        Selected = x == Cue.TabControl.SelectedTab,
        TextLength = x.Document?.TextLength ?? 0,
        Images = x.Images.Count > 0 ? x.Images.Select(image => image.ExportName ?? image.Name).ToArray() : null
    }).ToArray();

    /// <summary>must run on the interface thread</summary>
    private static TabItem GetTab(McpArguments args)
    {
        var tabs = Cue.TabControl.TabsItems;
        if (!args.Has("tab"))
            return Cue.TabControl.SelectedTab ?? throw new McpException("No tab is open.");

        var index = args.Int("tab", 0, int.MinValue);
        return index >= 0 && index < tabs.Count ? tabs[index] : throw new McpException($"There is no tab {index}, {tabs.Count} are open.");
    }

    private static async Task<McpResult> OpenAssetAsync(McpArguments args)
    {
        RequireReady();
        var file = FindFile(args.Required("path"));
        var view = args.String("view", "properties");
        var target = args.String("object");
        var newTab = args.Bool("new_tab");
        if (view is not ("properties" or "metadata" or "decompile"))
            throw new McpException($"Unknown view '{view}'.");
        if (view != "properties" && !file.IsUePackage)
            throw new McpException($"The {view} view only works with packages (.uasset, .umap).");

        await OnUi(() =>
        {
            // these views always work in a tab
            if (Cue.TabControl.HasNoTabs) Cue.TabControl.AddTab();
        }).ConfigureAwait(false);

        var decompiled = true;
        return await WorkAsync(args, () => Worker.Begin(cancellationToken =>
        {
            switch (view)
            {
                case "metadata":
                    Cue.ShowMetadata(file);
                    break;
                case "decompile":
                    decompiled = Cue.Decompile(file);
                    break;
                default:
                    if (target != null) Cue.ExtractAndScroll(cancellationToken, file.Path, target);
                    else Cue.Extract(cancellationToken, file, newTab);
                    break;
            }
        }), async log =>
        {
            if (!decompiled)
                return McpResult.Error($"{file.Path} does not contain a class that can be decompiled.{log}");

            return await OnUi(() =>
            {
                var tab = Cue.TabControl.SelectedTab;
                var header = new StringBuilder($"{file.Path} ({FormatSize(file.Size)}) in tab {Cue.TabControl.TabsItems.IndexOf(tab)}");
                if (!string.IsNullOrEmpty(tab.TitleExtra)) header.Append($", {tab.TitleExtra}");
                if (tab.Images.Count > 0) header.Append($"\nImages: {string.Join(", ", tab.Images.Select((x, i) => $"{i}: {x.ExportName ?? x.Name}"))} (use get_tab_image to see them)");

                var result = McpResult.Text(header.Append(log).ToString());
                return tab.Document is { TextLength: > 0 } ? result.AddText(Slice(tab.Document.Text, args)) : result.AddText("This file has no text to show.");
            }).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    private static string Slice(string text, McpArguments args)
    {
        var offset = Math.Min(args.Int("offset", 0), text.Length);
        var length = Math.Min(args.Int("max_chars", DefaultTextLength, 1, MaxTextLength), text.Length - offset);
        var slice = text.Substring(offset, length);
        var end = offset + length;
        return offset == 0 && end == text.Length ? slice : $"{slice}\n\n[characters {offset} to {end} of {text.Length}{(end < text.Length ? $", use read_tab with offset {end} to continue" : "")}]";
    }

    private static async Task<McpResult> ReadTabAsync(McpArguments args)
    {
        RequireWindow();
        var (title, text) = await OnUi(() =>
        {
            var tab = GetTab(args);
            return (tab.Header, tab.Document?.Text ?? string.Empty);
        }).ConfigureAwait(false);

        if (args.String("find") is not { Length: > 0 } find)
            return McpResult.Text($"{title}\n\n{Slice(text, args)}");

        Regex regex;
        try
        {
            regex = new Regex(find, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        }
        catch (ArgumentException)
        {
            regex = new Regex(Regex.Escape(find), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        }

        const int maxMatches = 100;
        var context = args.Int("context_lines", 0, 0, 20);
        var lines = text.Split('\n');
        var matches = Enumerable.Range(0, lines.Length).Where(i => regex.IsMatch(lines[i])).ToArray();
        var sb = new StringBuilder($"{title}: {matches.Length} matching lines{(matches.Length > maxMatches ? $", showing the first {maxMatches}" : "")}\n");
        var next = 0;
        foreach (var match in matches.Take(maxMatches))
        {
            var from = Math.Max(next, match - context);
            next = Math.Min(lines.Length, match + context + 1);
            if (context > 0 && from > 0) sb.AppendLine("...");
            for (var i = from; i < next; i++)
            {
                var line = lines[i].TrimEnd('\r');
                sb.AppendLine($"{i + 1}: {(line.Length > 500 ? line[..500] + "..." : line)}");
            }
        }
        return McpResult.Text(sb.ToString());
    }

    /// <summary>must run on the interface thread</summary>
    private static TabImage GetImage(McpArguments args, TabItem tab)
    {
        if (tab.Images.Count == 0) throw new McpException($"'{tab.Header}' has no image.");
        if (!args.Has("image")) return tab.SelectedImage ?? tab.Images[0];

        var index = args.Int("image", 0, int.MinValue);
        return index >= 0 && index < tab.Images.Count ? tab.Images[index] : throw new McpException($"There is no image {index}, the tab has {tab.Images.Count}.");
    }

    private static async Task<McpResult> GetTabImageAsync(McpArguments args)
    {
        RequireWindow();
        var maxSize = args.Int("max_size", 1024, 64, 2048);
        return await OnUi(() =>
        {
            var image = GetImage(args, GetTab(args));
            if (image.Image == null) throw new McpException("This image could not be decoded.");

            var info = $"{image.ExportName ?? image.Name}, {image.Image.PixelWidth}x{image.Image.PixelHeight}{(image.TextureFormat is { } format ? $", {format}" : "")}{(image.MipCount is { } mips ? $", {mips} mips" : "")}";
            return McpResult.Text(info).AddPng(EncodePng(image.Image, maxSize));
        }).ConfigureAwait(false);
    }

    private static byte[] EncodePng(BitmapSource source, int maxSize = int.MaxValue)
    {
        var longest = Math.Max(source.PixelWidth, source.PixelHeight);
        if (longest > maxSize)
        {
            var scale = (double) maxSize / longest;
            source = new TransformedBitmap(source, new ScaleTransform(scale, scale));
        }

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static async Task<McpResult> ManageTabsAsync(McpArguments args)
    {
        RequireWindow();
        return await OnUi(() =>
        {
            var tabs = Cue.TabControl;
            var action = args.Required("action");
            if (action is "close" or "close_others" or "close_all" && !Main.Status.IsReady)
                throw new McpException("CModel is busy, tabs cannot be closed right now.");

            switch (action)
            {
                case "list":
                    break;
                case "select":
                    tabs.SelectedTab = GetTab(args);
                    Main.IsAssetsExplorerVisible = false;
                    break;
                case "new":
                    if (!tabs.CanAddTabs) throw new McpException("Too many tabs are open, close some first.");
                    tabs.AddTab();
                    break;
                case "close":
                    tabs.RemoveTab(GetTab(args));
                    break;
                case "close_others":
                    var kept = GetTab(args);
                    tabs.SelectedTab = kept;
                    tabs.RemoveOtherTabs(kept);
                    break;
                case "close_all":
                    tabs.RemoveAllTabs();
                    break;
                case "select_image":
                    var tab = GetTab(args);
                    tab.SelectedImage = GetImage(args, tab);
                    tabs.SelectedTab = tab;
                    Main.IsAssetsExplorerVisible = false;
                    break;
                default:
                    throw new McpException($"Unknown action '{action}'.");
            }
            return McpResult.Json(DescribeTabs());
        }).ConfigureAwait(false);
    }

    private static async Task<McpResult> SaveTabAsync(McpArguments args)
    {
        RequireWindow();
        var content = args.Required("content");
        if (content is not ("text" or "image" or "all_images"))
            throw new McpException($"Unknown content '{content}'.");
        if (content == "all_images" && args.Has("path"))
            throw new McpException("'path' can only be used for a single image.");

        var mark = McpLog.Mark();
        return await OnUi(() =>
        {
            var tab = GetTab(args);
            if (content == "text")
            {
                if (tab.Document is not { TextLength: > 0 }) throw new McpException($"'{tab.Header}' has no text.");
                if (args.String("path") is { } textPath)
                {
                    textPath = CheckOutputPath(args, textPath, ".json", ".txt", ".cpp", ".ini", ".xml", ".csv", ".lua", ".verse");
                    File.WriteAllText(textPath, tab.Document.Text);
                    return McpResult.Text($"Saved {textPath}");
                }

                if (tab.TitleExtra == "Decompiled") tab.SaveDecompiled(true);
                else tab.SaveProperty(true);
                return McpResult.Text($"Done.{Printed(mark)}");
            }

            var image = GetImage(args, tab);
            if (args.String("path") is { } imagePath)
            {
                if (image.Image == null) throw new McpException("This image could not be decoded.");
                imagePath = CheckOutputPath(args, imagePath, ".png");
                File.WriteAllBytes(imagePath, EncodePng(image.Image));
                return McpResult.Text($"Saved {imagePath}");
            }

            var selected = tab.SelectedImage;
            foreach (var current in content == "all_images" ? tab.Images.ToArray() : [image])
            {
                tab.SelectedImage = current;
                tab.SaveImage();
            }
            tab.SelectedImage = selected;
            return McpResult.Text($"Done.{Printed(mark)}");
        }).ConfigureAwait(false);
    }
}
