using System;
using System.Linq;
using FModel.Framework;
using FModel.Services;

namespace FModel.ViewModels.Commands;

public class GoToCommand(CustomDirectoriesViewModel contextViewModel) : ViewModelCommand<CustomDirectoriesViewModel>(contextViewModel)
{
    private ApplicationViewModel _applicationView => ApplicationService.ApplicationView;

    public override void Execute(CustomDirectoriesViewModel contextViewModel, object parameter)
    {
        if (parameter is not string s || string.IsNullOrEmpty(s)) return;

        var folder = JumpTo(s);
        if (folder != null)
        {
            MainWindow.Instance.SelectFolder(folder);
        }
    }

    public TreeItem JumpTo(string directory)
    {
        _applicationView.SelectedLeftTabIndex = 1;

        var assetsFolder = _applicationView.CUE4Parse.AssetsFolder;
        var folders = directory.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (folders.Length == 0)
            return null;

        // Prefer the asset's exact root, but allow paths with different root casing
        var roots = assetsFolder.Folders.Where(root => root.Header.Equals(folders[0], StringComparison.OrdinalIgnoreCase)).OrderByDescending(root => root.Header == folders[0]);
        foreach (var root in roots)
        {
            var result = root;
            for (var i = 1; i < folders.Length && result != null; i++)
            {
                result = result.Folders.FirstOrDefault(folder => folder.Header == folders[i]);
            }

            if (result == null)
                continue;

            assetsFolder.Reveal(result);
            return result;
        }

        return null;
    }
}
