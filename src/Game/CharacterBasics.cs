using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using ModCloset2.Closet;
using Newtonsoft.Json.Linq;

namespace ModCloset2.Game;

/// <summary>
/// The character's own numbers and colours for a new look's Basics: read from and put on through Glamourer's state (the
/// same calls the wardrobe makes for a hair or face mod and for a look's colours), and what the game's own character maker
/// offers for a clan and gender (the CharaMakeType sheet through Dalamud's data manager, read as Glamourer reads it).
/// Framework / draw thread only.
/// </summary>
public sealed class CharacterBasics(Ipc ipc, GameState game, IDataManager data, Action<string>? log = null) : ICharacterBasics
{
    private const int PlayerIndex = 0;

    /// <summary> Where a number sits in the game's customize bytes (what the character maker's menus name). </summary>
    private static readonly Dictionary<uint, string> Keys = new()
    {
        [3] = "Height", [5] = "Face", [14] = "Eyebrows", [16] = "EyeShape", [17] = "Nose", [18] = "Jaw", [19] = "Mouth",
        [21] = "MuscleMass", [22] = "TailShape", [23] = "BustSize", [24] = "FacePaint",
    };

    private readonly Dictionary<(int Clan, int Gender), IReadOnlyList<BasicsMenu>> _menus = new();
    private readonly Dictionary<(int Clan, int Gender), string> _clans = new();

    public string Problem
        => !ipc.GlamourerAvailable ? Loc.T("Glamourer is not running.") : game.WhyNot();

    public CharacterNumbers? Now()
    {
        if (!ipc.GlamourerAvailable || ipc.GetStateJson(PlayerIndex) is not { } state || state["Customize"] is not JObject customize)
            return null;
        var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (key, token) in customize)
            if (token is JObject entry && entry["Value"] is JValue { Type: JTokenType.Integer } value)
                numbers[key] = Convert.ToInt32(value.Value);
        return new CharacterNumbers(numbers, GlamourerState.CharacterOf(state).Colours);
    }

    public bool Put(IReadOnlyDictionary<string, int> numbers, IReadOnlyDictionary<string, uint> colours)
    {
        if (numbers.Count == 0 && colours.Count == 0)
            return true;
        if (!ipc.GlamourerAvailable)
            return false;
        var current = ipc.GetStateJson(PlayerIndex);
        var state   = GlamourerState.CustomizeState(numbers, current);
        if (colours.Count > 0)
            state["Parameters"] = GlamourerState.CharacterState(colours, new Dictionary<string, bool>(), current)["Parameters"];
        var code = ipc.ApplyState(state, PlayerIndex, Ipc.FlagCustomization | Ipc.FlagOnce);
        if (code is Ipc.GlamourerSuccess or Ipc.GlamourerNothingDone)
            return true;
        log?.Invoke($"Mod Closet 2 new look: Glamourer refused the basics (code {code})");
        return false;
    }

    public IReadOnlyList<BasicsMenu> Menus(int clan, int gender)
    {
        if (_menus.TryGetValue((clan, gender), out var known))
            return known;
        IReadOnlyList<BasicsMenu> list = Array.Empty<BasicsMenu>();
        try
        {
            list = Read(clan, gender);
        }
        catch (Exception ex)
        {
            log?.Invoke($"Mod Closet 2 new look: the game's character maker could not be read: {ex.GetType().Name}");
        }

        return _menus[(clan, gender)] = list;
    }

    private IReadOnlyList<BasicsMenu> Read(int clan, int gender)
    {
        var list = new List<BasicsMenu>();
        if (clan is < 1 or > 16 || gender is < 0 or > 1)
            return list;
        var sheet = data.GetExcelSheet<CharaMakeType>();
        CharaMakeType? found = null;
        foreach (var row in sheet)
            if (row.Tribe.RowId == (uint)clan && row.Gender == gender)
            {
                found = row;
                break;
            }

        if (found is not { } make)
            return list;
        var icons = data.GetExcelSheet<CharaMakeCustomize>();
        foreach (var menu in make.CharaMakeStruct)
        {
            if (!Keys.TryGetValue(menu.Customize, out var key) || list.Any(m => m.Key == key))
                continue;
            var label = menu.Menu.ValueNullable?.Text.ExtractText() ?? string.Empty;
            // 5: a slider
            if (menu.SubMenuType == 5)
            {
                list.Add(new BasicsMenu(key, label, true, Array.Empty<int>()));
                continue;
            }

            // 0: a plain list, 1: a row of icons; anything else (colours, ticks) is not a number to step through
            if (menu.SubMenuType > 1 || menu.SubMenuNum == 0)
                continue;
            var count  = (int)menu.SubMenuNum;
            var values = new List<int>(count);
            // no face paint is a choice too
            if (key == "FacePaint")
                values.Add(0);
            if (key is "Face" or "TailShape" || menu.SubMenuType == 1)
            {
                // each entry names its value through the icons sheet, or counts from 1
                for (var i = 0; i < count && i < menu.SubMenuParam.Count; ++i)
                {
                    var value = icons.TryGetRow(menu.SubMenuParam[i], out var icon) ? icon.FeatureID : i + 1;
                    if (!values.Contains(value))
                        values.Add(value);
                }
            }
            else
            {
                values.AddRange(Enumerable.Range(0, count));
            }

            if (values.Count > 1)
                list.Add(new BasicsMenu(key, label, false, values));
        }

        return list;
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
            // no name: the closet's own
        }

        return _clans[(clan, gender)] = name;
    }
}
