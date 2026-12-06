using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;

internal sealed record UnitRule(int Id, string Key, string Name, bool Ranged, int Cost, float Health, float Damage,
    float Speed, float Range, float Interval, string Texture, string Ability, float DisplayScale);
internal sealed record StageRule(string Key, string Name, int[] PlayerUnits, int[] EnemyUnits, float[] Ground, float[] Sky)
{
    public string DisplayName => Key == "dock" ? "海边 · 码头" : Name;
    public string TerrainEffect => Key switch
    {
        "dock" => "远程单位伤害 +15%",
        "plain" => "所有单位移速 +10%",
        "mountain" => "远程单位射程 +15%",
        _ => "所有单位受到的远程伤害 −15%"
    };
}
internal sealed record RoundRule(string Goal, float Position, float Health);
internal sealed record BuildingRule(string Key, string Name, int[] Costs, JsonElement Effects);
internal sealed record EventOption(int Cost, int Gain, int InitialSupply, int ExtraEnemies, int SupplyPenalty,
    float SpeedBonus, float AttackBonus, float TurretBonus);
internal sealed record TownEvent(string Title, string First, string FirstEffect, string Second, string SecondEffect,
    EventOption[] Options);

internal sealed class GameRules
{
    public readonly StageRule[] Stages;
    public readonly Dictionary<int, UnitRule> Units;
    public readonly RoundRule[] Rounds;
    public readonly BuildingRule[] Buildings;
    public readonly TownEvent[] Events;
    public readonly string DefaultDifficulty;
    public readonly Dictionary<string, string> Difficulties;
    public readonly JsonElement Waves;
    public readonly bool RoundOneEnemiesGuard;
    public readonly float WorldScale, Length, Depth, FortressX, UnitSize, PlayerSpawnOffset;
    public readonly float FortressHealth, FortressRange, FortressDamage, FortressInterval;
    public readonly float SecondsPerPoint;
    public readonly int Supply, InitialSupply, InitialMoney, RoundReward, KillReward;

    public GameRules(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var field = root.GetProperty("battlefield");
        WorldScale = Number(field, "pixelsPerWorldUnit");
        Length = Number(field, "lengthPx");
        Depth = Number(field, "depthPx");
        FortressX = Number(field, "fortressSpacingPx") / 2;
        PlayerSpawnOffset = field.TryGetProperty("playerSpawnOffsetPx", out var offset) ? offset.GetSingle() : 3200;
        UnitSize = field.GetProperty("unitVisualPx")[0].GetSingle();
        var fortress = root.GetProperty("fortress");
        FortressHealth = Number(fortress, "health");
        FortressRange = Number(fortress, "attackRangePx");
        FortressDamage = Number(fortress, "damage");
        FortressInterval = Number(fortress, "attackIntervalSeconds");
        var cost = root.GetProperty("cost");
        SecondsPerPoint = Number(cost, "secondsPerPoint");
        Supply = Int(cost, "totalSupply");
        InitialSupply = Int(cost, "initial");

        Units = root.GetProperty("units").EnumerateArray().Select(u => new UnitRule(
            Int(u, "id"), Str(u, "key"), Str(u, "name"), Str(u, "attackType") == "ranged", Int(u, "cost"),
            Number(u, "health"), Number(u, "damage"), Number(u, "moveSpeedPxPerSecond"),
            Number(u, "attackRangePx"), Number(u, "attackIntervalSeconds"), Str(u, "placeholderTexture"),
            Str(u, "specialMechanic"), u.TryGetProperty("displayScale", out var scale) ? scale.GetSingle() : 1)).ToDictionary(u => u.Id);
        Stages = root.GetProperty("stages").EnumerateArray().Select(s => new StageRule(
            Str(s, "key"), Str(s, "name"), Ints(s, "playerUnitIds"), Ints(s, "enemyUnitIds"),
            Values(s, "groundRgb"), Values(s, "skyRgb"))).ToArray();
        Rounds = root.GetProperty("rounds").EnumerateArray().Select(r => new RoundRule(
            Str(r, "goal"), r.TryGetProperty("defenderX", out var x) ? x.GetSingle() : Number(r, "objectiveX"),
            Number(r, "objectiveHealth"))).ToArray();

        var difficulty = root.GetProperty("difficulty");
        DefaultDifficulty = Str(difficulty, "default");
        Difficulties = difficulty.GetProperty("names").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? p.Name);
        Waves = difficulty.GetProperty("waves").Clone();
        RoundOneEnemiesGuard = difficulty.TryGetProperty("round1EnemiesGuard", out var guard) && guard.GetBoolean();

        var transition = root.GetProperty("roundTransition");
        RoundReward = Int(transition, "rewardMoneyPerRound");
        KillReward = Int(transition, "rewardMoneyPerKill");
        var town = root.GetProperty("town");
        InitialMoney = Int(town, "initialMoney");
        Buildings = town.GetProperty("buildings").EnumerateArray().Select(b => new BuildingRule(
            Str(b, "key"), Str(b, "name"), Ints(b, "upgradeCosts"), b.Clone())).ToArray();
        Events = town.GetProperty("events").EnumerateArray().Select(e =>
        {
            var options = new[] { ReadOption(e.GetProperty("first")), ReadOption(e.GetProperty("second")) };
            return Str(e, "key") switch
            {
                "fishermen" => new TownEvent("渔民求救", "出资相助", "花费 20 钱，下回合初始费用 +15", "不管", "下回合敌方开场士兵 +5", options),
                "merchant" => new TownEvent("过路商队卖武器", "购买武器", "花费 30 钱，士兵攻击永久 +5%", "不买", "无额外影响", options),
                "rumor" => new TownEvent("城中流言", "压下流言", "下回合粮草总量 −30", "放任流言", "下回合我方士兵移速 −5%", options),
                "craftsman" => new TownEvent("老工匠来访", "请他修炮台", "花费 20 钱，炮台伤害永久 +10%", "婉拒", "获得 20 钱", options),
                _ => throw new FormatException("Unknown town event: " + Str(e, "key"))
            };
        }).ToArray();
    }

    private static EventOption ReadOption(JsonElement e) => new(Int(e, "costMoney"), Int(e, "gainMoney"),
        Int(e, "nextRoundInitialCost"), Int(e, "nextRoundExtraEnemies"), Int(e, "nextRoundSupplyPenalty"),
        Number(e, "nextRoundSpeedMultiplierAdd"), Number(e, "permanentAttackMultiplierAdd"),
        Number(e, "permanentTurretMultiplierAdd"));

    public static float Number(JsonElement e, string key) => e.TryGetProperty(key, out var v) ? v.GetSingle() : 0;
    public static int Int(JsonElement e, string key) => (int)Number(e, key);
    private static string Str(JsonElement e, string key) => e.GetProperty(key).GetString() ?? "";
    private static int[] Ints(JsonElement e, string key) => e.GetProperty(key).EnumerateArray().Select(v => v.GetInt32()).ToArray();
    private static float[] Values(JsonElement e, string key) => e.GetProperty(key).EnumerateArray().Select(v => v.GetSingle()).ToArray();
}
