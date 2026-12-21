using System.Collections.Generic;
using CUE4Parse.UE4.Objects.Core.Serialization;
using CUE4Parse.UE4.Versions;
using FModel.Api.Models;

namespace FModel.Settings;

public class DetectedGame
{
    public string GameName { get; set; }
    public string GameDirectory { get; set; }
    public EGame OverridedGame { get; set; }
    public bool IsManual { get; set; }

    // the followings are only used when game is manually added
    public AesResponse AesKeys { get; set; }
    public List<FCustomVersion> OverridedCustomVersions { get; set; }
    public Dictionary<string, bool> OverridedOptions { get; set; }
    public Dictionary<string, KeyValuePair<string, string>> OverridedMapStructTypes { get; set; }
    public IList<CustomDirectory> CustomDirectories { get; set; }
}
