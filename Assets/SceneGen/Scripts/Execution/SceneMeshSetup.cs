using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SceneGen.SceneState;
using UnityEngine;

namespace SceneGen.Execution
{
    internal static class SceneMeshSetup
    {
        /// <summary>Gives a new mesh the original's pose, optionally its size, a grounded base and a collider.</summary>
        internal static void PrepareMesh(GameObject mesh, AgentVisible original, Transform sceneRoot, bool fitSize = false)
        {
            var from = original.transform;
            mesh.transform.SetParent(sceneRoot, false);
            mesh.transform.SetPositionAndRotation(from.position, from.rotation);
            mesh.transform.localScale = from.localScale;
            if (fitSize)
            {
                float originalSize = LongestDimension(original.gameObject);
                float replacementSize = LongestDimension(mesh);
                if (originalSize > 0.0001f && replacementSize > 0.0001f)
                    mesh.transform.localScale *= originalSize / replacementSize;
            }
            // Generated GLBs can have a centered pivot. Place their actual base on the ground.
            mesh.transform.position = PlacementValidator.SnapToGround(from.position, mesh);
            if (mesh.GetComponentInChildren<Collider>(true) == null) AddShapeColliders(mesh);
            Physics.SyncTransforms();
        }

        private static float LongestDimension(GameObject target)
        {
            var size = Vector3.Scale(SceneAssetLoader.MeshBounds(target).size, target.transform.lossyScale);
            return Mathf.Max(Mathf.Abs(size.x), Mathf.Abs(size.y), Mathf.Abs(size.z));
        }

        // One cook per mesh: clones share the task, and Unity keeps the cooked data on the mesh.
        private static readonly Dictionary<Mesh, Task> Cooking = new Dictionary<Mesh, Task>();

        /// <summary>
        /// Cooks the collision mesh on a worker thread, then assigns it. Cooking a dense
        /// generated mesh on the main thread costs 5 to 26 ms on a desktop CPU, a visible
        /// stutter on Quest. The object is not hittable until the cook finishes.
        /// </summary>
        private static async void CookOffMainThread(MeshCollider collider, Mesh mesh)
        {
            if (!Cooking.TryGetValue(mesh, out var cook))
            {
                int id = mesh.GetInstanceID();
                var options = collider.cookingOptions;
                Cooking[mesh] = cook = Task.Run(() => Physics.BakeMesh(id, false, options));
            }
            try { await cook; }
            catch (Exception failure) { Debug.LogWarning("[OperationExecutor] Collider cooking failed, cooking on the main thread: " + failure.Message); }
            finally { Cooking.Remove(mesh); }
            if (collider != null && mesh != null) collider.sharedMesh = mesh;
        }

        /// <summary>
        /// Adds one collider per mesh that follows its shape, so a ray hits the visible
        /// model rather than empty space inside a combined bounding box.
        /// </summary>
        internal static void AddShapeColliders(GameObject target)
        {
            // includeInactive: LODGroup prefabs keep non-selected levels inactive.
            foreach (var renderer in target.GetComponentsInChildren<Renderer>(true))
            {
                var mesh = renderer is SkinnedMeshRenderer skinned ? skinned.sharedMesh
                    : renderer.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh == null) continue;
                if (mesh.isReadable) CookOffMainThread(renderer.gameObject.AddComponent<MeshCollider>(), mesh);
                else
                {
                    var box = renderer.gameObject.AddComponent<BoxCollider>();
                    box.center = mesh.bounds.center;
                    box.size = mesh.bounds.size;
                }
            }
        }
    }
}
