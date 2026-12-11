using System.Numerics;

internal static class EyeProjection
{
    public static Matrix4x4 Create(float left, float right, float up, float down, float near, float far)
    {
        if (!(near > 0 && far > near && left < right && down < up) ||
            !float.IsFinite(far) || left <= -MathF.PI / 2 || right >= MathF.PI / 2 ||
            down <= -MathF.PI / 2 || up >= MathF.PI / 2)
            throw new ArgumentOutOfRangeException(nameof(left), "Invalid eye field of view or clipping planes.");

        float l = MathF.Tan(left), r = MathF.Tan(right);
        float d = MathF.Tan(down), u = MathF.Tan(up);
        float depth = far / (near - far);

        // System.Numerics uses row vectors. OpenXR eye space looks down -Z.
        return new Matrix4x4(
            2 / (r - l), 0, 0, 0,
            0, 2 / (u - d), 0, 0,
            (r + l) / (r - l), (u + d) / (u - d), depth, -1,
            0, 0, near * depth, 0);
    }

    public static void Verify(float left, float right, float up, float down)
    {
        const float near = 0.1f, far = 1000.0f;
        var matrix = Create(left, right, up, down, near, far);
        VerifyPoint(new(MathF.Tan(left) * near, MathF.Tan(down) * near, -near, 1), new(-1, -1, 0), matrix);
        VerifyPoint(new(MathF.Tan(right) * near, MathF.Tan(up) * near, -near, 1), new(1, 1, 0), matrix);
        VerifyPoint(new(MathF.Tan(right) * far, MathF.Tan(down) * far, -far, 1), new(1, -1, 1), matrix);
    }

    private static void VerifyPoint(Vector4 point, Vector3 expected, Matrix4x4 matrix)
    {
        var clip = Vector4.Transform(point, matrix);
        var normalized = new Vector3(clip.X, clip.Y, clip.Z) / clip.W;
        if (!(Vector3.Distance(expected, normalized) < 0.0001f))
            throw new InvalidOperationException($"Eye projection mismatch: expected {expected}, received {normalized}.");
    }
}

