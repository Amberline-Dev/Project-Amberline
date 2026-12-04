namespace Amberline.Data;

public sealed partial class GameData
{
    private readonly Dictionary<(string, int), HashSet<string>?> _listedAnimations = new();

    /// <summary>
    /// Batch 955: whether a character's skin plays its clips from <c>Animations.list</c> and that list has no clip of this name for the skin,
    /// the case where the 1.0.0.132 client plays nothing for an animation an override sends it to. The client's skin loader
    /// reads the skin's <c>MeshSkin{n}</c> section (<c>MeshSkin</c> for skin 0) key <c>Animations</c>; a skin that names a blend
    /// manifest there (Pulsefire Ezreal's <c>CyberEzreal.manifest</c>) plays that manifest's <c>.blnd</c> clips, any other reads the list
    ///: every line before a section, then the lines of <c>[Default]</c> and of the skin's
    /// <c>[skin{n}]</c>, names compared without case. Fails open: a manifest skin, a character without record or list, a blank name answers false.
    /// </summary>
    public bool SkinListLacksAnimation(string character, int skinId, string clip)
    {
        if (string.IsNullOrWhiteSpace(character) || string.IsNullOrWhiteSpace(clip)) return false;
        if (!_listedAnimations.TryGetValue((character, skinId), out var clips))
            _listedAnimations[(character, skinId)] = clips = ListedAnimations(character, skinId);
        return clips is not null && !clips.Contains(clip);
    }

    private HashSet<string>? ListedAnimations(string character, int skinId)
    {
        if (!HasCharacterData(character)) return null;
        var raw = Champion(character).Raw;
        var section = skinId > 0 && raw.TryGetValue(InibinReader.KeyHash($"MeshSkin{skinId}*SimpleSkin"), out _) ? $"MeshSkin{skinId}" : "MeshSkin";
        if (raw.TryGetValue(InibinReader.KeyHash($"{section}*Animations"), out _)) return null;
        var path = Paths.Data($"Characters/{character}/Animations.list");
        if (!File.Exists(path)) return null;
        var clips = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skinTag = $"[skin{skinId}]";
        var applies = true;
        foreach (var line in File.ReadLines(path))
        {
            var words = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0 || words[0].StartsWith(';')) continue;
            if (words[0].StartsWith('['))
                applies = words[0].Equals("[Default]", StringComparison.OrdinalIgnoreCase) || words[0].Equals(skinTag, StringComparison.OrdinalIgnoreCase);
            else if (applies && words.Length > 1) clips.Add(words[0]);
        }
        return clips;
    }
}
