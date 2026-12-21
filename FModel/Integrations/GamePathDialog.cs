using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.Shell.Common;

namespace FModel.Integrations;

// Custom dialog with "Select folder" button, so we can handle both folders and individual files such as .apk/.xapk
[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed unsafe class GamePathDialog : IFileDialogEvents, IFileDialogControlEvents
{
    private const uint SelectFolder = 1001;
    private const uint Cancelled = 0x800704C7;
    private string _folder;

    public static string Browse(Window owner)
    {
        var dialog = (IFileDialog) new FileOpenDialog();
        var events = new GamePathDialog();
        dialog.Advise(events, out var cookie);
        try
        {
            dialog.SetTitle("Select a game folder or open an Android package");
            dialog.GetOptions(out var options);
            dialog.SetOptions(options | FILEOPENDIALOGOPTIONS.FOS_FORCEFILESYSTEM);
            ((IFileDialogCustomize) dialog).AddPushButton(SelectFolder, "Select folder");

            fixed (char* name = "Android packages (*.apk, *.xapk)", spec = "*.apk;*.xapk")
            {
                dialog.SetFileTypes([new COMDLG_FILTERSPEC { pszName = name, pszSpec = spec }]);
                dialog.Show(new HWND(new WindowInteropHelper(owner).Handle));
            }

            if (events._folder != null)
                return events._folder;

            dialog.GetResult(out var result);
            var path = GetPath(result);
            return AndroidPackage.IsPackage(path) ? path : null;
        }
        catch (COMException ex) when ((uint) ex.HResult == Cancelled)
        {
            return events._folder;
        }
        finally
        {
            dialog.Unadvise(cookie);
            Marshal.FinalReleaseComObject(dialog);
        }
    }

    private static string GetPath(IShellItem item)
    {
        item.GetDisplayName(SIGDN.SIGDN_FILESYSPATH, out var name);
        try
        {
            return name.ToString();
        }
        finally
        {
            Marshal.FreeCoTaskMem((IntPtr) name.Value);
        }
    }

    void IFileDialogControlEvents.OnButtonClicked(IFileDialogCustomize controls, uint id)
    {
        if (id != SelectFolder)
            return;

        var dialog = (IFileDialog) controls;
        string folder = null;
        try
        {
            dialog.GetCurrentSelection(out var selection);
            folder = GetPath(selection);
        }
        catch (COMException)
        {
            // No selection, or the selected shell item has no filesystem path
        }

        if (!Directory.Exists(folder))
        {
            dialog.GetFolder(out var current);
            folder = GetPath(current);
        }

        if (!Directory.Exists(folder))
            return;

        _folder = folder;
        dialog.Close(default);
    }

    void IFileDialogControlEvents.OnItemSelected(IFileDialogCustomize controls, uint id, uint item) { }
    void IFileDialogControlEvents.OnCheckButtonToggled(IFileDialogCustomize controls, uint id, BOOL value) { }
    void IFileDialogControlEvents.OnControlActivating(IFileDialogCustomize controls, uint id) { }
    void IFileDialogEvents.OnFileOk(IFileDialog dialog) { }
    void IFileDialogEvents.OnFolderChanging(IFileDialog dialog, IShellItem folder) { }
    void IFileDialogEvents.OnFolderChange(IFileDialog dialog) { }
    void IFileDialogEvents.OnSelectionChange(IFileDialog dialog) { }
    void IFileDialogEvents.OnTypeChange(IFileDialog dialog) { }
    void IFileDialogEvents.OnShareViolation(IFileDialog dialog, IShellItem item, FDE_SHAREVIOLATION_RESPONSE* response) => *response = default;
    void IFileDialogEvents.OnOverwrite(IFileDialog dialog, IShellItem item, FDE_OVERWRITE_RESPONSE* response) => *response = default;
}
