#nullable enable annotations
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class BattlefieldPreview
{
    private static readonly Color BrushInk = new("#3a2418");
    private static readonly Color Parchment = new("#eddfc8");
    private static readonly Color Seal = new("#76372b");
    private static readonly Color DarkWood = new("#302520");
    private readonly Dictionary<string, Texture2D> _uiArt = new();
    private int _townBuilding;

    private Texture2D UiTexture(string name)
    {
        if (!_uiArt.TryGetValue(name, out var texture))
        {
            texture = GD.Load<Texture2D>($"res://Art/UI/{name}.png");
            _uiArt.Add(name, texture);
        }
        return texture;
    }

    private AtlasTexture UiRegion(string art, float x, float y, float width, float height) => new()
    {
        Atlas = UiTexture(art),
        Region = new Rect2(x, y, width, height),
        FilterClip = true
    };

    private TextureRect UiImage(Control parent, string art, float x, float y, float width, float height, bool contain = false)
        => UiImage(parent, UiTexture(art), x, y, width, height, contain);

    private static TextureRect UiImage(Control parent, Texture2D texture, float x, float y, float width, float height, bool contain = false)
    {
        var image = new TextureRect
        {
            Texture = texture,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = contain ? TextureRect.StretchModeEnum.KeepAspectCentered : TextureRect.StretchModeEnum.Scale,
            MouseFilter = MouseFilterEnum.Ignore
        };
        Place(parent, image, x, y, width, height);
        return image;
    }

    private static StyleBoxTexture ImageStyle(Texture2D texture, Color modulate)
        => new() { Texture = texture, ModulateColor = modulate };

    private Button ArtButton(Control parent, string art, string label, float x, float y, float width, float height,
        Action action)
        => ArtButton(parent, UiTexture(art), label, x, y, width, height, action);

    private static Button ArtButton(Control parent, Texture2D texture, string label, float x, float y, float width, float height,
        Action action)
    {
        var button = new Button { Text = label, AccessibilityName = label };
        button.AddThemeStyleboxOverride("normal", ImageStyle(texture, Colors.White));
        button.AddThemeStyleboxOverride("hover", ImageStyle(texture, new Color(1.08f, 1.05f, .95f)));
        button.AddThemeStyleboxOverride("pressed", ImageStyle(texture, new Color(.84f, .78f, .72f)));
        button.AddThemeStyleboxOverride("disabled", ImageStyle(texture, new Color(.60f, .57f, .53f, .8f)));
        button.AddThemeStyleboxOverride("focus", Frame(Colors.Transparent, new Color("#e5ad57"), 4));
        button.AddThemeFontSizeOverride("font_size", 16);
        foreach (string state in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_focus_color", "font_disabled_color", "font_hover_pressed_color", "font_outline_color" })
            button.AddThemeColorOverride(state, Colors.Transparent);
        Place(parent, button, x, y, width, height);
        button.Pressed += action;
        return button;
    }

    private void ShowStages()
    {
        const string art = "revision/stages";
        NewPage("StageSelection");
        UiImage(_page, art, 0, 0, 1920, 1080);
        ArtButton(_page, UiRegion(art, 88, 67, 122, 122), "返回", 88, 67, 122, 122, ShowMenu);
        Rect2[] cards = { new(111, 197, 831, 293), new(1016, 200, 831, 293), new(106, 573, 831, 294), new(1024, 571, 831, 293) };
        for (int i = 0; i < _stageOrder.Length; ++i)
        {
            StageRule stage = StageAt(i);
            Rect2 card = cards[i];
            float x = card.Position.X, y = card.Position.Y, width = card.Size.X, height = card.Size.Y;
            var button = ArtButton(_page, UiRegion(art, x, y, width, height), "", x, y, width, height, () => ShowStageIntro(stage));
            button.AccessibilityName = stage.DisplayName;
            button.TooltipText = stage.TerrainEffect;
        }
        var difficultyButtons = new Dictionary<string, Button>();
        int position = 0;
        foreach (var difficulty in _data.Difficulties)
        {
            string key = difficulty.Key;
            difficultyButtons[key] = ActionButton(_page, difficulty.Value, 484 + position++ * 326, 894, 300, 76, () =>
            {
                _difficulty = key;
                foreach (var pair in difficultyButtons) PaintButton(pair.Value, pair.Key == key);
            }, key == _difficulty, 38);
        }
    }

    private void ShowStageIntro(StageRule stage)
    {
        const string art = "revision/introduction";
        var overlay = OpenOverlay();
        UiImage(overlay, art, 0, 0, 1920, 1080);
        if (stage.Key != "dock")
        {
            var position = new Vector2I(122, 47);
            var material = new ShaderMaterial { Shader = GD.Load<Shader>("res://Art/UI/revision/terrain-preview.gdshader") };
            material.SetShaderParameter("intro_art", UiTexture(art));
            material.SetShaderParameter("dock_preview", UiTexture("intro/dock"));
            material.SetShaderParameter("preview_origin", position);
            UiImage(overlay, $"intro/{stage.Key}", position.X, position.Y, 820, 975).Material = material;
        }
        Text(overlay, stage.DisplayName, 976, 151, 635, 89, 65, BrushInk);
        Text(overlay, $"{_data.Difficulties[_difficulty]}难度", 994, 248, 604, 57, 32, Seal);
        Text(overlay, stage.TerrainEffect, 1010, 319, 568, 78, 30, BrushInk);
        Text(overlay, _text.Stages[stage.Key].Introduction, 1009, 403, 489, 237, 28, BrushInk, false)
            .VerticalAlignment = VerticalAlignment.Top;
        ArtButton(overlay, UiRegion(art, 1743, 23, 123, 123), "关闭", 1743, 23, 123, 123, CloseOverlay);
        ArtButton(overlay, UiRegion(art, 1040, 811, 565, 120), "开始", 1040, 811, 565, 120, () =>
        {
            _selectedStage = stage;
            StartRun();
        });
    }

    private void ShowStory()
    {
        const string art = "revision/briefing";
        var run = _run!;
        var copy = _text.Round(run.Stage.Key, run.Round);
        var overlay = OpenOverlay();
        _story = true;
        overlay.GuiInput += input =>
        {
            if (input is InputEventMouseButton { Pressed: true } or InputEventScreenTouch { Pressed: true })
                CloseOverlay();
        };

        const float scale = 1920f / 648;
        const float top = 90;
        UiImage(overlay, art, 0, top, 1920, 365 * scale);
        Text(overlay, $"第 {run.Round} 回合 · {copy.Phase}", 105, 178, 1259, 83, 51, Seal);
        Text(overlay, copy.Briefing, 105, 267, 1259, 164, 36, BrushInk, false);
        Text(overlay, $"任务目标  {copy.Objective}", 105, 454, 1259, 76, 32, Seal, false);
        ArtButton(overlay, UiRegion(art, 233, 177, 171, 114), "继续",
            233 * scale, top + 177 * scale, 171 * scale, 114 * scale, CloseOverlay);
    }

    private void ShowSettings()
    {
        const string art = "revision/settings";
        NewPage("Settings");
        var design = new Control { MouseFilter = MouseFilterEnum.Ignore, Scale = new Vector2(1920f / 648, 1080f / 365) };
        Place(_page, design, 0, 0, 648, 365);
        UiImage(design, art, 0, 0, 648, 365);
        ArtButton(design, UiRegion(art, 102, 294, 42, 42), "返回", 102, 294, 42, 42, ShowMenu);
        var buses = new[] { (Bus: "Master", Name: "总音量"), (Bus: "Music", Name: "音乐"), (Bus: "SFX", Name: "音效") };
        for (int i = 0; i < buses.Length; i++)
        {
            var (bus, name) = buses[i];
            int y = 99 + i * 72;
            var thumb = UiRegion(art, 424, y + 5, 26, 27);
            // Cover the fixed track and thumb in the mockup with a nearby strip of the same paper.
            UiImage(design, UiRegion(art, 163, y - 32, 288, 34), 163, y, 288, 34);
            UiImage(design, UiRegion(art, 163, y + 10, 260, 16), 163, y + 10, 274, 16);
            var slider = new HSlider
            {
                AccessibilityName = name, MinValue = 0, MaxValue = 1, Step = .01,
                Value = (double)_settings.GetValue("audio", bus, 1.0)
            };
            slider.AddThemeIconOverride("grabber", thumb);
            slider.AddThemeIconOverride("grabber_highlight", thumb);
            foreach (string style in new[] { "slider", "grabber_area", "grabber_area_highlight" })
                slider.AddThemeStyleboxOverride(style, new StyleBoxEmpty());
            slider.AddThemeStyleboxOverride("focus", Frame(Colors.Transparent, Gold, 1));
            Place(design, slider, 163, y, 288, 36);
            var value = Text(design, $"{slider.Value:P0}", 32, y, 45, 36, 14, BrushInk);
            slider.ValueChanged += volume =>
            {
                SetVolume(bus, volume);
                value.Text = $"{volume:P0}";
                _settings.SetValue("audio", bus, volume);
                SaveSettings();
            };
        }
    }

    private void ShowFight()
    {
        var run = _run!;
        NewPage("BattleHUD", music: _battleMusic);
        _showingFight = true;
        BuildWorld(run.Stage);
        Fill(_page, DarkWood, 0, 0, 1920, FieldTop);
        Fill(_page, DarkWood, 0, FieldTop + FieldHeight, 1920, 1080 - FieldTop - FieldHeight);
        Fill(_page, new Color("#a27b54"), 0, FieldTop + FieldHeight, 1920, 2);
        ArtButton(_page, "battle/pause", "暂停", 22, 10, 100, 100, ShowPause);
        _baseLabel = Text(_page, "", 148, 17, 725, 50, 30, Parchment, false);
        _baseHealth = Bar(_page, 148, 77, 725, 15, Seal, "battle/health");
        _objective = UiImage(_page, $"battle/round-{run.Round}", 902, 10, 400, 100);
        _objective.MouseFilter = MouseFilterEnum.Pass;
        Text(_page, "A / D  移动镜头", 1320, 12, 290, 40, 25, Parchment);
        _enemyScout = ActionButton(_page, "", 1320, 57, 290, 48, () =>
        {
            var enemy = run.Soldiers.Where(soldier => !soldier.Player && soldier.Health > 0)
                .MinBy(soldier => soldier.Position.X);
            if (enemy != null) SetCamera(enemy.Position.X / _data.WorldScale);
        }, size: 23);
        UiImage(_page, "battle/clock", 1628, 30, 128, 64);
        _timer = Text(_page, "", 1764, 27, 136, 70, 46, Parchment);
        UiImage(_page, "battle/supply", 25, 855, 318, 125);
        _supply = Text(_page, "", 198, 868, 119, 55, 42, BrushInk);
        _supplyReserve = Text(_page, "", 176, 927, 145, 40, 24, BrushInk);

        _recruitButtons.Clear();
        for (int i = 0; i < run.Stage.PlayerUnits.Length; i++)
        {
            int id = run.Stage.PlayerUnits[i];
            UnitRule unit = _data.Units[id];
            int x = 352 + i * 282;
            var button = ArtButton(_page, $"battle/{unit.Key}", $"{unit.Name}\n{unit.Cost} 粮草",
                x, 789, 260, 204, () =>
                {
                    if (run.Recruit(id)) UpdateBattleHUD();
                });
            button.TooltipText = $"{unit.Name}　{unit.Cost} 粮草\n{_text.DescribeUnit(unit)}";
            Text(_page, $"{unit.Name}  {unit.Cost} 粮草", x, 990, 260, 58, 27, Parchment);
            var cooldownArt = new Control { MouseFilter = MouseFilterEnum.Ignore };
            Place(_page, cooldownArt, x, 789, 260, 204);
            cooldownArt.Draw += () =>
            {
                float cooldown = run.Cooldown(id);
                if (cooldown > 0)
                    cooldownArt.DrawArc(new Vector2(130, 102), 77, -Mathf.Pi / 2, -Mathf.Pi / 2 + Mathf.Tau * cooldown,
                        48, Gold, 6, true);
            };
            _recruitButtons.Add((id, button, cooldownArt));
        }

        _orderButtons.Clear();
        void OrderButton(BattleOrder order, string label, string art, int y)
        {
            var button = ArtButton(_page, art, label, 1501, y, 382, 99, () =>
            {
                run.SetOrder(order);
                UpdateBattleHUD();
            });
            var marker = new ColorRect { Name = "OrderSelected", Color = Gold, MouseFilter = MouseFilterEnum.Ignore, Visible = false };
            Place(button, marker, 7, 16, 6, 67);
            _orderButtons.Add(order, button);
        }
        OrderButton(BattleOrder.Attack, "进攻", "battle/attack", 752);
        OrderButton(BattleOrder.Defend, "设防", "battle/defend", 861);
        OrderButton(BattleOrder.Retreat, "撤退", "battle/retreat", 970);
        UpdateBattleHUD();
        SyncWorld();
    }

    private static string TownPerks(string key) => key switch
    {
        "barracks" => "一级　基础\n二级　攻击与生命 +10%\n三级　攻击与生命 +25%",
        "granary" => "一级　基础\n二级　回复 +15%\n　　　粮草 +20\n三级　回复 +30%\n　　　粮草 +50",
        "wall" => "一级　基础\n二级　大营生命 +15%\n三级　大营生命 +35%",
        _ => "一级　基础\n二级　炮台伤害 +15%\n三级　炮台伤害 +30%"
    };

    private void ShowTown()
    {
        var run = _run!;
        if (!_showingTown) _townBuilding = 0;
        NewPage("Town", music: _townMusic);
        _showingTown = true;

        UiImage(_page, "town/map", 0, 0, 1920, 1080);
        ArtButton(_page, "town/pause", "暂停", 30, 28, 105, 105, ShowPause);
        Text(_page, $"第 {run.Round} 回合 · 城内休整", 558, 27, 804, 66, 42, BrushInk);
        UiImage(_page, "town/cash", 1689, 30, 190, 104);
        Text(_page, $"{run.Money}", 1761, 41, 102, 78, 40, BrushInk);

        UiImage(_page, "town/benefits", 32, 168, 250, 323);
        Text(_page, $"兵力  {run.Soldiers.Count(s => s.Player)}\n士兵攻击  {run.SoldierAttack:P0}\n士兵生命  {run.Benefit(0, "soldierHealthMultipliers"):P0}\n粮草回复  {run.Benefit(1, "costRateMultipliers"):P0}\n粮草总量  +{run.Benefit(1, "supplyBonuses"):0}\n大营生命  {run.Benefit(2, "fortressHealthMultipliers"):P0}\n炮台伤害  {run.TurretDamage:P0}",
            54, 225, 208, 244, 23, BrushInk, false);

        for (int i = 0; i < _data.Buildings.Length; i++)
        {
            int index = i;
            var building = _data.Buildings[i];
            var site = building.Key switch
            {
                "barracks" => new Vector2(698, 385),
                "granary" => new Vector2(1370, 905),
                "wall" => new Vector2(425, 874),
                _ => new Vector2(1234, 579)
            };
            string icon = $"town/buildings/{building.Key}-{run.Levels[i]}";
            var size = UiTexture(icon).GetSize();
            size *= Mathf.Min(265 / size.X, 282 / size.Y);
            var buildingButton = ArtButton(_page, icon, building.Name, site.X - size.X / 2, site.Y - size.Y, size.X, size.Y, () =>
            {
                _townBuilding = index;
                ShowTown();
            });
            buildingButton.TooltipText = $"{building.Name} · {run.Levels[i]} 级\n{_text.Buildings[building.Key]}";
            float labelX = site.X - 89;
            var namePlate = new Panel { MouseFilter = MouseFilterEnum.Ignore };
            namePlate.AddThemeStyleboxOverride("panel", Frame(i == _townBuilding ? Seal : Parchment, BrushInk));
            Place(_page, namePlate, labelX, site.Y - 9, 178, 42);
            Text(namePlate, $"{building.Name}  {run.Levels[i]}级", 5, 0, 168, 42, 24, i == _townBuilding ? Colors.White : BrushInk);
        }

        var selected = _data.Buildings[_townBuilding];
        var detail = new Panel { MouseFilter = MouseFilterEnum.Ignore };
        var detailStyle = Frame(new Color("#f0e5d1"), BrushInk, 3);
        detailStyle.SetCornerRadiusAll(12);
        detail.AddThemeStyleboxOverride("panel", detailStyle);
        Place(_page, detail, 1527, 157, 349, 676);
        Text(detail, selected.Name, 25, 13, 299, 65, 46, BrushInk);
        UiImage(detail, "town/level", 32, 79, 212, 57);
        Text(detail, $"{run.Levels[_townBuilding]} 级", 249, 81, 66, 51, 27, BrushInk);
        Text(detail, _text.Buildings[selected.Key], 25, 151, 299, 152, 21, BrushInk, false).VerticalAlignment = VerticalAlignment.Top;
        UiImage(detail, "town/perks", 35, 313, 279, 256);
        Text(detail, TownPerks(selected.Key), 54, 356, 241, 198, 22, BrushInk, false);
        int cost = run.UpgradeCost(_townBuilding);
        var upgrade = ArtButton(detail, "town/upgrade", cost == 0 ? "已升满" : $"升级 · {cost} 钱", 27, 587, 158, 73, () =>
        {
            if (run.Upgrade(_townBuilding)) ShowTown();
        });
        upgrade.Disabled = cost == 0 || run.Money < cost;
        Text(detail, cost == 0 ? "已升满" : $"{cost} 钱", 188, 594, 138, 60, 28, BrushInk);

        ArtButton(_page, "town/done", "结束休整", 835, 959, 250, 90, () =>
        {
            run.NextRound();
            ShowFight();
            ShowStory();
        });
        ArtButton(_page, "town/event", $"事件（{run.EventCount}）", 1580, 908, 303, 116, ShowTownEvent)
            .Disabled = run.EventCount == 0;
        if (run.EventCount > 0)
            Text(_page, $"{run.EventCount}", 1845, 915, 23, 29, 20, Colors.White);
    }

    private void ShowTownEvent()
    {
        const string art = "revision/event";
        var run = _run!;
        if (run.PendingEvent is not { } current) return;
        var overlay = OpenOverlay();
        UiImage(overlay, art, 0, 0, 1920, 1080);
        Text(overlay, current.Title, 362, 169, 812, 355, 64, BrushInk);
        ArtButton(overlay, UiRegion("revision/introduction", 1743, 23, 123, 123), "关闭",
            1415, 122, 67, 67, CloseOverlay);

        void Option(int choice, string label, string effect, int x, int y, int effectX, int effectY)
        {
            var button = ArtButton(overlay, UiRegion(art, x, y, 292, 116), label,
                x, y, 292, 116, () => ResolveEvent(choice));
            button.Disabled = run.Money < current.Options[choice].Cost;
            Text(button, label, 12, 6, 268, 104, 36, button.Disabled ? Seal : BrushInk);
            Text(overlay, effect, effectX + 12, effectY + 4, 431, 62, 25, BrushInk);
        }

        Option(0, current.First, current.FirstEffect, 439, 782, 368, 926);
        Option(1, current.Second, current.SecondEffect, 1066, 776, 986, 923);
    }

    private void ShowPause()
    {
        var overlay = OpenOverlay();
        ArtButton(overlay, "pause/resume", "继续", 560, 107, 800, 250, CloseOverlay);
        ArtButton(overlay, "pause/restart", "重新开始", 560, 410, 800, 250, StartRun);
        ArtButton(overlay, "pause/exit", "退出", 560, 714, 800, 250, ShowMenu);
    }

    private void ShowResult()
    {
        var run = _run!;
        bool won = run.Phase == BattlePhase.Victory;
        if (won)
        {
            _settings.SetValue("campaign", run.Stage.Key, true);
            SaveSettings();
        }
        NewPage("Results");
        Fill(_page, DarkWood, 0, 0, 1920, 1080);
        UiImage(_page, won ? "result/win" : "result/lose", 97, 94, 1040, 347);
        UiImage(_page, won ? "result/praise" : "result/encourage", 97, 460, 1200, 320);
        if (!won)
        {
            Text(_page, $"第 {run.Round} 回合 · {run.DefeatReason}", 110, 788, 1060, 54, 33, Parchment, false);
            Text(_page, _text.Round(run.Stage.Key, run.Round).Defeat, 110, 851, 1080, 158, 28, Parchment, false);
        }
        ArtButton(_page, "result/exit", "退出", 1241, 836, 284, 104, ShowMenu);
        ArtButton(_page, "result/replay", "重开", 1554, 836, 284, 104, StartRun);
    }
}
