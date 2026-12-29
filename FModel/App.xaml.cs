using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using AdonisUI.Controls;
using Editor;
using FModel.Api;
using FModel.Mcp;
using FModel.Services;
using FModel.Settings;
using FModel.ViewModels;
using Newtonsoft.Json;
using Serilog;
using Serilog.Events;
using Serilog.Sinks.SystemConsole.Themes;
using MessageBox = AdonisUI.Controls.MessageBox;
using MessageBoxImage = AdonisUI.Controls.MessageBoxImage;
using MessageBoxResult = AdonisUI.Controls.MessageBoxResult;

namespace FModel;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App
{
    public string LogFilePath { get; private set; }
    private ProcessStartInfo _restartInfo;

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    [DllImport("winbrand.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern string BrandingFormatString(string format);

    protected override void OnStartup(StartupEventArgs e)
    {
#if DEBUG
        AttachConsole(-1);
#endif
        base.OnStartup(e);
        UserSettings.ImportFromFModel();

        try
        {
            UserSettings.Default = JsonConvert.DeserializeObject<UserSettings>(
                File.ReadAllText(UserSettings.FilePath), JsonNetSerializer.SerializerSettings);
        }
        catch
        {
            UserSettings.Default = new UserSettings();
        }

        var createMe = false;
        if (!Directory.Exists(UserSettings.Default.OutputDirectory))
        {
            var currentDir = AppContext.BaseDirectory;
            try
            {
                var outputDir = Directory.CreateDirectory(Path.Combine(currentDir, "Output"));
                using (File.Create(Path.Combine(outputDir.FullName, Path.GetRandomFileName()), 1, FileOptions.DeleteOnClose))
                {

                }

                UserSettings.Default.OutputDirectory = outputDir.FullName;
            }
            catch (UnauthorizedAccessException exception)
            {
                throw new Exception("CModel cannot create the output directory where it is currently located. Please move CModel.exe to a different location.", exception);
            }
        }

        if (!Directory.Exists(UserSettings.Default.RawDataDirectory))
        {
            createMe = true;
            UserSettings.Default.RawDataDirectory = UserSettings.Default.ExportsDirectory;
        }

        if (!Directory.Exists(UserSettings.Default.PropertiesDirectory))
        {
            createMe = true;
            UserSettings.Default.PropertiesDirectory = UserSettings.Default.ExportsDirectory;
        }

        if (!Directory.Exists(UserSettings.Default.TextureDirectory))
        {
            createMe = true;
            UserSettings.Default.TextureDirectory = UserSettings.Default.ExportsDirectory;
        }

        if (!Directory.Exists(UserSettings.Default.AudioDirectory))
        {
            createMe = true;
            UserSettings.Default.AudioDirectory = UserSettings.Default.ExportsDirectory;
        }

        if (!Directory.Exists(UserSettings.Default.CodeDirectory))
        {
            createMe = true;
            UserSettings.Default.CodeDirectory = UserSettings.Default.ExportsDirectory;
        }

        if (!Directory.Exists(UserSettings.Default.ModelDirectory))
        {
            createMe = true;
            UserSettings.Default.ModelDirectory = UserSettings.Default.ExportsDirectory;
        }

        Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CModel"));
        Directory.CreateDirectory(UserSettings.Default.BackupsDirectory);
        if (createMe) Directory.CreateDirectory(UserSettings.Default.ExportsDirectory);
        Directory.CreateDirectory(UserSettings.Default.LogsDirectory);
        Directory.CreateDirectory(UserSettings.Default.MappingsDirectory);
        CacheService.EnsureDirectories();

#if DEBUG
        LogFilePath = Path.Combine(UserSettings.Default.LogsDirectory, $"CModel-Debug-Log-{DateTime.Now:yyyy-MM-dd}.log");

        var viewerContexts = typeof(Snooper.Hosting.Bridge).Assembly.GetTypes()
            .Concat(typeof(EditorWindow).Assembly.GetTypes())
            .Select(type => type.Name)
            .Append("Snooper")
            .ToHashSet(StringComparer.Ordinal);
#else
        LogFilePath = Path.Combine(UserSettings.Default.LogsDirectory, $"CModel-Log-{DateTime.Now:yyyy-MM-dd}.log");
#endif
        const string template1 = "{Timestamp:yyyy-MM-dd HH:mm:ss} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}";
        const string template2 = "{Timestamp:yyyy-MM-dd HH:mm:ss} [{Level:u3}] [{ClassName}] {ObjectPath}: {Message:lj}{NewLine}{Exception}";

        Log.Logger = new LoggerConfiguration()
#if DEBUG
            .MinimumLevel.Verbose()
#endif
            .Enrich.FromLogContext()
            .Enrich.WithProperty("SourceContext", "FModel")
#if DEBUG
            .Filter.ByExcluding(e => UserSettings.Default.SuppressViewerLogs && e.Level < LogEventLevel.Fatal &&
                e.Properties.TryGetValue("SourceContext", out var source) &&
                source is ScalarValue { Value: string context } &&
                viewerContexts.Contains(context))
#endif
            .WriteTo.Logger(lc => lc
                .Filter.ByExcluding(IsConversionLibrary)
                .WriteTo.Console(outputTemplate: template1, theme: AnsiConsoleTheme.Literate)
                .WriteTo.File(outputTemplate: template1, path: LogFilePath, shared: true))
            .WriteTo.Logger(lc => lc
                .Filter.ByIncludingOnly(IsConversionLibrary)
                .WriteTo.Console(outputTemplate: template2, theme: AnsiConsoleTheme.Literate)
                .WriteTo.File(outputTemplate: template2, path: LogFilePath, shared: true))
            .MinimumLevel.Override("CUE4Parse_Conversion", LogEventLevel.Verbose)
            .WriteTo.Sink(ImGuiSink.Instance)
            .CreateLogger();
        CUE4Parse.CUE4ParseLog.UseLogger(Log.Logger);

        CacheService.MigrateLegacyFiles();
        Log.Information("Version {Version} ({CommitId})", Constants.APP_VERSION, Constants.APP_COMMIT_ID);
        Log.Information("{OS}", GetOperatingSystemProductName());
        Log.Information("{RuntimeVer}", RuntimeInformation.FrameworkDescription);
        Log.Information("Culture {SysLang}", CultureInfo.CurrentCulture);

        static bool IsConversionLibrary(LogEvent e) =>
            e.Properties.TryGetValue("SourceContext", out var sc) &&
            sc.ToString().Contains("CUE4Parse_Conversion");

        McpServer.Instance.Start();
    }

    public void Restart()
    {
        var path = Path.GetFullPath(Environment.GetCommandLineArgs()[0]);
        var isDll = path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        _restartInfo = new ProcessStartInfo
        {
            FileName = isDll ? "dotnet" : path,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        if (isDll)
            _restartInfo.ArgumentList.Add(path);

        Shutdown();
    }

    private void AppExit(object sender, ExitEventArgs e)
    {
        McpServer.Instance.Stop();
        SnooperViewModel.Instance.Dispose();
        Log.Information("––––––––––––––––––––––––––––––––––––––––––––––––––––––––––––––––––––––––––");
        Log.CloseAndFlush();
        UserSettings.Save();
        if (_restartInfo != null) Process.Start(_restartInfo);
        Environment.Exit(0);
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("{Exception}", e.Exception);

        var messageBox = new MessageBoxModel
        {
            Text = $"An unhandled {e.Exception.GetBaseException().GetType()} occurred: {e.Exception.Message}",
            Caption = "Fatal Error",
            Icon = MessageBoxImage.Error,
            Buttons =
            [
                MessageBoxButtons.Custom("Reset Settings", EErrorKind.ResetSettings),
                MessageBoxButtons.Custom("Restart", EErrorKind.Restart),
                MessageBoxButtons.Custom("OK", EErrorKind.Ignore)
            ],
            IsSoundEnabled = false
        };

        MessageBox.Show(messageBox);
        if (messageBox.Result == MessageBoxResult.Custom && (EErrorKind) messageBox.ButtonPressed.Id != EErrorKind.Ignore)
        {
            if ((EErrorKind) messageBox.ButtonPressed.Id == EErrorKind.ResetSettings)
                UserSettings.Delete();

            Restart();
        }

        e.Handled = true;
    }

    private string GetOperatingSystemProductName()
    {
        var productName = string.Empty;
        try
        {
            productName = BrandingFormatString("%WINDOWS_LONG%");
        }
        catch
        {
            // ignored
        }

        if (string.IsNullOrEmpty(productName))
            productName = Environment.OSVersion.VersionString;

        return $"{productName} ({(Environment.Is64BitOperatingSystem ? "64" : "32")}-bit)";
    }
}
