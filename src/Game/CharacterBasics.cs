using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using ModCloset2.Closet;
using Newtonsoft.Json.Linq;

namespace ModCloset2.Game;

/// <summary>
/// The character's own numbers for a new look's Basics: read from and put on through Glamourer's state (the same calls the
/// wardrobe makes for a hair or face mod), and the values the game's own character maker offers for a clan and gender
/// (the CharaMakeType sheet through Dalamud's data manager). Framework / draw thread only.
/// </summary>
public sealed class CharacterBasics(Ipc ipc, GameState game, IDataManager data, Action<string>? log = null) : ICharacterBasics
{
    private const int PlayerIndex = 0;

    /// <summary> Where a number sits in the game's customize bytes (what the character maker's menus name). </summary>
    private static readonly Dictionary<string, uint> Offsets = new(StringComparer.Ordinal)
    {
        ["Face"] = 5, ["Hairstyle"] = 6, ["Eyebrows"] = 14, ["EyeShape"] = 16, ["Nose"] = 17, ["Jaw"] = 18, ["Mouth"] = 19,
        ["TailShape"] = 22, ["FacePaint"] = 24,
    };

    private readonly Dictionary<(string Key, int Clan, int Gender), IReadOnlyList<int>> _choices = new();
    private readonly Dictionary<(int Clan, int Gender), string> _clans = new();

    public string Problem
        => !ipc.GlamourerAvailable ? Loc.T("Glamourer is not running.") : game.WhyNot();

    public IReadOnlyDictionary<string, int>? Now()
    {
        if (!ipc.GlamourerAvailable || ipc.GetStateJson(PlayerIndex)?["Customize"] is not JObject customize)
            return null;
        var values = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (key, token) in customize)
            if (token is JObject entry && entry["Value"] is JValue { Type: JTokenType.Integer } value)
                values[key] = Convert.ToInt32(value.Value);
        return values;
    }

    public bool Put(IReadOnlyDictionary<string, int> values)
    {
        if (values.Count == 0)
            return true;
        if (!ipc.GlamourerAvailable)
            return false;
        var state = GlamourerState.CustomizeState(values, ipc.GetStateJson(PlayerIndex));
        var code  = ipc.ApplyState(state, PlayerIndex, Ipc.FlagCustomization | Ipc.FlagOnce);
        if (code is Ipc.GlamourerSuccess or Ipc.GlamourerNothingDone)
            return true;
        log?.Invoke($"Mod Closet 2 new look: Glamourer refused the basics (code {code})");
        return false;
    }

    public IReadOnlyList<int> Choices(string key, int clan, int gender)
    {
        if (_choices.TryGetValue((key, clan, gender), out var known))
            return known;
        IReadOnlyList<int> list = Array.Empty<int>();
        try
        {
            list = Read(key, clan, gender);
        }
        catch (Exception ex)
        {
            log?.Invoke($"Mod Closet 2 new look: the game's choices for {key} could not be read: {ex.GetType().Name}");
        }

        return _choices[(key, clan, gender)] = list;
    }

    private IReadOnlyList<int> Read(string key, int clan, int gender)
    {
        if (!Offsets.TryGetValue(key, out var offset))
            return Array.Empty<int>();
        foreach (var row in data.GetExcelSheet<CharaMakeType>())
        {
            if (row.Tribe.RowId != (uint)clan || row.Gender != gender)
                continue;
            foreach (var menu in row.CharaMakeStruct)
            {
                if (menu.Customize != offset || menu.SubMenuNum == 0)
                    continue;
                var count = (int)menu.SubMenuNum;
                // a row of icons names its values one by one (hairstyles, face paint): the number each icon stands for
                if (menu.SubMenuType == 1 && key is "Hairstyle" or "FacePaint")
                {
                    var icons  = data.GetExcelSheet<CharaMakeCustomize>();
                    var values = new List<int>();
                    for (var i = 0; i < count && i < menu.SubMenuParam.Count; ++i)
                        if (icons.TryGetRow(menu.SubMenuParam[i], out var icon) && !values.Contains(icon.FeatureID))
                            values.Add(icon.FeatureID);
                    return values;
                }

                // a plain list counts from 1 for faces and tails, from 0 for the rest
                var first = key is "Face" or "TailShape" ? 1 : 0;
                return Enumerable.Range(first, count).ToList();
            }
        }

        return Array.Empty<int>();
    }

    public string ClanName(int clan, int gender)
    {
        if (_clans.TryGetValue((clan, gender), out var known))
            return known;
        var name = string.Empty;
        try
        {
            if (data.GetExcelSheet<Tribe>().TryGetRow((uint)clan, out var row))
                name = (gender == 1 ? row.Feminine : row.Masculine).ExtractText();
        }
        catch
        {
            // the name below
        }

        return _clans[(clan, gender)] = name;
    }
}
