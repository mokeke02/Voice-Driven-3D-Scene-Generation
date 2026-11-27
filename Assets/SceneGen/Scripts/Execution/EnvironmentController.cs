using System;
using System.Collections;
using SceneGen.SceneState;
using SceneGen.Transport;
using UnityEngine;

namespace SceneGen.Execution
{
    /// <summary>
    /// set_environment: a generated low-poly landscape (ground palette, terrain
    /// shape, water and fog) that replaces the scene's original ground. Heights are
    /// a pure function of the settings, so a saved world rebuilds the same terrain
    /// and placement can test for water without raycasts. The area around the
    /// origin stays flat so the user never stands on a slope.
    /// </summary>
    public class EnvironmentController : MonoBehaviour
    {
        public const float WaterLevel = -0.4f;
        public const float HalfExtent = Size * 0.5f - 5f;
        private const float Size = 200f;
        private const int Cells = 80;
        private const float FlatRadius = 7f;

        // "original" keeps the scene's own ground, for weather or fog without a generated landscape.
        public static readonly string[] Grounds = { "original", "grass", "meadow", "forest_floor", "sand", "snow", "dirt", "stone", "pavement", "wood" };
        public static readonly string[] Terrains = { "flat", "hills", "dunes", "mountains" };
        public static readonly string[] Waters = { "none", "sea", "lake", "river" };
        public static readonly string[] Fogs = { "none", "light", "dense" };

        [Tooltip("Ground objects hidden while a generated landscape is shown. Empty finds the root object named GrassGround.")]
        [SerializeField] private GameObject[] originalGround;
        [SerializeField] private float morphSeconds = 1.2f;

        private GameObject _terrain;
        private GameObject _water;
        private Mesh _mesh;
        private MeshCollider _collider;
        private Material _waterMaterial;
        private Vector3[] _vertices;
        private Color[] _colors;
        private float[] _cornerHeights;
        private EnvironmentSettings _current;
        private bool _savedFog;
        private bool _originalFog;
        private FogMode _originalFogMode;
        private float _originalFogDensity;
        private Color _originalFogColor;

        public float MorphSeconds => morphSeconds;

        /// <summary>The applied landscape, or null while the original ground is shown.</summary>
        public EnvironmentSettings Current => _current;

        public static bool IsValid(string value, string[] allowed) => value == null || Array.IndexOf(allowed, value) >= 0;

        /// <summary>True when the point lies below the generated water surface.</summary>
        public bool IsUnderwater(float x, float z) =>
            IsGenerated(_current) && _current.Water != "none" && SurfaceHeight(_current, x, z) < WaterLevel + 0.15f;

        /// <summary>True when the settings describe a generated terrain rather than the original ground.</summary>
        public static bool IsGenerated(EnvironmentSettings settings) => settings != null && settings.Ground != "original";

        /// <summary>
        /// Height of the rendered terrain at x/z: the landscape function sampled at
        /// grid corners and interpolated across the same two triangles per cell as
        /// the mesh, so objects placed with it rest exactly on the collider.
        /// </summary>
        public static float SurfaceHeight(EnvironmentSettings settings, float x, float z)
        {
            float cell = Size / Cells;
            float gx = Mathf.Clamp((x + Size * 0.5f) / cell, 0f, Cells - 0.0001f);
            float gz = Mathf.Clamp((z + Size * 0.5f) / cell, 0f, Cells - 0.0001f);
            int cx = (int)gx, cz = (int)gz;
            float fx = gx - cx, fz = gz - cz;
            float x0 = cx * cell - Size * 0.5f, z0 = cz * cell - Size * 0.5f;
            float h00 = Height(settings, x0, z0), h10 = Height(settings, x0 + cell, z0);
            float h01 = Height(settings, x0, z0 + cell), h11 = Height(settings, x0 + cell, z0 + cell);
            return fx + fz <= 1f
                ? h00 + (h10 - h00) * fx + (h01 - h00) * fz
                : h11 + (h01 - h11) * (1f - fx) + (h10 - h11) * (1f - fz);
        }

        /// <summary>Continuous landscape function at x/z; 0 is the flat standing area.</summary>
        private static float Height(EnvironmentSettings settings, float x, float z)
        {
            float distance = Mathf.Sqrt(x * x + z * z);
            float rim = Smooth(FlatRadius, FlatRadius + 10f, distance);
            float ox = settings.Seed % 997 * 0.731f, oz = settings.Seed / 997 % 997 * 0.519f;
            float yaw = settings.WaterYaw * Mathf.Deg2Rad;
            float along = x * Mathf.Sin(yaw) + z * Mathf.Cos(yaw);
            float across = x * Mathf.Cos(yaw) - z * Mathf.Sin(yaw);
            float h;
            switch (settings.Terrain)
            {
                case "hills": h = (Fbm(x, z, ox, oz, 1f / 28f) - 0.35f) * 7f; break;
                case "dunes":
                    float ridge = Mathf.Abs(Mathf.Sin(across / 7f + Mathf.PerlinNoise(x * 0.04f + ox, z * 0.04f + oz) * 3f));
                    h = 1.8f * ridge * ridge + Fbm(x, z, ox, oz, 1f / 15f) * 0.6f;
                    break;
                case "mountains":
                    float ridged = 1f - Mathf.Abs(Fbm(x, z, ox, oz, 1f / 45f) * 2f - 1f);
                    h = (Fbm(x, z, ox, oz, 1f / 22f) - 0.35f) * 3f + Smooth(30f, 80f, distance) * ridged * ridged * 34f;
                    break;
                default: h = (Mathf.PerlinNoise(x * 0.08f + ox, z * 0.08f + oz) - 0.5f) * 0.3f; break;
            }
            h *= rim;
            switch (settings.Water)
            {
                case "sea": h = Mathf.Lerp(h, -3f, Smooth(12f, 26f, along)); break;
                case "lake":
                    float lake = Vector2.Distance(new Vector2(x, z), new Vector2(Mathf.Sin(yaw), Mathf.Cos(yaw)) * 24f);
                    h = Mathf.Lerp(h, -2.5f, Smooth(12f, 6f, lake));
                    break;
                case "river": h = Mathf.Lerp(h, -2f, Smooth(5f, 2f, Mathf.Abs(along - 16f))); break;
            }
            return h;
        }

        /// <summary>
        /// Shows a landscape: morphs heights and colors from the current ground over
        /// morphSeconds, or applies instantly for restored worlds. Null restores the
        /// original ground.
        /// </summary>
        public IEnumerator Apply(EnvironmentSettings target, bool instant)
        {
            if (!_savedFog)
            {
                _savedFog = true;
                _originalFog = RenderSettings.fog;
                _originalFogMode = RenderSettings.fogMode;
                _originalFogDensity = RenderSettings.fogDensity;
                _originalFogColor = RenderSettings.fogColor;
            }
            if (!IsGenerated(target))
            {
                if (_terrain != null) _terrain.SetActive(false);
                if (_water != null) _water.SetActive(false);
                SetOriginalGround(true);
                RenderSettings.fogMode = target == null ? _originalFogMode : FogMode.ExponentialSquared;
                RenderSettings.fogColor = _originalFogColor;
                float density = target == null ? 0f : FogDensity(target);
                RenderSettings.fog = target == null ? _originalFog : density > 0f;
                RenderSettings.fogDensity = target == null ? _originalFogDensity : density;
                _current = target;
                EnvironmentState.Landscape = target;
                yield break;
            }
            EnsureObjects();
            int corners = (Cells + 1) * (Cells + 1);
            var from = (float[])_cornerHeights.Clone();
            var to = new float[corners];
            for (int i = 0; i < corners; i++) to[i] = Height(target, CornerX(i), CornerZ(i));
            if (!IsGenerated(_current))
            {
                Array.Clear(from, 0, from.Length);
                PaintColors(new EnvironmentSettings(), from, _colors);
            }
            var fromColors = (Color[])_colors.Clone();
            var toColors = new Color[_colors.Length];
            PaintColors(target, to, toColors);

            _terrain.SetActive(true);
            SetOriginalGround(false);
            bool hadWater = _water.activeSelf;
            bool wantsWater = target.Water != "none";
            _water.SetActive(hadWater || wantsWater);
            float fromAlpha = hadWater ? _waterMaterial.GetColor("_BaseColor").a : 0f;
            float toAlpha = wantsWater ? 0.78f : 0f;
            float fromFog = RenderSettings.fog ? RenderSettings.fogDensity : 0f;
            float toFog = FogDensity(target);
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogColor = FogColor();
            RenderSettings.fog = fromFog > 0f || toFog > 0f;

            for (float t = instant ? 1f : 0f; t < 1f; t += Time.deltaTime / Mathf.Max(0.01f, morphSeconds))
            {
                float s = Mathf.SmoothStep(0f, 1f, t);
                Blend(from, to, fromColors, toColors, s);
                SetWaterAlpha(Mathf.Lerp(fromAlpha, toAlpha, s));
                RenderSettings.fogDensity = Mathf.Lerp(fromFog, toFog, s);
                yield return null;
            }
            Blend(from, to, fromColors, toColors, 1f);
            SetWaterAlpha(toAlpha);
            _water.SetActive(wantsWater);
            RenderSettings.fogDensity = toFog;
            RenderSettings.fog = toFog > 0f;
            _collider.sharedMesh = null;
            _collider.sharedMesh = _mesh;
            Physics.SyncTransforms();
            _current = target;
            EnvironmentState.Landscape = target;
        }

        private void Blend(float[] from, float[] to, Color[] fromColors, Color[] toColors, float s)
        {
            for (int i = 0; i < _cornerHeights.Length; i++) _cornerHeights[i] = Mathf.Lerp(from[i], to[i], s);
            for (int v = 0; v < _vertices.Length; v++)
            {
                _vertices[v].y = _cornerHeights[VertexCorner(v)];
                _colors[v] = Color.Lerp(fromColors[v], toColors[v], s);
            }
            _mesh.vertices = _vertices;
            _mesh.colors = _colors;
            _mesh.RecalculateNormals();
            _mesh.RecalculateBounds();
        }

        // ---- mesh layout: each cell has two triangles with unshared vertices ----

        private static readonly int[] CellCorner = { 0, 2, 1, 1, 2, 3 };

        private static int VertexCorner(int vertex)
        {
            int cell = vertex / 6, corner = CellCorner[vertex % 6];
            int cx = cell % Cells + (corner & 1), cz = cell / Cells + (corner >> 1);
            return cz * (Cells + 1) + cx;
        }

        private static float CornerX(int corner) => corner % (Cells + 1) * (Size / Cells) - Size * 0.5f;
        private static float CornerZ(int corner) => corner / (Cells + 1) * (Size / Cells) - Size * 0.5f;

        private void EnsureObjects()
        {
            if (_terrain != null) return;
            FindOriginalGround();
            int vertexCount = Cells * Cells * 6;
            _vertices = new Vector3[vertexCount];
            _colors = new Color[vertexCount];
            _cornerHeights = new float[(Cells + 1) * (Cells + 1)];
            var triangles = new int[vertexCount];
            for (int v = 0; v < vertexCount; v++)
            {
                int corner = VertexCorner(v);
                _vertices[v] = new Vector3(CornerX(corner), 0f, CornerZ(corner));
                triangles[v] = v;
            }
            _mesh = new Mesh { name = "Generated terrain" };
            _mesh.vertices = _vertices;
            _mesh.colors = _colors;
            _mesh.triangles = triangles;
            _mesh.RecalculateNormals();

            _terrain = new GameObject("Generated terrain") { layer = Ground.Layer };
            _terrain.AddComponent<MeshFilter>().sharedMesh = _mesh;
            var renderer = _terrain.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = CreateMaterial(Color.white, true);
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _collider = _terrain.AddComponent<MeshCollider>();
            _collider.sharedMesh = _mesh;

            _water = GameObject.CreatePrimitive(PrimitiveType.Plane);
            _water.name = "Generated water";
            // Immediate: a collider surviving to the end of this frame would let
            // placement in the same frame snap objects onto the water surface.
            DestroyImmediate(_water.GetComponent<Collider>());
            _water.transform.position = new Vector3(0f, WaterLevel, 0f);
            _water.transform.localScale = new Vector3(60f, 1f, 60f);
            _waterMaterial = CreateMaterial(new Color(0.22f, 0.47f, 0.62f, 0f), false);
            _waterMaterial.SetFloat("_Surface", 1f);
            _waterMaterial.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
            _waterMaterial.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            _waterMaterial.SetFloat("_ZWrite", 0f);
            _waterMaterial.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            var waterRenderer = _water.GetComponent<MeshRenderer>();
            waterRenderer.sharedMaterial = _waterMaterial;
            waterRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _water.SetActive(false);
        }

        private static Material CreateMaterial(Color color, bool vertexAlbedo)
        {
            var shader = Shader.Find("SceneGen/VertexColorLit") ?? Shader.Find("Universal Render Pipeline/Lit");
            var material = new Material(shader);
            material.SetColor("_BaseColor", color);
            material.SetFloat("_OcclusionFloor", 1f);
            material.SetFloat("_VertexAlbedo", vertexAlbedo ? 1f : 0f);
            return material;
        }

        private void SetWaterAlpha(float alpha)
        {
            var color = _waterMaterial.GetColor("_BaseColor");
            color.a = alpha;
            _waterMaterial.SetColor("_BaseColor", color);
        }

        private void Awake()
        {
            // The original ground's colliders join the Ground layer, so ground queries ignore scene objects.
            FindOriginalGround();
            if (originalGround != null)
                foreach (var ground in originalGround)
                    if (ground != null)
                        foreach (var collider in ground.GetComponentsInChildren<Collider>(true)) collider.gameObject.layer = Ground.Layer;
        }

        private void FindOriginalGround()
        {
            if (originalGround != null && originalGround.Length > 0) return;
            foreach (var root in gameObject.scene.GetRootGameObjects())
                if (root.name == "GrassGround") originalGround = new[] { root };
        }

        private void SetOriginalGround(bool visible)
        {
            FindOriginalGround();
            if (originalGround == null) return;
            foreach (var ground in originalGround) if (ground != null) ground.SetActive(visible);
        }

        /// <summary>Explicit fog, raised to the minimum the weather brings.</summary>
        private static float FogDensity(EnvironmentSettings settings) =>
            Mathf.Max(settings.Fog == "dense" ? 0.035f : settings.Fog == "light" ? 0.014f : 0f, AtmosphereController.WeatherFog(settings.Weather));

        private static Color FogColor()
        {
            float light = Mathf.Clamp01(RenderSettings.ambientIntensity);
            return Color.Lerp(new Color(0.08f, 0.09f, 0.12f), new Color(0.74f, 0.78f, 0.82f), light);
        }

        // ---- colors ----

        private static readonly Color[][] Palettes =
        {
            new[] { new Color(0.36f, 0.56f, 0.25f), new Color(0.31f, 0.51f, 0.22f), new Color(0.41f, 0.60f, 0.28f) },
            new[] { new Color(0.40f, 0.62f, 0.24f), new Color(0.46f, 0.66f, 0.27f), new Color(0.52f, 0.64f, 0.29f) },
            new[] { new Color(0.28f, 0.38f, 0.18f), new Color(0.34f, 0.30f, 0.19f), new Color(0.25f, 0.33f, 0.16f) },
            new[] { new Color(0.87f, 0.79f, 0.59f), new Color(0.83f, 0.74f, 0.53f), new Color(0.90f, 0.83f, 0.63f) },
            new[] { new Color(0.93f, 0.95f, 0.98f), new Color(0.86f, 0.89f, 0.94f), new Color(0.96f, 0.97f, 0.99f) },
            new[] { new Color(0.47f, 0.35f, 0.24f), new Color(0.42f, 0.31f, 0.21f), new Color(0.52f, 0.40f, 0.27f) },
            new[] { new Color(0.52f, 0.52f, 0.50f), new Color(0.46f, 0.46f, 0.45f), new Color(0.58f, 0.57f, 0.55f) },
            new[] { new Color(0.40f, 0.40f, 0.42f), new Color(0.37f, 0.37f, 0.39f), new Color(0.43f, 0.43f, 0.45f) },
            new[] { new Color(0.55f, 0.38f, 0.22f), new Color(0.50f, 0.34f, 0.20f), new Color(0.60f, 0.42f, 0.25f) },
        };
        private static readonly Color Rock = new Color(0.50f, 0.49f, 0.47f);
        private static readonly Color Snow = new Color(0.94f, 0.96f, 0.98f);
        private static readonly Color Shore = new Color(0.74f, 0.66f, 0.48f);

        private static void PaintColors(EnvironmentSettings settings, float[] heights, Color[] colors)
        {
            // Palettes follow Grounds without its leading "original" entry.
            int ground = Mathf.Max(0, Array.IndexOf(Grounds, settings.Ground) - 1);
            var palette = Palettes[ground];
            bool soft = settings.Ground == "sand" || settings.Ground == "snow" || settings.Ground == "pavement" || settings.Ground == "wood";
            for (int v = 0; v < colors.Length; v += 3)
            {
                Vector3 a = CornerPoint(VertexCorner(v), heights), b = CornerPoint(VertexCorner(v + 1), heights), c = CornerPoint(VertexCorner(v + 2), heights);
                Vector3 center = (a + b + c) / 3f;
                float slope = Vector3.Cross(b - a, c - a).normalized.y;
                uint hash = (uint)(v / 3) * 2654435761u ^ (uint)settings.Seed;
                // Spatial noise picks the palette entry, so colors form patches
                // instead of a per-triangle checkerboard.
                float patch = Mathf.PerlinNoise(center.x * 0.07f + settings.Seed % 101, center.z * 0.07f + settings.Seed % 89);
                Color color = palette[Mathf.Clamp((int)(patch * 3f), 0, 2)];
                if (settings.Water != "none" && center.y < WaterLevel + 0.35f)
                    color = Color.Lerp(settings.Ground == "sand" ? color : Shore, Color.black, center.y < WaterLevel ? 0.35f : 0.12f);
                else if (settings.Terrain == "mountains" && center.y > 18f) color = Snow;
                else if ((settings.Terrain == "mountains" && center.y > 9f) || (!soft && Mathf.Abs(slope) < 0.8f)) color = Rock;
                color *= 0.96f + (hash >> 8) % 9 * 0.01f;
                color.a = 1f;
                colors[v] = colors[v + 1] = colors[v + 2] = color;
            }
        }

        private static Vector3 CornerPoint(int corner, float[] heights) => new Vector3(CornerX(corner), heights[corner], CornerZ(corner));

        // ---- noise ----

        private static float Smooth(float edge0, float edge1, float value) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(edge0, edge1, value));

        private static float Fbm(float x, float z, float ox, float oz, float frequency)
        {
            float sum = 0f, amplitude = 0.5f, total = 0f;
            for (int octave = 0; octave < 3; octave++)
            {
                sum += Mathf.PerlinNoise(x * frequency + ox, z * frequency + oz) * amplitude;
                total += amplitude;
                amplitude *= 0.5f;
                frequency *= 2.1f;
            }
            return sum / total;
        }

        private void OnDestroy()
        {
            if (_mesh != null) Destroy(_mesh);
            if (_waterMaterial != null) Destroy(_waterMaterial);
            if (_terrain != null) Destroy(_terrain);
            if (_water != null) Destroy(_water);
        }
    }
}
