#nullable enable annotations
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class BattlefieldPreview
{
    private enum UnitPose { Idle, WalkOne, WalkTwo, AttackOne, AttackTwo, Fallen }
    private sealed record ActorVisual(Node3D Body, Control HUD, ProgressBar Health, TextureRect? Status, TextureRect? Secondary,
        float HudHeight, Sprite3D? UnitSprite)
    {
        public float LastDistanceWalked;
        public double? FallenAt;
    }
    private sealed record HitTrace(MeshInstance3D Mesh, double Expires);

    private readonly Dictionary<Combatant, ActorVisual> _actors = new();
    private readonly Dictionary<string, Texture2D> _textures = new();
    private readonly List<Combatant> _removed = new();
    private readonly List<HitTrace> _traces = new();
    private const string TerrainArtPath = "res://Art/Terrain";
    private const int UnitAtlasColumns = 3, UnitAtlasRows = 2;
    private const float AttackPoseDuration = .18f, FallenPoseDuration = .65f;
    private const int FieldWidth = 1920, FieldHeight = 625;
    private const float FieldTop = 120, CameraPanSpeed = 47;
    private Node3D _world = null!;
    private Camera3D _camera = null!;
    private Control _worldHUD = null!;
    private MeshInstance3D _terrainBackdrop = null!;
    private float _cameraX;

    public override void _Process(double delta)
    {
        var run = _run;
        if (!_showingFight || run == null || _overlay != null) return;

        run.Tick((float)delta);
        if (run.Phase == BattlePhase.Town)
        {
            ShowTown();
            return;
        }
        if (run.Phase is BattlePhase.Victory or BattlePhase.Defeat)
        {
            ShowResult();
            return;
        }
        float direction = (Input.IsKeyPressed(Key.D) ? 1 : 0) - (Input.IsKeyPressed(Key.A) ? 1 : 0);
        if (direction != 0) SetCamera(_cameraX + direction * CameraPanSpeed * (float)delta);
        UpdateBattleHUD();
        SyncWorld();
    }

    private void BuildWorld(StageRule stage)
    {
        _actors.Clear();
        _traces.Clear();
        float mapLength = _data.Length / _data.WorldScale;
        var container = new SubViewportContainer { Stretch = false, MouseFilter = MouseFilterEnum.Ignore, ClipContents = true };
        Place(_page, container, 0, FieldTop, FieldWidth, FieldHeight);
        var viewport = new SubViewport
        {
            Size = new Vector2I(FieldWidth, FieldHeight), RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
            Msaa3D = Viewport.Msaa.Msaa2X, OwnWorld3D = true
        };
        container.AddChild(viewport);
        _world = new Node3D { Name = "Battlefield" };
        viewport.AddChild(_world);
        _worldHUD = new Control { ClipContents = true, MouseFilter = MouseFilterEnum.Ignore };
        Place(_page, _worldHUD, 0, FieldTop, FieldWidth, FieldHeight);
        var environment = new Godot.Environment
        {
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new Color("#f0e3cd"), AmbientLightEnergy = .55f
        };
        _world.AddChild(new WorldEnvironment { Environment = environment });
        _world.AddChild(new DirectionalLight3D { LightEnergy = 1.18f, RotationDegrees = new Vector3(-45, -30, 0) });
        _camera = new Camera3D
        {
            Projection = Camera3D.ProjectionType.Orthogonal, Current = true, Far = 600f,
            Size = mapLength / 3 * FieldHeight / FieldWidth
        };
        _world.AddChild(_camera);
        // Render the landscape behind the actors in the same opaque viewport.
        _terrainBackdrop = new MeshInstance3D
        {
            Name = "TerrainBackdrop",
            Mesh = new QuadMesh { Size = new Vector2(mapLength + .2f, _camera.Size + .2f) },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            MaterialOverride = new StandardMaterial3D
            {
                AlbedoTexture = GD.Load<Texture2D>($"{TerrainArtPath}/{stage.Key}/landscape.jpg"),
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
            }
        };
        _camera.AddChild(_terrainBackdrop);
        SetCamera(-mapLength / 3);
    }

    private void SetCamera(float x)
    {
        float limit = _data.Length / _data.WorldScale / 3;
        x = Mathf.Clamp(x, -limit, limit);
        _cameraX = x;
        _terrainBackdrop.Position = new Vector3(-x, 0, -400f);
        _camera.Position = new Vector3(x, 80, 156);
        _camera.LookAt(new Vector3(x, 5, -3));
    }

    private Vector3 WorldPosition(Combatant target, float height = 0) =>
        new(target.Position.X / _data.WorldScale, height, target.Position.Y / _data.WorldScale);

    private ActorVisual CreateActor(Combatant target)
    {
        var body = new Node3D();
        _world.AddChild(body);
        Color color = target.Player ? new Color("#93c2b1") : new Color("#d88d78");
        bool soldier = target.Kind == TargetKind.Soldier;
        float hudHeight;
        Sprite3D? unitSprite = null;
        if (soldier)
        {
            var unit = target.Unit!;
            string atlasPath = $"res://Art/Units/{unit.Key}.png";
            bool animated = ResourceLoader.Exists(atlasPath);
            string texturePath = animated ? atlasPath : unit.Texture;
            if (!_textures.TryGetValue(texturePath, out var texture))
            {
                texture = GD.Load<Texture2D>(texturePath);
                _textures.Add(texturePath, texture);
            }
            float size = _data.UnitSize / _data.WorldScale * unit.DisplayScale;
            int columns = animated ? UnitAtlasColumns : 1;
            unitSprite = new Sprite3D
            {
                Name = "UnitArt",
                Texture = texture, Hframes = columns, Vframes = animated ? UnitAtlasRows : 1,
                PixelSize = size * columns / texture.GetWidth(),
                Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, Shaded = false,
                Position = new Vector3(0, size * (animated ? .42f : .5f), 0)
            };
            body.AddChild(unitSprite);
            hudHeight = animated ? size * .83f + .55f : size + 1;
        }
        else
        {
            var run = _run!;
            bool fortress = target.Kind == TargetKind.Fortress;
            string fileName = fortress
                ? $"{run.Stage.Key}/{(target.Player ? "player-fort" : "enemy-fort")}.png"
                : $"outpost-{target.OutpostNumber}.png";
            var texture = GD.Load<Texture2D>($"{TerrainArtPath}/{fileName}");
            float mapEndMargin = (_data.Length / 2 - _data.FortressX) / _data.WorldScale;
            float pixelSize = fortress
                ? Mathf.Max((mapEndMargin + 2f) * 2 / texture.GetWidth(), _camera.Size * 1.07f / texture.GetHeight())
                : Mathf.Min(13f / texture.GetWidth(), 11.5f / texture.GetHeight());
            float height = texture.GetHeight() * pixelSize;
            // Offset along the viewing ray so buildings do not hide units standing in the same lane.
            var artPosition = (fortress ? new Vector3(0, 5, -3) : new Vector3(0, height * .55f, 0))
                - _camera.Basis.Z * 55f;
            var art = new Sprite3D
            {
                Name = "StructureArt",
                Texture = texture, PixelSize = pixelSize, Shaded = false,
                Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
                AlphaCut = SpriteBase3D.AlphaCutMode.OpaquePrepass,
                Position = artPosition
            };
            body.AddChild(art);
            hudHeight = height * 1.1f + 1.5f;
        }

        var hud = new Control { MouseFilter = MouseFilterEnum.Ignore };
        _worldHUD.AddChild(hud);
        float pixels = _data.Length / 3 / FieldWidth;
        float width = soldier ? _data.UnitSize / pixels : 170;
        var bar = Bar(hud, -width / 2, 0, width, soldier ? 30 / pixels : 7, color, soldier ? "unit/health" : null);
        TextureRect? status = null, secondary = null;
        if (soldier)
        {
            var unit = target.Unit!;
            var description = new Control
            {
                Name = "UnitDescription",
                MouseFilter = MouseFilterEnum.Pass,
                TooltipText = $"{unit.Name}\n{_text.DescribeUnit(unit)}"
            };
            Place(hud, description, -width / 2, 8, width, hudHeight * FieldWidth / (_data.Length / _data.WorldScale / 3));

            float chipWidth = 275 / pixels;
            float chipHeight = 100 / pixels;
            status = StatusChip(hud, width / 2 + 5, chipWidth, chipHeight);
            secondary = StatusChip(hud, width / 2 + chipWidth + 10, chipWidth, chipHeight);
        }
        else
        {
            string title = target.Kind == TargetKind.Outpost
                ? $"小营地 {target.OutpostNumber}"
                : target.Player ? "我方大营" : "敌方大营";
            bool isObjective = target == _run!.Objective;
            bar.Visible = target.Kind == TargetKind.Fortress || isObjective;
            var label = Text(hud, isObjective ? $"{title} · 目标" : title,
                -124, -31, 248, 31, 24, Paper);
            label.AddThemeColorOverride("font_outline_color", Ink);
            label.AddThemeConstantOverride("outline_size", 5);
        }
        return new ActorVisual(body, hud, bar, status, secondary, hudHeight, unitSprite);
    }

    private static TextureRect StatusChip(Control parent, float x, float width, float height)
    {
        var icon = new TextureRect
        {
            Name = "StatusIcon",
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            MouseFilter = MouseFilterEnum.Ignore,
            Visible = false
        };
        Place(parent, icon, x, -height / 2, width, height);
        return icon;
    }

    private void SetStatusIcon(TextureRect icon, string? art)
    {
        icon.Visible = art != null;
        if (art != null) icon.Texture = UiTexture($"unit/{art}");
    }

    private void SyncWorld()
    {
        var run = _run!;
        _removed.Clear();
        foreach (var (target, visual) in _actors)
        {
            if (target.Health > 0 && (target.Kind == TargetKind.Soldier ? run.Soldiers.Contains(target) : run.Targets.Contains(target))) continue;
            if (target.Health <= 0 && ShowFallenPose(visual, run.Elapsed)) continue;
            visual.Body.QueueFree();
            visual.HUD.QueueFree();
            _removed.Add(target);
        }
        foreach (var target in _removed) _actors.Remove(target);
        foreach (var target in run.Targets.Concat(run.Soldiers))
        {
            if (target.Health <= 0) continue;
            if (!_actors.TryGetValue(target, out var visual))
            {
                visual = CreateActor(target);
                _actors.Add(target, visual);
            }
            visual.Body.Position = WorldPosition(target);
            if (visual.UnitSprite is { } sprite) UpdateUnitPose(target, visual, sprite, run.Elapsed);
            var hudPosition = WorldPosition(target, visual.HudHeight);
            Vector2 hudOnScreen = _camera.UnprojectPosition(hudPosition);
            if (target.Kind == TargetKind.Fortress) hudOnScreen.Y = Mathf.Max(36, hudOnScreen.Y);
            visual.HUD.Position = hudOnScreen;
            visual.HUD.Visible = !_camera.IsPositionBehind(hudPosition);
            visual.Health.MaxValue = target.MaxHealth;
            visual.Health.Value = target.Health;
            if (target.Kind == TargetKind.Soldier)
            {
                bool broken = run.Elapsed < target.ArmorBreakUntil;
                string? primary = broken ? "armor" : target.Hidden ? "hidden" : null;
                string? secondary = run.Elapsed < target.StunUntil ? "stun" : target.Unit!.Id == 7 ||
                    (target.Unit.Id == 13 && !broken) ? "reduction" : null;
                SetStatusIcon(visual.Status!, primary ?? secondary);
                SetStatusIcon(visual.Secondary!, primary == null ? null : secondary);
            }
        }
        for (int i = _traces.Count - 1; i >= 0; i--)
        {
            if (_traces[i].Expires > run.Elapsed) continue;
            _traces[i].Mesh.QueueFree();
            _traces.RemoveAt(i);
        }
    }

    private void UpdateUnitPose(Combatant soldier, ActorVisual visual, Sprite3D sprite, double elapsed)
    {
        // Source sheets face the opposing camp. Mirror only when the soldier turns away from it.
        sprite.FlipH = soldier.FacingRight != soldier.Player;
        sprite.Modulate = soldier.Hidden ? new Color(1, 1, 1, .35f) : Colors.White;
        if (sprite.Hframes != UnitAtlasColumns) return;

        bool moving = soldier.DistanceWalked > visual.LastDistanceWalked;
        visual.LastDistanceWalked = soldier.DistanceWalked;
        double attackAge = elapsed + soldier.Unit!.Interval - soldier.NextStrike;
        if (soldier.NextStrike > 0 && attackAge < AttackPoseDuration * 2 && elapsed >= soldier.StunUntil)
        {
            sprite.Frame = (int)(attackAge < AttackPoseDuration ? UnitPose.AttackOne : UnitPose.AttackTwo);
        }
        else if (moving)
        {
            int step = (int)(soldier.DistanceWalked / (_data.UnitSize / 8));
            sprite.Frame = (int)(step % 2 == 0 ? UnitPose.WalkOne : UnitPose.WalkTwo);
        }
        else
        {
            sprite.Frame = (int)UnitPose.Idle;
        }
    }

    private static bool ShowFallenPose(ActorVisual visual, double elapsed)
    {
        if (visual.UnitSprite is not { Hframes: UnitAtlasColumns } sprite) return false;
        visual.FallenAt ??= elapsed;
        double age = elapsed - visual.FallenAt.Value;
        if (age >= FallenPoseDuration) return false;

        visual.HUD.Hide();
        sprite.Frame = (int)UnitPose.Fallen;
        sprite.Modulate = new Color(1, 1, 1, Mathf.Clamp((float)(FallenPoseDuration - age) / .28f, 0, 1));
        return true;
    }

    private void ShowStrike(Combatant attacker, Combatant victim)
    {
        if (!_showingFight || _run == null) return;
        var from = WorldPosition(attacker, attacker.Kind == TargetKind.Fortress ? 19 : 5);
        var to = WorldPosition(victim, victim.Kind == TargetKind.Fortress ? 13 : 4);
        var vector = to - from;
        if (vector.Length() < .1f) return;
        var geometry = new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(.21f, .21f, vector.Length()) },
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                AlbedoColor = attacker.Player ? new Color("#ffe0a3") : new Color("#ff946e")
            },
            Position = (from + to) / 2
        };
        _world.AddChild(geometry);
        geometry.LookAt(to, Mathf.Abs(vector.Normalized().Dot(Vector3.Up)) > .98f ? Vector3.Right : Vector3.Up);
        _traces.Add(new HitTrace(geometry, _run.Elapsed + .13));
    }
}
