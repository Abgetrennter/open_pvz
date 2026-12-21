// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.Json.Serialization;

namespace OpenPvz.Core;

/// <summary>
/// Additive continuous dynamics contributor (v(t+1) = v(t) + ΣΔv_i).
/// Multiple contributors stack freely on the same projectile or launched entity.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(LinearDynamics), "linear")]
[JsonDerivedType(typeof(SineWaveDynamics), "sine_wave")]
[JsonDerivedType(typeof(HomingDynamics), "homing")]
[JsonDerivedType(typeof(OrbitDynamics), "orbit")]
[JsonDerivedType(typeof(GravityWellDynamics), "gravity_well")]
[JsonDerivedType(typeof(BounceDynamics), "bounce")]
public abstract class DynamicsSpec
{
    [JsonIgnore]
    public abstract string TypeName { get; }

    public abstract DynamicsSpec Clone();
    public abstract string Summary();
}

public sealed class LinearDynamics : DynamicsSpec
{
    [JsonPropertyName("speed")] public float Speed { get; set; } = 4.2f;
    [JsonPropertyName("accel")] public float Accel { get; set; } = 0f;
    [JsonPropertyName("arc_vz")] public float ArcVz { get; set; } = 0f;
    [JsonPropertyName("gravity_z")] public float GravityZ { get; set; } = 0f;

    public override string TypeName => "linear";
    public override DynamicsSpec Clone() => new LinearDynamics { Speed = Speed, Accel = Accel, ArcVz = ArcVz, GravityZ = GravityZ };
    public override string Summary() => Accel != 0f ? $"直线({Speed:0.#}+{Accel:0.#}t)" : $"直线({Speed:0.#})";
}

public sealed class SineWaveDynamics : DynamicsSpec
{
    [JsonPropertyName("amp")] public float Amplitude { get; set; } = 1.4f;
    [JsonPropertyName("freq")] public float Frequency { get; set; } = 7.5f;
    [JsonPropertyName("phase")] public float Phase { get; set; } = 0f;

    public override string TypeName => "sine_wave";
    public override DynamicsSpec Clone() => new SineWaveDynamics { Amplitude = Amplitude, Frequency = Frequency, Phase = Phase };
    public override string Summary() => $"正弦(A={Amplitude:0.#},f={Frequency:0.#})";
}

public sealed class HomingDynamics : DynamicsSpec
{
    [JsonPropertyName("turn_rate")] public float TurnRate { get; set; } = 5.0f;
    [JsonPropertyName("range")] public float Range { get; set; } = 4.5f;
    [JsonPropertyName("speed_cap")] public float SpeedCap { get; set; } = 7.5f;

    public override string TypeName => "homing";
    public override DynamicsSpec Clone() => new HomingDynamics { TurnRate = TurnRate, Range = Range, SpeedCap = SpeedCap };
    public override string Summary() => $"追踪(r={Range:0.#})";
}

public sealed class OrbitDynamics : DynamicsSpec
{
    [JsonPropertyName("angular_speed")] public float AngularSpeed { get; set; } = 5.5f;
    [JsonPropertyName("radius")] public float Radius { get; set; } = 1.2f;
    [JsonPropertyName("pull")] public float PullStrength { get; set; } = 8.0f;

    public override string TypeName => "orbit";
    public override DynamicsSpec Clone() => new OrbitDynamics { AngularSpeed = AngularSpeed, Radius = Radius, PullStrength = PullStrength };
    public override string Summary() => $"公转(R={Radius:0.#})";
}

public sealed class GravityWellDynamics : DynamicsSpec
{
    [JsonPropertyName("strength")] public float Strength { get; set; } = 7.0f;
    [JsonPropertyName("radius")] public float Radius { get; set; } = 4.0f;
    [JsonPropertyName("repel")] public bool Repel { get; set; } = false;

    public override string TypeName => "gravity_well";
    public override DynamicsSpec Clone() => new GravityWellDynamics { Strength = Strength, Radius = Radius, Repel = Repel };
    public override string Summary() => Repel ? $"斥力({Strength:0.#})" : $"引力({Strength:0.#})";
}

public sealed class BounceDynamics : DynamicsSpec
{
    [JsonPropertyName("max_bounces")] public int MaxBounces { get; set; } = 2;
    [JsonPropertyName("bounce_bounds")] public bool BounceBounds { get; set; } = true;
    [JsonPropertyName("bounce_targets")] public bool BounceTargets { get; set; } = true;

    public override string TypeName => "bounce";
    public override DynamicsSpec Clone() => new BounceDynamics { MaxBounces = MaxBounces, BounceBounds = BounceBounds, BounceTargets = BounceTargets };
    public override string Summary() => $"反弹(x{MaxBounces})";
}

/// <summary>Evaluates stacked continuous dynamics contributions on projectiles at 100Hz.</summary>
public static class DynamicsEvaluator
{
    public static void InitializeProjectileVelocity(ProjectileRecord p, float angleDeg, float speedScale)
    {
        float initialSpeed = 0f;
        float arcVz = 0f;
        float gravityZ = 0f;

        if (p.Dynamics != null)
        {
            for (int i = 0; i < p.Dynamics.Count; i++)
            {
                if (p.Dynamics[i] is LinearDynamics lin)
                {
                    initialSpeed += lin.Speed;
                    arcVz += lin.ArcVz;
                    gravityZ += lin.GravityZ;
                }
            }
        }

        if (initialSpeed <= 0.01f)
        {
            initialSpeed = 4.0f;
        }

        float rad = angleDeg * (MathF.PI / 180f);
        float s = initialSpeed * MathF.Max(0.2f, speedScale);
        p.Vel = new Vec3(MathF.Cos(rad) * s, MathF.Sin(rad) * s, arcVz);
        p.GravityZ = gravityZ;
        p.HeadingRad = rad;
    }

    public static void StepProjectile(World world, ProjectileRecord p, float dt)
    {
        float vx = p.Vel.X;
        float vy = p.Vel.Y;
        float vz = p.Vel.Z;
        float dvx = 0f;
        float dvy = 0f;

        if (p.Dynamics != null)
        {
            for (int i = 0; i < p.Dynamics.Count; i++)
            {
                switch (p.Dynamics[i])
                {
                    case LinearDynamics lin when MathF.Abs(lin.Accel) > 1e-4f:
                    {
                        float speed = MathF.Sqrt(vx * vx + vy * vy);
                        if (speed > 1e-4f)
                        {
                            dvx += (vx / speed) * lin.Accel * dt;
                            dvy += (vy / speed) * lin.Accel * dt;
                        }
                        break;
                    }

                    case SineWaveDynamics sin:
                    {
                        // Perpendicular lateral oscillation around base heading.
                        float perpX = -MathF.Sin(p.HeadingRad);
                        float perpY = MathF.Cos(p.HeadingRad);
                        float osc = MathF.Cos(p.AgeSeconds * sin.Frequency + sin.Phase) * sin.Amplitude * sin.Frequency;
                        // Smoothly pull lateral velocity toward target oscillation without runaway integration.
                        float curLateral = vx * perpX + vy * perpY;
                        float delta = (osc - curLateral) * MathF.Min(1f, dt * 14f);
                        dvx += perpX * delta;
                        dvy += perpY * delta;
                        break;
                    }

                    case HomingDynamics hom:
                    {
                        var target = world.FindNearestHostile(p.Pos, p.Team, hom.Range, p.HitEntityIds);
                        if (target != null)
                        {
                            float dx = target.Pos.X - p.Pos.X;
                            float dy = target.Pos.Y - p.Pos.Y;
                            float dist = MathF.Sqrt(dx * dx + dy * dy);
                            if (dist > 1e-4f)
                            {
                                float curSpeed = Math.Clamp(MathF.Sqrt(vx * vx + vy * vy), 1.5f, hom.SpeedCap);
                                float desiredVx = (dx / dist) * curSpeed;
                                float desiredVy = (dy / dist) * curSpeed;
                                float blend = MathF.Min(1f, hom.TurnRate * dt);
                                dvx += (desiredVx - vx) * blend;
                                dvy += (desiredVy - vy) * blend;
                            }
                        }
                        break;
                    }

                    case OrbitDynamics orb:
                    {
                        float safeRadius = MathF.Max(0.1f, orb.Radius);
                        var anchor = world.TryGetEntity(p.Source);
                        Vec3 center = anchor != null ? anchor.Pos : p.Origin;
                        float rx = p.Pos.X - center.X;
                        float ry = p.Pos.Y - center.Y;
                        float dist = MathF.Sqrt(rx * rx + ry * ry);
                        if (dist < 0.05f) { rx = safeRadius; ry = 0f; dist = safeRadius; }
                        float nx = rx / dist;
                        float ny = ry / dist;
                        float tx = -ny;
                        float ty = nx;
                        float radialErr = safeRadius - dist;
                        float desiredVx = tx * (orb.AngularSpeed * safeRadius) + nx * (radialErr * orb.PullStrength);
                        float desiredVy = ty * (orb.AngularSpeed * safeRadius) + ny * (radialErr * orb.PullStrength);
                        float blend = MathF.Min(1f, dt * 10f);
                        dvx += (desiredVx - vx) * blend;
                        dvy += (desiredVy - vy) * blend;
                        break;
                    }

                    case GravityWellDynamics gw:
                    {
                        var target = world.FindNearestHostile(p.Pos, p.Team, gw.Radius, null);
                        if (target != null)
                        {
                            float dx = target.Pos.X - p.Pos.X;
                            float dy = target.Pos.Y - p.Pos.Y;
                            float dist = MathF.Sqrt(dx * dx + dy * dy);
                            if (dist > 0.1f)
                            {
                                float sign = gw.Repel ? -1f : 1f;
                                float pull = sign * gw.Strength / MathF.Max(0.5f, dist);
                                dvx += (dx / dist) * pull * dt;
                                dvy += (dy / dist) * pull * dt;
                            }
                        }
                        break;
                    }
                }
            }
        }

        vx = Math.Clamp(vx + dvx, -20f, 20f);
        vy = Math.Clamp(vy + dvy, -20f, 20f);
        if (p.GravityZ != 0f || vz != 0f)
        {
            vz += p.GravityZ * dt;
        }

        float nextX = p.Pos.X + vx * dt;
        float nextY = p.Pos.Y + vy * dt;
        float nextZ = MathF.Max(0f, p.Pos.Z + vz * dt);
        if (nextZ <= 0f && vz < 0f) vz = 0f;

        // Stage boundary bounce when BounceDynamics is attached and bounces remain.
        if (p.BouncesRemaining > 0 && HasBoundsBounce(p))
        {
            bool bounced = false;
            if (nextY < 0.15f && vy < 0f) { nextY = 0.15f; vy = -vy; bounced = true; }
            else if (nextY > world.Stage.HeightSlots - 0.15f && vy > 0f) { nextY = world.Stage.HeightSlots - 0.15f; vy = -vy; bounced = true; }

            if (nextX < 0.05f && vx < 0f) { nextX = 0.05f; vx = -vx; bounced = true; }
            else if (nextX > world.Stage.WidthSlots - 0.05f && vx > 0f) { nextX = world.Stage.WidthSlots - 0.05f; vx = -vx; bounced = true; }

            if (bounced)
            {
                p.BouncesRemaining--;
                p.HeadingRad = MathF.Atan2(vy, vx);
            }
        }

        p.Vel = new Vec3(vx, vy, vz);
        p.Pos = new Vec3(nextX, nextY, nextZ);
        p.AgeSeconds += dt;
    }

    public static bool HasTargetBounce(ProjectileRecord p)
    {
        if (p.Dynamics == null) return false;
        for (int i = 0; i < p.Dynamics.Count; i++)
        {
            if (p.Dynamics[i] is BounceDynamics b && b.BounceTargets) return true;
        }
        return false;
    }

    private static bool HasBoundsBounce(ProjectileRecord p)
    {
        if (p.Dynamics == null) return false;
        for (int i = 0; i < p.Dynamics.Count; i++)
        {
            if (p.Dynamics[i] is BounceDynamics b && b.BounceBounds) return true;
        }
        return false;
    }
}
