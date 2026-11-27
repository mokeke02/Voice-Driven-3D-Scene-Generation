using UnityEngine;

namespace SceneGen.Execution
{
    /// <summary>
    /// The landscape that the user stands on and objects rest on: the original
    /// ground or the generated terrain, both on the Ground layer. Scene objects are
    /// never ground, so rays and height probes pass through them.
    /// </summary>
    public static class Ground
    {
        public static int Layer => LayerMask.NameToLayer("Ground");

        /// <summary>Nearest ground hit along the ray.</summary>
        public static bool Raycast(Ray ray, float distance, out Vector3 point)
        {
            bool hit = Physics.Raycast(ray, out var info, distance, 1 << Layer, QueryTriggerInteraction.Ignore);
            point = hit ? info.point : default;
            return hit;
        }

        /// <summary>Ground height at x/z. False outside the ground.</summary>
        public static bool TryHeight(float x, float z, out float y)
        {
            bool hit = Raycast(new Ray(new Vector3(x, 1000f, z), Vector3.down), 2000f, out var point);
            y = point.y;
            return hit;
        }
    }
}
