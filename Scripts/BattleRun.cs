#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

internal enum BattlePhase { Fighting, Town, Victory, Defeat }
internal enum BattleOrder { Defend, Attack, Retreat }
internal enum TargetKind { Soldier, Fortress, Outpost }

internal sealed class Combatant
{
    public readonly bool Player;
    public readonly TargetKind Kind;
    public readonly UnitRule? Unit;
    public readonly int OutpostNumber;
    public Vector2 Position;
    public float Health, MaxHealth, NextStrike, ArmorBreakUntil, StunUntil, DistanceWalked;
    public bool Hidden, ChargeUsed, FacingRight;
    public BattleOrder Order;

    public Combatant(bool player, TargetKind kind, Vector2 position, float health, UnitRule? unit = null, int outpostNumber = 0)
    {
        Player = player;
        Kind = kind;
        Position = position;
        Health = MaxHealth = health;
        Unit = unit;
        OutpostNumber = outpostNumber;
        Hidden = unit?.Id == 12;
        FacingRight = player;
        Order = player ? BattleOrder.Defend : BattleOrder.Attack;
    }
}

internal sealed class BattleRun
{
    private const float RecruitDelay = .75f;
    private const float RecruitCooldown = 2f;
    private const float KnockbackDistance = 150f;
    private const float SplashRadius = 300f;
    private sealed record Pulse(float Time, int UnitId, int Count);
    private sealed record Reinforcement(int UnitId, float Interval, int Batch, int Threshold)
    {
        public double NextTime = Interval;
    }

    private readonly GameRules _rules;
    private readonly string _difficulty;
    private readonly Random _random;
    private readonly List<Pulse> _pulses = new();
    private readonly List<Reinforcement> _reinforcements = new();
    private readonly List<Combatant> _muster = new();
    private readonly List<(int Id, double Time)> _recruits = new();
    private readonly Dictionary<int, double> _recruitCooldowns = new();
    private readonly Queue<TownEvent> _events = new();
    private readonly Combatant _home;
    private readonly Combatant _enemyHome;
    private readonly Combatant?[] _roundObjectives;
    private int _nextPulse, _kills, _nextInitialSupply, _nextEnemies, _nextSupplyPenalty;
    private float _nextSpeed, _speedBonus, _attackBonus, _turretBonus, _supplyInterval;
    private double _nextSupply;

    public readonly StageRule Stage;
    public readonly List<Combatant> Soldiers = new();
    public readonly List<Combatant> Targets = new();
    public readonly int[] Levels;
    public BattlePhase Phase { get; private set; }
    public BattleOrder Order { get; private set; }
    public int Round { get; private set; }
    public int Supply { get; private set; }
    public int Unproduced { get; private set; }
    public int Money { get; private set; }
    public double Elapsed { get; private set; }
    public string DefeatReason { get; private set; } = "";
    public Combatant Home => _home;
    private float RecruitSpawnX => _home.Position.X + _rules.PlayerSpawnOffset;
    public Combatant? Objective => _roundObjectives[Round - 1];
    public TownEvent? PendingEvent => _events.Count == 0 ? null : _events.Peek();
    public int EventCount => _events.Count;
    public double? SecondsUntilEnemyDeployment
    {
        get
        {
            if (Round == 1)
                return _nextPulse < _pulses.Count ? Math.Max(0, _pulses[_nextPulse].Time - Elapsed) : null;

            return _reinforcements.Count > 0
                ? Math.Max(0, _reinforcements.Min(role => role.NextTime) - Elapsed)
                : null;
        }
    }
    public event Action<Combatant, Combatant>? Strike;
    public event Action? EnemyCharge;

    public BattleRun(GameRules rules, StageRule stage, string difficulty, Random random)
    {
        _rules = rules;
        Stage = stage;
        _difficulty = difficulty;
        _random = random;
        Levels = Enumerable.Repeat(1, rules.Buildings.Length).ToArray();
        Money = rules.InitialMoney;
        _home = new Combatant(true, TargetKind.Fortress, new Vector2(-rules.FortressX, 0), rules.FortressHealth);
        _enemyHome = new Combatant(false, TargetKind.Fortress, new Vector2(rules.FortressX, 0), rules.FortressHealth);
        Targets.Add(_home);
        Targets.Add(_enemyHome);

        _roundObjectives = new Combatant?[rules.Rounds.Length];
        int outpostNumber = 0;
        for (int i = 0; i < rules.Rounds.Length; i++)
        {
            var round = rules.Rounds[i];
            if (round.Goal == "destroy_enemy_fortress")
                _roundObjectives[i] = _enemyHome;
            else if (round.Goal == "destroy_objective")
            {
                var outpost = new Combatant(false, TargetKind.Outpost, new Vector2(round.Position, 0),
                    round.Health, outpostNumber: ++outpostNumber);
                Targets.Add(outpost);
                _roundObjectives[i] = outpost;
            }
        }
        StartRound();
    }

    public float Benefit(int building, string key) =>
        _rules.Buildings[building].Effects.GetProperty(key)[Levels[building] - 1].GetSingle();

    public float SoldierAttack => Benefit(0, "soldierAttackMultipliers") + _attackBonus;
    public float TurretDamage => Benefit(3, "damageMultipliers") + _turretBonus;
    public float Cooldown(int id) => _recruitCooldowns.TryGetValue(id, out var time)
        ? Math.Clamp((float)(time - Elapsed) / RecruitCooldown, 0, 1) : 0;

    public bool Recruit(int id)
    {
        if (Phase != BattlePhase.Fighting || !Stage.PlayerUnits.Contains(id) ||
            Supply < _rules.Units[id].Cost || Cooldown(id) > 0) return false;
        Supply -= _rules.Units[id].Cost;
        _recruitCooldowns[id] = Elapsed + RecruitCooldown;
        _recruits.Add((id, Elapsed + RecruitDelay));
        return true;
    }

    public void SetOrder(BattleOrder order)
    {
        if (Phase != BattlePhase.Fighting) return;
        Order = order;
        foreach (var soldier in Soldiers)
            if (soldier.Player) soldier.Order = order;
    }

    public int UpgradeCost(int building)
    {
        var costs = _rules.Buildings[building].Costs;
        int index = Levels[building] - 1;
        return index < costs.Length ? costs[index] : 0;
    }

    public bool Upgrade(int building)
    {
        if (Phase != BattlePhase.Town) return false;
        int cost = UpgradeCost(building);
        if (cost == 0 || Money < cost) return false;
        Money -= cost;
        Levels[building]++;
        if (_random.NextDouble() < .20) QueueEvent();
        return true;
    }

    public bool ResolveEvent(int choice)
    {
        if (Phase != BattlePhase.Town || PendingEvent is not { } current || choice is < 0 or > 1) return false;
        var option = current.Options[choice];
        if (Money < option.Cost) return false;
        Money += option.Gain - option.Cost;
        _nextInitialSupply += option.InitialSupply;
        _nextEnemies += option.ExtraEnemies;
        _nextSupplyPenalty += option.SupplyPenalty;
        _nextSpeed += option.SpeedBonus;
        _attackBonus += option.AttackBonus;
        _turretBonus += option.TurretBonus;
        _events.Dequeue();
        return true;
    }

    public void NextRound()
    {
        if (Phase == BattlePhase.Town)
        {
            _events.Clear();
            StartRound();
        }
    }

    private void StartRound()
    {
        Round++;
        Phase = BattlePhase.Fighting;
        Elapsed = 0;
        Order = BattleOrder.Defend;
        _kills = 0;
        _recruits.Clear();
        _recruitCooldowns.Clear();
        _pulses.Clear();
        _reinforcements.Clear();
        _muster.Clear();
        _nextPulse = 0;

        _speedBonus = _nextSpeed;
        _nextSpeed = 0;
        Supply = _rules.InitialSupply + _nextInitialSupply;
        Unproduced = Math.Max(0, _rules.Supply + (int)Benefit(1, "supplyBonuses") - _nextSupplyPenalty);
        _nextInitialSupply = _nextSupplyPenalty = 0;
        _supplyInterval = _rules.SecondsPerPoint / Benefit(1, "costRateMultipliers");
        _nextSupply = _supplyInterval;

        Soldiers.RemoveAll(s => !s.Player || s.Health <= 0);
        foreach (var soldier in Soldiers)
        {
            UpdateMaxHealth(soldier, soldier.Unit!.Health * Benefit(0, "soldierHealthMultipliers"));
            soldier.Order = Order;
            soldier.NextStrike = soldier.ArmorBreakUntil = soldier.StunUntil = 0;
        }
        UpdateMaxHealth(_home, _rules.FortressHealth * Benefit(2, "fortressHealthMultipliers"));
        _home.NextStrike = _enemyHome.NextStrike = 0;

        var waves = _rules.Waves.GetProperty(_difficulty);
        if (Round == 1)
        {
            foreach (var role in waves.GetProperty("round1").EnumerateObject())
                foreach (var pulse in role.Value.EnumerateArray())
                    _pulses.Add(new Pulse(GameRules.Number(pulse, "timeSeconds"), RoleId(role.Name), GameRules.Int(pulse, "count")));
            _pulses.Sort((a, b) => a.Time.CompareTo(b.Time));
        }
        else
        {
            foreach (var role in waves.GetProperty("rounds2to4").GetProperty(Round.ToString()).EnumerateObject())
                _reinforcements.Add(new Reinforcement(RoleId(role.Name), GameRules.Number(role.Value, "intervalSeconds"),
                    GameRules.Int(role.Value, "batch"), GameRules.Int(role.Value, "attackThreshold")));
        }
        for (int i = 0; i < _nextEnemies; i++)
            Deploy(Stage.EnemyUnits[0], false, _rules.FortressX - 1350, BattleOrder.Attack);
        _nextEnemies = 0;
    }

    private int RoleId(string name) => name switch
    {
        "bandit" => Stage.EnemyUnits[0],
        "archer" => Stage.EnemyUnits[1],
        "special" => Stage.EnemyUnits[2],
        "warrior" => Stage.EnemyUnits[3],
        _ => throw new FormatException($"Unknown enemy wave role: {name}")
    };

    private static void UpdateMaxHealth(Combatant target, float maximum)
    {
        target.Health += maximum - target.MaxHealth;
        target.MaxHealth = maximum;
    }

    private void Deploy(int id, bool player, float x, BattleOrder order, bool muster = false)
    {
        var rule = _rules.Units[id];
        float spawnX = player ? x : x + _random.Next(-190, 191);
        float spawnDepth = (_random.NextSingle() - .5f) * _rules.Depth * .75f;
        var position = new Vector2(spawnX, spawnDepth);
        var soldier = new Combatant(player, TargetKind.Soldier, position,
            rule.Health * (player ? Benefit(0, "soldierHealthMultipliers") : 1), rule) { Order = order };
        Soldiers.Add(soldier);
        if (muster) _muster.Add(soldier);
    }

    public void Tick(float delta)
    {
        while (delta > .000001f && Phase == BattlePhase.Fighting)
        {
            float step = Math.Min(delta, .05f);
            Simulate(step);
            delta -= step;
        }
    }

    private void Simulate(float step)
    {
        Elapsed += step;
        while (Unproduced > 0 && Elapsed + .0001 >= _nextSupply)
        {
            Supply++;
            Unproduced--;
            _nextSupply += _supplyInterval;
        }
        while (_recruits.Count > 0 && _recruits[0].Time <= Elapsed)
        {
            Deploy(_recruits[0].Id, true, RecruitSpawnX, Order);
            _recruits.RemoveAt(0);
        }
        SpawnEnemy();
        foreach (var soldier in Soldiers)
            if (soldier.Health > 0 && Elapsed >= soldier.StunUntil)
                Act(soldier, step);
        foreach (var target in Targets)
            if (target.Kind == TargetKind.Fortress && target.Health > 0 && Elapsed >= target.NextStrike)
            {
                var enemy = NearestSoldier(target, Range(target));
                if (enemy != null) Hit(target, enemy);
            }

        foreach (var soldier in Soldiers)
            if (!soldier.Player && soldier.Health <= 0) _kills++;
        Soldiers.RemoveAll(s => s.Health <= 0);
        if (_home.Health <= 0)
        {
            DefeatReason = "我方大营失守";
            Phase = BattlePhase.Defeat;
        }
        else if (Round == 1 ? _nextPulse == _pulses.Count && !Soldiers.Any(s => !s.Player) : Objective!.Health <= 0)
        {
            Money += _rules.RoundReward + _kills * _rules.KillReward;
            Phase = Round == _rules.Rounds.Length ? BattlePhase.Victory : BattlePhase.Town;
            if (Phase == BattlePhase.Town)
            {
                foreach (var recruit in _recruits)
                    Deploy(recruit.Id, true, RecruitSpawnX, Order);
                _recruits.Clear();
                QueueEvent();
            }
        }
        else if (Unproduced == 0 && Supply < Stage.PlayerUnits.Min(id => _rules.Units[id].Cost)
            && _recruits.Count == 0 && !Soldiers.Any(s => s.Player))
        {
            DefeatReason = "粮草和兵力已经耗尽";
            Phase = BattlePhase.Defeat;
        }
    }

    private void QueueEvent()
    {
        var available = _rules.Events.Where(e => !_events.Contains(e)).ToArray();
        if (available.Length > 0) _events.Enqueue(available[_random.Next(available.Length)]);
    }

    private void SpawnEnemy()
    {
        while (_nextPulse < _pulses.Count && _pulses[_nextPulse].Time <= Elapsed)
        {
            var pulse = _pulses[_nextPulse++];
            var order = _rules.RoundOneEnemiesGuard ? BattleOrder.Defend : BattleOrder.Attack;
            for (int i = 0; i < pulse.Count; i++)
                Deploy(pulse.UnitId, false, _rules.Rounds[0].Position, order);
        }
        foreach (var role in _reinforcements)
        {
            if (Elapsed < role.NextTime) continue;
            for (int i = 0; i < role.Batch; i++)
                Deploy(role.UnitId, false, _rules.FortressX - 1350, BattleOrder.Defend, muster: true);
            role.NextTime += role.Interval;
        }
        _muster.RemoveAll(s => s.Health <= 0);
        if (_muster.Count == 0 || !_reinforcements.All(r => _muster.Count(s => s.Unit!.Id == r.UnitId) >= r.Threshold)) return;
        foreach (var soldier in _muster) soldier.Order = BattleOrder.Attack;
        _muster.Clear();
        EnemyCharge?.Invoke();
    }

    private Combatant? NearestSoldier(Combatant attacker, float limit)
    {
        Combatant? nearest = null;
        float best = limit * limit;
        foreach (var soldier in Soldiers)
        {
            if (soldier.Player == attacker.Player || soldier.Health <= 0 || soldier.Hidden) continue;
            float distance = Vector2.DistanceSquared(soldier.Position, attacker.Position);
            if (distance > best) continue;
            best = distance;
            nearest = soldier;
        }
        return nearest;
    }

    private void Act(Combatant soldier, float step)
    {
        float range = Range(soldier);
        if (soldier.Order == BattleOrder.Retreat)
        {
            Move(soldier, new Vector2(-_rules.FortressX + 900, soldier.Position.Y), step);
            return;
        }

        bool advancing = soldier.Order == BattleOrder.Attack;
        bool firstRoundAdvance = advancing && soldier.Player && Round == 1;
        float firstRallyX = _rules.Rounds[0].Position;
        float search = advancing ? Math.Max(range, 3500) : range;
        if (firstRoundAdvance && Math.Abs(firstRallyX - soldier.Position.X) < 1700)
            search = Math.Max(search, _rules.Depth);
        var target = NearestSoldier(soldier, search);
        Combatant? structure = soldier.Player ? Objective : _home;
        if (structure != null && structure.Health > 0)
        {
            float distance = Vector2.Distance(soldier.Position, structure.Position);
            float soldierDistance = target == null ? float.MaxValue : Vector2.Distance(soldier.Position, target.Position);
            if (distance <= range && distance < soldierDistance) target = structure;
        }
        if (target != null)
        {
            if (Vector2.Distance(soldier.Position, target.Position) <= range)
            {
                if (Elapsed >= soldier.NextStrike) Hit(soldier, target);
            }
            else if (advancing) Move(soldier, target.Position, step);
            return;
        }
        if (advancing)
        {
            float x = structure?.Position.X ?? firstRallyX;
            float y = Math.Abs(x - soldier.Position.X) <= search ? structure?.Position.Y ?? 0 : soldier.Position.Y;
            Move(soldier, new Vector2(x, y), step);
        }
    }

    private void Move(Combatant soldier, Vector2 destination, float step)
    {
        Vector2 offset = destination - soldier.Position;
        float distance = offset.Length();
        if (distance < .01f) return;
        float speed = soldier.Unit.Speed * (Stage.Key == "plain" ? 1.10f : 1);
        if (soldier.Unit.Id == 10) speed *= 1.20f;
        if (soldier.Player) speed *= 1 + _speedBonus;
        var next = soldier.Position + offset * Math.Min(speed * step / distance, 1);
        if (Math.Abs(offset.X) > 1) soldier.FacingRight = offset.X > 0;
        soldier.DistanceWalked += Vector2.Distance(soldier.Position, next);
        soldier.Position = next;
    }

    private float Range(Combatant combatant)
    {
        float range = combatant.Unit?.Range ?? _rules.FortressRange;
        if (combatant.Unit?.Id == 6 && Stage.Key == "mountain") range += 800;
        return combatant.Unit is { Ranged: true } && Stage.Key == "mountain" ? range * 1.15f : range;
    }

    private static bool Ranged(Combatant attacker) => attacker.Unit?.Ranged ?? true;

    private void Hit(Combatant attacker, Combatant victim)
    {
        int id = attacker.Unit?.Id ?? 0;
        bool ranged = Ranged(attacker);
        float damage = attacker.Unit?.Damage ?? _rules.FortressDamage;
        if (attacker.Player) damage *= attacker.Kind == TargetKind.Fortress ? TurretDamage : SoldierAttack;
        if (ranged && attacker.Kind == TargetKind.Soldier && Stage.Key == "dock") damage *= 1.15f;
        if (id == 2 && victim.Unit is { Ranged: false }) damage *= 1.25f;
        bool charge = id == 5 && !attacker.ChargeUsed && attacker.DistanceWalked >= 1500;
        if (charge) damage *= 2;

        float direction = victim.Position.X - attacker.Position.X;
        if (Math.Abs(direction) > 1) attacker.FacingRight = direction > 0;
        attacker.Hidden = false;
        attacker.ChargeUsed |= charge;
        attacker.NextStrike = (float)Elapsed + (attacker.Unit?.Interval ?? _rules.FortressInterval);
        Strike?.Invoke(attacker, victim);
        if (!Damage(victim, attacker, damage)) return;
        if (victim.Kind == TargetKind.Soldier && victim.Health > 0)
        {
            if (id is 4 or 7 or 11) victim.ArmorBreakUntil = (float)Elapsed + 2;
            if (charge || id == 11)
            {
                victim.StunUntil = (float)Elapsed + 3;
                var knock = victim.Position - attacker.Position;
                if (knock.LengthSquared() < 1) knock = new Vector2(victim.Player ? -1 : 1, 0);
                knock = victim.Position + Vector2.Normalize(knock) * KnockbackDistance;
                victim.Position = Vector2.Clamp(knock, new Vector2(-_rules.FortressX, -_rules.Depth / 2),
                    new Vector2(_rules.FortressX, _rules.Depth / 2));
            }
        }
        if (id == 6)
            foreach (var nearby in Soldiers)
                if (nearby.Player != attacker.Player && nearby != victim && nearby.Health > 0 &&
                    Vector2.DistanceSquared(nearby.Position, victim.Position) <= SplashRadius * SplashRadius)
                    Damage(nearby, attacker, 8);
    }

    private bool Damage(Combatant victim, Combatant attacker, float damage)
    {
        bool ranged = Ranged(attacker);
        bool broken = Elapsed < victim.ArmorBreakUntil;
        if (ranged && victim.Kind == TargetKind.Soldier && Stage.Key == "river") damage *= .85f;
        switch (victim.Unit?.Id)
        {
            case 2 when Vector2.DistanceSquared(victim.Position, attacker.Position) <= 500 * 500:
                damage *= 1.10f;
                break;
            case 3 when !ranged:
                damage *= 1.30f;
                break;
            case 7:
                if (ranged && _random.NextDouble() < .20) return false;
                damage *= .85f;
                break;
            case 13 when ranged && !broken:
                damage *= .65f;
                break;
        }
        if (broken) damage *= 1.25f;
        victim.Health = Math.Max(0, victim.Health - damage);
        return true;
    }
}
