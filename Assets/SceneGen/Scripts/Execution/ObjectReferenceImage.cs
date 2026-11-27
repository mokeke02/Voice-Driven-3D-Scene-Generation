using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace SceneGen.Execution
{
    /// <summary>Renders only the selected object's geometry, without copying scripts or scene state.</summary>
    public static class ObjectReferenceImage
    {
        public static byte[] Capture(GameObject source)
        {
            if (source == null) throw new ArgumentException("Select an object before refining it.");
            var root = new GameObject("Object reference studio");
            var ownedMeshes = new List<Mesh>();
            RenderTexture target = null;
            Texture2D image = null;
            var previousTarget = RenderTexture.active;
            try
            {
                // Only mesh data is copied. Cloning AgentVisible would register a second scene object.
                Vector3 studio = new Vector3(0, -10000, 0);
                Bounds bounds = default;
                bool hasGeometry = false;
                foreach (var renderer in source.GetComponentsInChildren<Renderer>())
                {
                    if (!renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                    Mesh mesh = null;
                    if (renderer is SkinnedMeshRenderer skinned)
                    {
                        mesh = new Mesh();
                        skinned.BakeMesh(mesh);
                        ownedMeshes.Add(mesh);
                    }
                    else if (renderer is MeshRenderer) mesh = renderer.GetComponent<MeshFilter>()?.sharedMesh;
                    if (mesh == null) continue;
                    var copy = new GameObject("Reference mesh", typeof(MeshFilter), typeof(MeshRenderer));
                    copy.transform.SetParent(root.transform, false);
                    copy.layer = 31;
                    copy.transform.SetPositionAndRotation(studio + renderer.transform.position - source.transform.position, renderer.transform.rotation);
                    copy.transform.localScale = renderer.transform.lossyScale;
                    copy.GetComponent<MeshFilter>().sharedMesh = mesh;
                    var copyRenderer = copy.GetComponent<MeshRenderer>();
                    copyRenderer.sharedMaterials = renderer.sharedMaterials;
                    copyRenderer.shadowCastingMode = ShadowCastingMode.Off;
                    if (hasGeometry) bounds.Encapsulate(copyRenderer.bounds);
                    else { bounds = copyRenderer.bounds; hasGeometry = true; }
                }
                if (!hasGeometry) throw new InvalidOperationException("This object has no mesh to use as an image reference.");
                var camera = new GameObject("Reference camera", typeof(Camera)).GetComponent<Camera>();
                camera.transform.SetParent(root.transform, false);
                camera.enabled = false;
                camera.cullingMask = 1 << 31;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(.94f, .94f, .94f, 1);
                camera.orthographic = true;
                camera.aspect = 1;
                float radius = Mathf.Max(.05f, bounds.extents.magnitude);
                camera.orthographicSize = radius * 1.12f;
                Vector3 direction = source.transform.rotation * new Vector3(1, .65f, -1).normalized;
                camera.transform.position = bounds.center + direction * radius * 4;
                camera.transform.LookAt(bounds.center);
                camera.nearClipPlane = Mathf.Max(.001f, radius * .01f);
                camera.farClipPlane = radius * 8;
                var light = new GameObject("Reference light", typeof(Light)).GetComponent<Light>();
                light.transform.SetParent(root.transform, false);
                light.type = LightType.Point;
                light.transform.position = bounds.center + direction * radius * 2;
                light.range = radius * 8;
                light.intensity = 2.5f;
                light.cullingMask = 1 << 31;
                light.shadows = LightShadows.None;
                target = RenderTexture.GetTemporary(512, 512, 24, RenderTextureFormat.ARGB32);
                camera.targetTexture = target;
                camera.Render();
                RenderTexture.active = target;
                image = new Texture2D(512, 512, TextureFormat.RGB24, false);
                image.ReadPixels(new Rect(0, 0, 512, 512), 0, 0);
                image.Apply();
                camera.targetTexture = null;
                return image.EncodeToPNG();
            }
            finally
            {
                RenderTexture.active = previousTarget;
                if (target != null) RenderTexture.ReleaseTemporary(target);
                if (image != null) UnityEngine.Object.Destroy(image);
                foreach (var mesh in ownedMeshes) UnityEngine.Object.Destroy(mesh);
                root.SetActive(false);
                UnityEngine.Object.Destroy(root);
            }
        }
    }
}
