using Godot;
using InModifiedYear.Data;
using InModifiedYear.Simulation;

namespace InModifiedYear.Tools;

public static class DioramaRayPicker
{
    internal static float Relief(Vector3 p, float size, float scale, float domain)
    {
        float extent = SimulationPipeline.BasinMeters / domain;
        float radius2 = (p.X*p.X + p.Z*p.Z) / (size*size);
        return scale * Mathf.Pow(Mathf.Min(1, extent*extent + 3*radius2), 0.28f);
    }

    // Match field_sampling.gdshaderinc and the cutaway water vertex height.
    internal static float SurfaceHeight(SimulationSnapshot snapshot, Vector3 p, float size,
        float floor, float scale, float domain, bool includeWater)
    {
        snapshot.SampleWorld(p.X, p.Z, size, out float ground, out _, out float depth,
            out _, out _, out _, out _, out _);
        float local = Relief(p, size, scale, domain);
        return Mathf.Max(floor + 0.25f, ground * local) + (includeWater ? depth * local : 0);
    }

    public static bool TryPick(Camera3D camera, Vector2 screenPos, DioramaConfig config,
        SimulationSnapshot? snapshot, bool includeWaterSurface, out Vector3 hitLocalPos, out Vector2 hitUv, float? displayHeightScale = null, float domain = SimulationPipeline.BasinMeters)
    {
        hitLocalPos = default;
        hitUv = default;
        Vector3 origin = camera.ProjectRayOrigin(screenPos);
        Vector3 ray = camera.ProjectRayNormal(screenPos);
        float size = config.WorldSize, half = size * 0.5f, scale = displayHeightScale ?? config.HeightScale;
        float floor = -config.BaseThickness;
        // Bilinear interpolation cannot exceed the highest sample. Allow extra
        // headroom for water, which is stored separately from MaxElevation.
        float ceiling = snapshot == null ? 0 : includeWaterSurface
            ? Mathf.Max(80, snapshot.MaxElevation) * scale + 4
            : Mathf.Max(floor + 0.25f, snapshot.MaxElevation * scale) + 0.01f;
        float near = 0, far = camera.Far;
        if (!Clip(origin.X, ray.X, -half, half, ref near, ref far) ||
            !Clip(origin.Z, ray.Z, -half, half, ref near, ref far) ||
            !Clip(origin.Y, ray.Y, floor, ceiling, ref near, ref far))
            return false;

        float distance;
        if (snapshot == null)
        {
            if (Mathf.IsZeroApprox(ray.Y)) return false;
            distance = -origin.Y / ray.Y;
            if (distance < near || distance > far) return false;
        }
        else
        {
            float Clearance(float t)
            {
                Vector3 p = origin + ray * t;
                return p.Y - SurfaceHeight(snapshot, p, size, floor, scale, domain, includeWaterSurface);
            }

            // Entering below the surface hits the cutaway wall, which cannot be painted.
            if (Clearance(near) < 0) return false;
            float step = (far - near) / 64;
            int i = 1;
            while (i <= 64 && Clearance(near + i * step) > 0) i++;
            if (i > 64) return false;
            float hi = near + i * step, lo = hi - step;
            for (int j = 0; j < 10; j++)
            {
                float mid = 0.5f * (lo + hi);
                if (Clearance(mid) > 0) lo = mid;
                else hi = mid;
            }
            distance = 0.5f * (lo + hi);
        }
        hitLocalPos = origin + ray * distance;
        hitUv = ((new Vector2(hitLocalPos.X, hitLocalPos.Z) / size) + Vector2.One * 0.5f)
            .Clamp(Vector2.Zero, Vector2.One);
        return true;
    }

    private static bool Clip(float origin, float ray, float min, float max, ref float near, ref float far)
    {
        if (Mathf.IsZeroApprox(ray)) return origin >= min && origin <= max;
        float a = (min - origin) / ray, b = (max - origin) / ray;
        near = Mathf.Max(near, Mathf.Min(a, b));
        far = Mathf.Min(far, Mathf.Max(a, b));
        return near <= far;
    }
}
