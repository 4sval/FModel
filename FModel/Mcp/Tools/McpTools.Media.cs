using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AdonisUI.Controls;
using FModel.Settings;
using FModel.ViewModels;
using FModel.Views;
using SkiaSharp;

namespace FModel.Mcp;

public static partial class McpTools
{
    private static IEnumerable<McpTool> MediaTools() =>
    [
        Write("audio_player", "Controls the audio player. Open a sound with open_asset to add it to the playlist, or add a file from disk. Returns the playlist.",
            Schema.Object(
                ("action", Schema.Enum("What to do", ["status", "play_pause", "stop", "next", "previous", "select", "seek", "volume", "add_file", "remove", "save", "save_all"]).Required()),
                ("index", Schema.Int("Playlist index, for select, remove and save. The selected sound by default")),
                ("value", Schema.Number("Percentage from 0 to 100, for seek and volume")),
                ("path", Schema.String("Audio file to add, or where to save the sound (same extension as in the playlist). Save uses the audio export folder by default")),
                ("overwrite", Schema.Bool("Replace the file at path if it exists"))), AudioPlayerAsync),
        Write("merge_images", "Combines image files into one PNG laid out in rows, like the Image Merger.",
            Schema.Object(
                ("images", Schema.Strings("Full paths of the images, in order").Required()),
                ("output", Schema.String("Full path of the .png to create").Required()),
                ("images_per_row", Schema.Int("Automatic by default")),
                ("margin", Schema.Int("Pixels between images, 5 by default")),
                ("overwrite", Schema.Bool("Replace the output file if it exists"))), MergeImagesAsync)
    ];

    private static async Task<McpResult> AudioPlayerAsync(McpArguments args)
    {
        RequireWindow();
        return await OnUi(() =>
        {
            var player = Main.AudioPlayer;
            var playlist = player.AudioFilesView.Cast<AudioFile>().ToArray();
            var action = args.Required("action");

            AudioFile Target()
            {
                if (playlist.Length == 0) throw new McpException("The playlist is empty.");
                if (!args.Has("index")) return player.SelectedAudioFile ?? playlist[0];
                var index = args.Int("index", 0, int.MinValue);
                return index >= 0 && index < playlist.Length ? playlist[index] : throw new McpException($"There is no sound {index}, the playlist has {playlist.Length}.");
            }

            double Percentage() => args.Double("value") is { } value && value >= 0 && value <= 100 ? value : throw new McpException("'value' must be between 0 and 100.");

            switch (action)
            {
                case "status":
                    break;
                case "play_pause":
                    Target();
                    player.PlayPauseOnStart();
                    break;
                case "stop":
                    player.Stop();
                    break;
                case "next":
                    Target();
                    player.Next();
                    break;
                case "previous":
                    Target();
                    player.Previous();
                    break;
                case "select":
                    player.SelectedAudioFile = Target();
                    player.PlayPauseOnForce();
                    break;
                case "seek":
                    player.SkipTo(Percentage() / 100);
                    break;
                case "volume":
                    UserSettings.Default.AudioPlayerVolume = (float) Percentage();
                    player.Volume();
                    break;
                case "add_file":
                {
                    var path = args.Required("path");
                    if (!File.Exists(path)) throw new McpException($"'{path}' does not exist.");
                    if (!Path.HasExtension(path)) throw new McpException("The audio file needs an extension.");

                    Helper.OpenWindow<AdonisWindow>("Audio Player", () => new AudioPlayer().Show());
                    player.AddToPlaylist(path);
                    break;
                }
                case "remove":
                    player.SelectedAudioFile = Target();
                    player.Remove();
                    break;
                case "save":
                {
                    var file = Target();
                    if (args.String("path") is { } path)
                    {
                        // the data keeps its format, so the extension cannot be anything else
                        path = CheckOutputPath(args, path, $".{file.Extension}");
                        File.WriteAllBytes(path, file.Data);
                        return McpResult.Text($"Saved {path}");
                    }

                    player.Save(file, true);
                    return McpResult.Text($"Saved {file.FilePath}");
                }
                case "save_all":
                    Target();
                    player.SavePlaylist();
                    return McpResult.Text($"Saved {playlist.Length} sounds:\n{string.Join('\n', playlist.Select(x => x.FilePath))}");
                default:
                    throw new McpException($"Unknown action '{action}'.");
            }

            return McpResult.Json(new
            {
                Playing = player.PlayedFile.FileName,
                State = player.PlayedFile.PlaybackState,
                Position = player.PlayedFile.Position.ToString(@"mm\:ss"),
                Duration = player.PlayedFile.Duration.ToString(@"mm\:ss"),
                Volume = UserSettings.Default.AudioPlayerVolume,
                Playlist = player.AudioFilesView.Cast<AudioFile>().Select((x, i) => new
                {
                    Index = i,
                    x.FileName,
                    Size = FormatSize(x.Length),
                    Selected = x == player.SelectedAudioFile
                }).ToArray()
            });
        }).ConfigureAwait(false);
    }

    private static Task<McpResult> MergeImagesAsync(McpArguments args)
    {
        var paths = args.Strings("images");
        if (paths.Length == 0) throw new McpException("'images' is required.");
        if (paths.FirstOrDefault(x => !File.Exists(x)) is { } missing) throw new McpException($"'{missing}' does not exist.");

        var output = CheckOutputPath(args, args.Required("output"), ".png");
        var perRow = args.Int("images_per_row", (int) Math.Ceiling(Math.Sqrt(paths.Length)), 1, 1000);
        var margin = args.Int("margin", 5, 0, 1000);

        return Task.Run(() =>
        {
            var images = new List<SKBitmap>();
            try
            {
                foreach (var path in paths)
                    images.Add(SKBitmap.Decode(path) ?? throw new McpException($"'{path}' is not a supported image."));

                var rows = images.Chunk(perRow).ToArray();
                var width = rows.Max(row => row.Sum(x => x.Width) + margin * (row.Length - 1));
                var height = rows.Sum(row => row.Max(x => x.Height)) + margin * (rows.Length - 1);
                if (width > 32000 || height > 32000 || (long) width * height > 400_000_000)
                    throw new McpException($"The result would be too big ({width}x{height}).");

                using var merged = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
                merged.Erase(SKColors.Transparent);
                using (var canvas = new SKCanvas(merged))
                {
                    var y = 0;
                    foreach (var row in rows)
                    {
                        var x = 0;
                        foreach (var image in row)
                        {
                            canvas.DrawBitmap(image, x, y);
                            x += image.Width + margin;
                        }
                        y += row.Max(image => image.Height) + margin;
                    }
                }

                using var data = merged.Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(output, data.ToArray());
                return McpResult.Text($"Saved {output} ({width}x{height})");
            }
            finally
            {
                foreach (var image in images) image.Dispose();
            }
        });
    }
}
