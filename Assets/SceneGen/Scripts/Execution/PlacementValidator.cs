using UnityEngine;

namespace SceneGen.Execution
{
    /// <summary>Places objects on the ground; other scene objects never support them.</summary>
    public static class PlacementValidator
    {
        /// <summary>
        /// Returns the position with the object's base resting on the ground under the
        /// requested x/z. Outside the ground, the requested y is kept.
        /// </summary>
        public static Vector3 SnapToGround(Vector3 requested, GameObject self) =>
            Ground.TryHeight(requested.x, requested.z, out float groundY)
                ? new Vector3(requested.x, groundY + BaseOffset(self), requested.z) : requested;

        /// <summary>
        /// How far the object's pivot sits above its lowest rendered point. Snapping
        /// the pivot alone buried assets whose pivot is not at the base, so the ground
        /// hit is offset by this instead.
        /// </summary>
        private static float BaseOffset(GameObject self)
        {
            if (self == null) return 0f;
            // includeInactive: LODGroup prefabs keep non-selected levels inactive.
            var renderers = self.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0) return 0f;
            var bounds = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++) bounds.Encapsulate(renderers[i].bounds);
            return self.transform.position.y - bounds.min.y;
        }
    }
}
