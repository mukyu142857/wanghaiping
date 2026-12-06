#nullable enable annotations
using Godot;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

public partial class BattlefieldPreview : Control
{
    private static readonly Color Ink = new("#1b2725");
    private static readonly Color Paper = new("#eee2c4");
    private static readonly Color Gold = new("#e2ba73");

    private readonly ConfigFile _settings = new();
    private readonly List<(Control Control, FocusModeEnum Mode)> _modalFocusModes = new();
    private Control? _previousFocus;
    private readonly string[] _stageOrder = { "mountain", "plain", "dock", "river" };
    private GameRules _data = null!;
    private GameText _text = null!;
    private Control _page = null!;
    private Control? _overlay;
    private BattleRun? _run;
    private StageRule? _selectedStage;
    private string _difficulty = "";
    private bool _showingTitle, _story, _showingFight, _showingTown;
    private readonly List<(int Id, Button Button, Control Shape)> _recruitButtons = new();
    private readonly Dictionary<BattleOrder, Button> _orderButtons = new();
    private Label _supply = null!, _supplyReserve = null!, _timer = null!, _baseLabel = null!;
    private TextureRect _objective = null!;
    private ProgressBar _baseHealth = null!;
    private Button _enemyScout = null!;
    private AudioStreamPlayer _enemyChargeSfx = null!;
    private AudioStreamPlayer _backgroundMusic = null!;
    private AudioStreamMP3 _battleMusic = null!, _townMusic = null!;

    public override void _Ready()
    {
        try
        {
            _data = new GameRules(FileAccess.GetFileAsString("res://Data/game_data.json"));
            _text = GameText.Parse(FileAccess.GetFileAsString("res://Data/game_text.json"));
            _difficulty = _data.DefaultDifficulty;
        }
        catch (Exception exception)
        {
            GD.PushError(exception.ToString());
            AddChild(new Label { Text = "无法读取游戏数据，请检查 Data 目录。" });
            return;
        }

        Theme = new Theme
        {
            DefaultFont = new SystemFont { FontNames = new[] { "Microsoft YaHei", "Noto Sans CJK SC", "PingFang SC" } },
            DefaultFontSize = 32
        };
        _settings.Load("user://settings.cfg");
        PrepareAudio();
        ShowTitleScreen();
    }

    private void PrepareAudio()
    {
        foreach (string bus in new[] { "Master", "Music", "SFX" })
        {
            if (AudioServer.GetBusIndex(bus) < 0)
            {
                AudioServer.AddBus();
                AudioServer.SetBusName(AudioServer.BusCount - 1, bus);
            }
            SetVolume(bus, (double)_settings.GetValue("audio", bus, 1.0));
        }
        _battleMusic = GD.Load<AudioStreamMP3>("res://Audio/BattleBGM.mp3");
        _townMusic = GD.Load<AudioStreamMP3>("res://Audio/TownBGM.mp3");
        _battleMusic.Loop = true;
        _townMusic.Loop = true;
        _backgroundMusic = new AudioStreamPlayer { Name = "BackgroundMusic", Bus = "Music" };
        AddChild(_backgroundMusic);

        _enemyChargeSfx = new AudioStreamPlayer
        {
            Name = "EnemyChargeSfx", Bus = "SFX", Stream = CreateEnemyChargeCue()
        };
        AddChild(_enemyChargeSfx);
    }

    private static AudioStreamWav CreateEnemyChargeCue()
    {
        const int rate = 22050;
        const double strikeInterval = .23;
        var samples = new byte[(int)(rate * .52) * sizeof(short)];
        for (int i = 0; i < samples.Length / sizeof(short); i++)
        {
            double time = i / (double)rate;
            double strike = time < strikeInterval ? time : time - strikeInterval;
            double frequency = time < strikeInterval ? 92 : 76;
            double attack = Math.Min(strike / .008, 1);
            double drum = Math.Sin(Math.Tau * strike * (frequency - 67 * strike));
            double signal = drum * attack * Math.Exp(-strike * 17) * .56;
            BinaryPrimitives.WriteInt16LittleEndian(samples.AsSpan(i * sizeof(short), sizeof(short)), (short)(signal * short.MaxValue));
        }
        return new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = rate, Data = samples };
    }

    private static void SetVolume(string bus, double value)
    {
        int index = AudioServer.GetBusIndex(bus);
        AudioServer.SetBusMute(index, value <= 0);
        AudioServer.SetBusVolumeDb(index, Mathf.LinearToDb((float)Math.Max(.0001, value)));
    }

    private void NewPage(string name, AudioStream? music = null)
    {
        _enemyChargeSfx.Stop();
        if (_backgroundMusic.Stream != music)
        {
            _backgroundMusic.Stop();
            _backgroundMusic.Stream = music;
            if (music != null) _backgroundMusic.Play();
        }
        CloseOverlay();
        if (IsInstanceValid(_page))
        {
            RemoveChild(_page);
            _page.QueueFree();
        }
        _showingFight = _showingTown = false;
        _page = new Control { Name = name };
        AddChild(_page);
        _page.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        Fill(_page, Ink, 0, 0, 1920, 1080);
    }

    private void ShowTitleScreen()
    {
        NewPage("TitleScreen");
        _showingTitle = true;
        UiImage(_page, "menu/title", 0, 0, 1920, 1080);
        var prompt = Text(_page, "按任意键继续", 429, 990, 720, 58, 32, Colors.White);
        prompt.AddThemeColorOverride("font_outline_color", Ink);
        prompt.AddThemeConstantOverride("outline_size", 8);
    }

    private void ShowMenu()
    {
        _showingTitle = false;
        _run = null;
        NewPage("MainMenu");
        UiImage(_page, "menu/title", 0, 0, 1920, 1080);
        ArtButton(_page, "menu/campaign", "开始战役", 429, 606, 720, 200, ShowStages);
        ArtButton(_page, "menu/options", "设置", 425, 839, 350, 200, ShowSettings);
        ArtButton(_page, "menu/exit", "退出", 803, 836, 350, 200, () => GetTree().Quit());
    }

    private StageRule StageAt(int index) => _data.Stages.First(s => s.Key == _stageOrder[index]);

    private void StartRun()
    {
        if (_selectedStage == null) return;
        _run = new BattleRun(_data, _selectedStage, _difficulty, new Random());
        _run.Strike += ShowStrike;
        _run.EnemyCharge += () => _enemyChargeSfx.Play();
        ShowFight();
        ShowStory();
    }

    private void UpdateBattleHUD()
    {
        var run = _run!;
        var time = TimeSpan.FromSeconds(run.Elapsed);
        _timer.Text = $"{(int)time.TotalMinutes:00}:{time.Seconds:00}";
        _supply.Text = $"{run.Supply}";
        _supplyReserve.Text = $"余 {run.Unproduced}";
        _baseLabel.Text = $"我方大营  {Math.Ceiling(run.Home.Health)} / {run.Home.MaxHealth:0}";
        _baseHealth.MaxValue = run.Home.MaxHealth;
        _baseHealth.Value = run.Home.Health;
        int enemyCount = run.Soldiers.Count(soldier => !soldier.Player);
        _enemyScout.Disabled = enemyCount == 0;
        _enemyScout.Text = enemyCount > 0
            ? $"查看敌军（{enemyCount}）"
            : run.SecondsUntilEnemyDeployment is { } seconds
                ? $"敌军 {Math.Ceiling(seconds):0} 秒后到达"
                : "当前没有在场敌军";
        string objectiveText = _text.Round(run.Stage.Key, run.Round).Objective;
        _objective.TooltipText = run.Objective is { } target
            ? $"{objectiveText}\n目标耐久 {Math.Ceiling(target.Health)} / {target.MaxHealth:0}"
            : objectiveText;
        foreach (var (id, button, shape) in _recruitButtons)
        {
            button.Disabled = run.Supply < _data.Units[id].Cost || run.Cooldown(id) > 0;
            shape.QueueRedraw();
        }
        foreach (var (order, button) in _orderButtons)
            button.GetNode<ColorRect>("OrderSelected").Visible = order == run.Order;
    }

    private void ResolveEvent(int choice)
    {
        if (_run?.ResolveEvent(choice) == true) ShowTown();
    }

    private void SaveSettings()
    {
        var result = _settings.Save("user://settings.cfg");
        if (result != Error.Ok) GD.PushWarning($"保存设置失败 ({result})");
    }

    private Control OpenOverlay()
    {
        CloseOverlay();
        _previousFocus = GetViewport().GuiGetFocusOwner();
        foreach (var child in _page.FindChildren("*", "Control", true, false))
        {
            if (child is not Control control || control.FocusMode == FocusModeEnum.None) continue;
            _modalFocusModes.Add((control, control.FocusMode));
            control.FocusMode = FocusModeEnum.None;
        }
        _overlay = new Control { Name = "Overlay", MouseFilter = MouseFilterEnum.Stop, FocusMode = FocusModeEnum.All };
        Place(_page, _overlay, 0, 0, 1920, 1080);
        Fill(_overlay, new Color(0, 0, 0, .76f), 0, 0, 1920, 1080);
        _overlay.GrabFocus();
        return _overlay;
    }

    private void CloseOverlay()
    {
        _story = false;
        if (_overlay == null) return;
        _page.RemoveChild(_overlay);
        _overlay.QueueFree();
        _overlay = null;
        foreach (var (control, mode) in _modalFocusModes) control.FocusMode = mode;
        _modalFocusModes.Clear();
        if (IsInstanceValid(_previousFocus)) _previousFocus!.GrabFocus();
        _previousFocus = null;
    }

    public override void _Input(InputEvent input)
    {
        if (_showingTitle && input is (InputEventKey { Pressed: true, Echo: false }
            or InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true }
            or InputEventScreenTouch { Pressed: true }
            or InputEventJoypadButton { Pressed: true }))
        {
            GetViewport().SetInputAsHandled();
            ShowMenu();
            return;
        }

        if (_story && input is InputEventKey { Pressed: true, Echo: false })
        {
            GetViewport().SetInputAsHandled();
            CloseOverlay();
        }
        else if (input is InputEventKey { Keycode: Key.Escape, Pressed: true, Echo: false } && (_showingTown || _showingFight || _overlay != null))
        {
            GetViewport().SetInputAsHandled();
            if (_overlay != null) CloseOverlay();
            else ShowPause();
        }
    }

    private static void Place(Control parent, Control item, float x, float y, float width, float height)
    {
        parent.AddChild(item);
        item.Position = new Vector2(x, y);
        item.Size = new Vector2(width, height);
    }

    private static void Fill(Control parent, Color color, float x, float y, float width, float height) =>
        Place(parent, new ColorRect { Color = color, MouseFilter = MouseFilterEnum.Ignore }, x, y, width, height);

    private static StyleBoxFlat Frame(Color color, Color stroke, int border = 2)
    {
        var style = new StyleBoxFlat { BgColor = color, BorderColor = stroke };
        style.SetBorderWidthAll(border);
        return style;
    }

    private static Label Text(Control parent, string text, float x, float y, float width, float height, int size, Color color, bool centered = true)
    {
        var label = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart, MouseFilter = MouseFilterEnum.Ignore,
            HorizontalAlignment = centered ? HorizontalAlignment.Center : HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        Place(parent, label, x, y, width, height);
        label.Text = text;
        return label;
    }

    private static void PaintButton(Button button, bool primary)
    {
        Color color = primary ? Seal : Parchment;
        Color textColor = primary ? Colors.White : BrushInk;
        button.AddThemeStyleboxOverride("normal", Frame(color, BrushInk, 3));
        button.AddThemeStyleboxOverride("hover", Frame(color.Lightened(.09f), Seal, 3));
        button.AddThemeStyleboxOverride("pressed", Frame(color.Darkened(.12f), BrushInk, 3));
        button.AddThemeStyleboxOverride("disabled", Frame(new Color("#d4c2a7"), BrushInk, 2));
        button.AddThemeStyleboxOverride("focus", Frame(Colors.Transparent, Gold, 3));
        button.AddThemeColorOverride("font_color", textColor);
        button.AddThemeColorOverride("font_hover_color", textColor);
        button.AddThemeColorOverride("font_pressed_color", textColor);
        button.AddThemeColorOverride("font_focus_color", textColor);
        button.AddThemeColorOverride("font_disabled_color", BrushInk);
    }

    private static Button ActionButton(Control parent, string text, float x, float y, float width, float height,
        Action action, bool primary = false, int size = 33)
    {
        var button = new Button { Text = text };
        PaintButton(button, primary);
        button.AddThemeFontSizeOverride("font_size", size);
        Place(parent, button, x, y, width, height);
        button.Pressed += action;
        return button;
    }

    private ProgressBar Bar(Control parent, float x, float y, float width, float height, Color color, string? art = null)
    {
        var bar = new ProgressBar { ShowPercentage = false, MouseFilter = MouseFilterEnum.Ignore };
        bar.AddThemeStyleboxOverride("background", Frame(new Color("#392522"), BrushInk, 1));
        bar.AddThemeStyleboxOverride("fill", art == null ? Frame(color, color, 0) : ImageStyle(UiTexture(art), Colors.White));
        Place(parent, bar, x, y, width, height);
        return bar;
    }
}
