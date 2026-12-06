using System;
using System.Collections.Generic;
using System.Text.Json;

internal sealed record RoundText(string Phase, string Briefing, string Objective, string Defeat);
internal sealed record StageText(string Introduction, RoundText[] Rounds);

internal sealed record GameText(
    Dictionary<string, StageText> Stages,
    Dictionary<string, string> Units,
    Dictionary<string, string> Buildings)
{
    public static GameText Parse(string json)
    {
        return JsonSerializer.Deserialize<GameText>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new FormatException("Missing game text");
    }

    public RoundText Round(string stage, int number) => Stages[stage].Rounds[number - 1];
    public string DescribeUnit(UnitRule unit) => Units.GetValueOrDefault(unit.Key, unit.Ability);
}
