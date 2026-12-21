// SPDX-License-Identifier: GPL-3.0-or-later
using Godot;
using OpenPvz.Core;

namespace OpenPvz.Godot;

/// <summary>
/// Channel B continuous-2.5D projectile renderer:
/// MultiMeshInstance2D for thousands of bodies + shadows, plus depth-colored curved velocity trails
/// so sine-wave, homing, orbit, bounce, and recursive split chains read unmistakably at a glance.
/// </summary>
public partial class ProjectileMultiMeshRenderer : Node2D
{
    private const int Capacity = 2500;
    private MultiMeshInstance2D _shadowLayer = null!;
    private MultiMeshInstance2D _bodyLayer = null!;
    private MultiMesh _shadowMesh = null!;
    private MultiMesh _bodyMesh = null!;
    private World? _lastWorld;

    public Vector2 StageOrigin { get; set; } = new(55f, 126f);
    public float SlotWidth { get; set; } = 81f;
    public float SlotHeight { get; set; } = 93f;
    public float HeightPixelsPerUnit { get; set; } = 56f;

    public override void _Ready()
    {
        var discTex = CreateSoftDiscTexture(32);

        _shadowMesh = CreateQuadMultiMesh(18f, 8f);
        _shadowLayer = new MultiMeshInstance2D
        {
            Name = "ProjectileShadows",
            Multimesh = _shadowMesh,
            Texture = discTex,
            ZIndex = 12,
        };
        AddChild(_shadowLayer);

        _bodyMesh = CreateQuadMultiMesh(20f, 20f);
        _bodyLayer = new MultiMeshInstance2D
        {
            Name = "ProjectileBodies",
            Multimesh = _bodyMesh,
            Texture = discTex,
            ZIndex = 26,
        };
        AddChild(_bodyLayer);
        ZIndex = 24;
    }

    public Vector2 ToScreen(Vec3 pos) =>
        new(StageOrigin.X + pos.X * SlotWidth, StageOrigin.Y + pos.Y * SlotHeight - pos.Z * HeightPixelsPerUnit);

    public void SyncFromWorld(World world)
    {
        _lastWorld = world;
        var list = world.Projectiles;
        int count = Math.Min(list.Count, Capacity);
        _shadowMesh.VisibleInstanceCount = count;
        _bodyMesh.VisibleInstanceCount = count;

        for (int i = 0; i < count; i++)
        {
            var p = list[i];
            float screenX = StageOrigin.X + p.Pos.X * SlotWidth;
            float groundY = StageOrigin.Y + p.Pos.Y * SlotHeight;
            float bodyY = groundY - p.Pos.Z * HeightPixelsPerUnit;
            float s = Math.Clamp(p.Scale, 0.35f, 4.0f);

            var shadowXform = Transform2D.Identity.Scaled(new Vector2(s, s));
            shadowXform.Origin = new Vector2(screenX, groundY + 12f);
            _shadowMesh.SetInstanceTransform2D(i, shadowXform);
            _shadowMesh.SetInstanceColor(i, new Color(0f, 0f, 0f, 0.28f));

            var bodyXform = Transform2D.Identity.Scaled(new Vector2(s, s));
            bodyXform.Origin = new Vector2(screenX, bodyY);
            _bodyMesh.SetInstanceTransform2D(i, bodyXform);
            _bodyMesh.SetInstanceColor(i, GetProjectileColor(p));
        }

        QueueRedraw();
    }

    public override void _Draw()
    {
        if (_lastWorld == null) return;
        var list = _lastWorld.Projectiles;
        int limit = Math.Min(list.Count, 300); // Draw smooth trails for active projectiles without hurting FPS
        for (int i = 0; i < limit; i++)
        {
            var p = list[i];
            if (!p.Alive || p.TrailCount < 2) continue;
            Color baseCol = GetProjectileColor(p);
            float baseWidth = p.PayloadDepth == 0 ? 4.2f : (p.PayloadDepth == 1 ? 2.8f : 2.0f);

            int start = (p.TrailHead - p.TrailCount + p.Trail.Length) % p.Trail.Length;
            Vector2 prev = ToScreen(p.Trail[start]);
            for (int k = 1; k < p.TrailCount; k++)
            {
                int idx = (start + k) % p.Trail.Length;
                Vector2 cur = ToScreen(p.Trail[idx]);
                float alpha = (float)k / p.TrailCount * 0.65f;
                DrawLine(prev, cur, new Color(baseCol.R, baseCol.G, baseCol.B, alpha), baseWidth * ((float)k / p.TrailCount), antialiased: true);
                prev = cur;
            }
            // Connect latest trail sample to live position
            DrawLine(prev, ToScreen(p.Pos), new Color(baseCol.R, baseCol.G, baseCol.B, 0.78f), baseWidth, antialiased: true);
        }
    }

    private static Color GetProjectileColor(ProjectileRecord p)
    {
        if ((p.Tags & EntityTags.Fire) != 0 || p.VisualId.Contains("fire", StringComparison.OrdinalIgnoreCase))
            return new Color(1.0f, 0.44f, 0.12f);
        if ((p.Tags & EntityTags.Ice) != 0 || p.VisualId.Contains("snow", StringComparison.OrdinalIgnoreCase))
            return new Color(0.36f, 0.88f, 1.0f);
        if ((p.Tags & EntityTags.Electric) != 0 || p.VisualId.Contains("glitch", StringComparison.OrdinalIgnoreCase))
            return p.PayloadDepth > 0 ? new Color(0.24f, 0.96f, 0.92f) : new Color(0.88f, 0.25f, 1.0f);
        if ((p.Tags & EntityTags.Metal) != 0)
            return new Color(0.86f, 0.90f, 0.96f);
        if (p.PayloadDepth > 0 || (p.Tags & EntityTags.SplitChild) != 0)
            return new Color(0.62f, 1.0f, 0.34f);
        return new Color(0.28f, 0.90f, 0.26f);
    }

    private static MultiMesh CreateQuadMultiMesh(float w, float h) => new()
    {
        TransformFormat = MultiMesh.TransformFormatEnum.Transform2D,
        UseColors = true,
        InstanceCount = Capacity,
        VisibleInstanceCount = 0,
        Mesh = new QuadMesh { Size = new Vector2(w, h) },
    };

    private static ImageTexture CreateSoftDiscTexture(int size)
    {
        var img = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
        float half = size * 0.5f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = (x + 0.5f - half) / half;
                float dy = (y + 0.5f - half) / half;
                float r = MathF.Sqrt(dx * dx + dy * dy);
                if (r > 1f) img.SetPixel(x, y, Colors.Transparent);
                else
                {
                    float hi = r < 0.42f ? 1.0f : 0.86f;
                    float a = r > 0.85f ? (1f - r) / 0.15f : 1f;
                    img.SetPixel(x, y, new Color(hi, hi, hi, a));
                }
            }
        }
        return ImageTexture.CreateFromImage(img);
    }
}
