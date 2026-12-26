using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows.Data;
using CUE4Parse.FileProvider.Objects;

namespace FModel.ViewModels;

public class AssetsListViewModel
{
    private List<GameFile> _files = [];
    public IReadOnlyList<GameFile> Files => _files;
    public int Count => _files.Count;

    private ICollectionView _assetsView;
    public ICollectionView AssetsView => _assetsView ??= new ListCollectionView(_files.Select(file => new GameFileViewModel(file)).ToArray());

    public void Add(GameFile gameFile) => _files.Add(gameFile);

    public void Sort() => _files = _files.OrderBy(file => file.Name, StringComparer.CurrentCulture).ToList();
}
