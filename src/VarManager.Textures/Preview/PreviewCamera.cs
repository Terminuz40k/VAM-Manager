using System.Numerics;

namespace VarManager.Textures.Preview;

/// <summary>
/// The preview's orbit camera: it looks at <see cref="Target"/> from <see cref="Distance"/> away, turned
/// <see cref="Yaw"/> degrees around the vertical axis (0: in front of the figure, which faces +z) and
/// <see cref="Pitch"/> degrees up.
/// </summary>
public sealed record PreviewCamera(Vector3 Target, float Yaw, float Pitch, float Distance, float FieldOfView = 30)
{
    public const float MinPitch = -85;
    public const float MaxPitch = 85;

    public Vector3 Eye
    {
        get
        {
            float yaw = Yaw * MathF.PI / 180, pitch = Math.Clamp(Pitch, MinPitch, MaxPitch) * MathF.PI / 180;
            return Target + Distance * new Vector3(MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Sin(pitch), MathF.Cos(yaw) * MathF.Cos(pitch));
        }
    }

    /// <summary>The camera turned by <paramref name="yaw"/> and <paramref name="pitch"/> degrees.</summary>
    public PreviewCamera Orbit(float yaw, float pitch) =>
        this with { Yaw = (Yaw + yaw) % 360, Pitch = Math.Clamp(Pitch + pitch, MinPitch, MaxPitch) };

    /// <summary>The camera moved closer (factor below 1) or further away.</summary>
    public PreviewCamera Zoom(float factor) => this with { Distance = Math.Clamp(Distance * factor, 5f, 2000f) };

    /// <summary>The whole figure, from the front, a little above.</summary>
    public static PreviewCamera FullBody(PreviewMesh mesh, float aspect = 0.75f)
    {
        var (min, max) = mesh.Bounds() ?? (Vector3.Zero, Vector3.One);
        var center = (min + max) / 2;
        var height = max.Y - min.Y;
        var width = Math.Max(max.X - min.X, 1);
        return Frame(center, Math.Max(height, width / aspect) * 1.15f, 5, 8);
    }

    /// <summary>The face, from the front.</summary>
    public static PreviewCamera Face(PreviewMesh mesh)
    {
        var bounds = mesh.Bounds(PreviewPart.Face) ?? mesh.Bounds() ?? (Vector3.Zero, Vector3.One);
        var center = (bounds.Min + bounds.Max) / 2;
        var height = bounds.Max.Y - bounds.Min.Y;
        return Frame(center, height * 1.35f, 0, 3);
    }

    /// <summary>The torso and hips, from the front.</summary>
    public static PreviewCamera Torso(PreviewMesh mesh)
    {
        var bounds = mesh.Bounds(PreviewPart.Torso) ?? mesh.Bounds() ?? (Vector3.Zero, Vector3.One);
        var center = (bounds.Min + bounds.Max) / 2;
        var height = bounds.Max.Y - bounds.Min.Y;
        return Frame(center, height * 1.1f, 15, 5);
    }

    private static PreviewCamera Frame(Vector3 center, float span, float yaw, float pitch)
    {
        const float fov = 30;
        var distance = span / 2 / MathF.Tan(fov / 2 * MathF.PI / 180);
        return new PreviewCamera(center, yaw, pitch, distance, fov);
    }
}
