// SPDX-License-Identifier: GPL-3.0-or-later
using Godot;
using OpenPvz.Core;

namespace OpenPvz.Godot;

/// <summary>
/// Channel B high-throughput projectile renderer:
/// Renders thousands of projectiles + 2.5D ground shadows with 2 MultiMeshInstance2D nodes
/// and zero per-projectile Godot Node2D allocations (inspired by Godot-PVZ DOD architecture).
/// </summary>
public partial class ProjectileMultiMeshRenderer : Node2D
{
    private const int Capacity = 2500;
    private MultiMeshInstance2D _shadowLayer = null!;
    private MultiMeshInstance2D _bodyLayer = null!;
    private MultiMesh _shadowMesh = null!;
    private MultiMesh _bodyMesh = null!;

    public Vector2 LawnOrigin { get; set; } = new(56f, 88f);
    public float SlotWidth { get; set; } = 78f;
    public float LaneHeight { get; set; } = 92f;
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
            ZIndex = 24,
        };
        AddChild(_bodyLayer);
    }

    public void SyncFromWorld(World world)
    {
        var list = world.Projectiles;
        int count = Math.Min(list.Count, Capacity);
        _shadowMesh.VisibleInstanceCount = count;
        _bodyMesh.VisibleInstanceCount = count;

        for (int i = 0; i < count; i++)
        {
            var p = list[i];
            float screenX = LawnOrigin.X + p.X * SlotWidth;
            float groundY = LawnOrigin.Y + (p.Lane + p.YOffsetSlots + 0.5f) * LaneHeight;
            float bodyY = groundY - p.Z * HeightPixelsPerUnit;
            float s = Math.Clamp(p.Scale, 0.4f, 4.0f);

            var shadowXform = Transform2D.Identity.Scaled(new Vector2(s, s));
            shadowXform.Origin = new Vector2(screenX, groundY + 14f);
            _shadowMesh.SetInstanceTransform2D(i, shadowXform);
            _shadowMesh.SetInstanceColor(i, new Color(0f, 0f, 0f, 0.30f));

            var bodyXform = Transform2D.Identity.Scaled(new Vector2(s, s));
            bodyXform.Origin = new Vector2(screenX, bodyY);
            _bodyMesh.SetInstanceTransform2D(i, bodyXform);
            _bodyMesh.SetInstanceColor(i, GetProjectileColor(p));
        }
    }

    private static Color GetProjectileColor(ProjectileRecord p)
    {
        if ((p.Tags & EntityTags.Glitched) != 0 && p.Kind == ProjectileKind.GlitchOrb)
        {
            return new Color(0.88f, 0.25f, 1.0f, 1.0f);
        }

        return p.Kind switch
        {
            ProjectileKind.Pea => (p.Tags & EntityTags.SplitChild) != 0
                ? new Color(0.55f, 0.98f, 0.42f)
                : new Color(0.28f, 0.90f, 0.26f),
            ProjectileKind.SnowPea => new Color(0.40f, 0.88f, 1.0f),
            ProjectileKind.FirePea => new Color(1.0f, 0.42f, 0.12f),
            ProjectileKind.Melon => new Color(0.16f, 0.62f, 0.24f),
            ProjectileKind.GlitchOrb => new Color(0.95f, 0.22f, 0.85f),
            _ => Colors.White,
        };
    }

    private static MultiMesh CreateQuadMultiMesh(float w, float h)
    {
        var quad = new QuadMesh { Size = new Vector2(w, h) };
        return new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform2D,
            UseColors = true,
            InstanceCount = Capacity,
            VisibleInstanceCount = 0,
            Mesh = quad,
        };
    }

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
                if (r > 1f)
                {
                    img.SetPixel(x, y, Colors.Transparent);
                }
                else
                {
                    float highlight = r < 0.42f ? 1.0f : 0.86f;
                    float alpha = r > 0.85f ? (1f - r) / 0.15f : 1f;
                    img.SetPixel(x, y, new Color(highlight, highlight, highlight, alpha));
                }
            }
        }
        return ImageTexture.CreateFromImage(img);
    }
}
