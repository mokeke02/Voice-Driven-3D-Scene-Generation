using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using UnityEngine;

namespace SceneGen.SceneState
{
    /// <summary>A downloaded online model with the credit its license requires.</summary>
    public sealed class OnlineAsset
    {
        [JsonProperty("asset_uri")] public string AssetUri;
        [JsonProperty("provider")] public string Provider;
        [JsonProperty("id")] public string Id;
        [JsonProperty("name")] public string Name;
        [JsonProperty("category")] public string Category;
        [JsonProperty("creator")] public string Creator;
        [JsonProperty("license")] public string License;
        [JsonProperty("license_url")] public string LicenseUrl;
        // The provider's own credit line, e.g. "Telescope" by Don Carson, ... Licence at ...
        [JsonProperty("attribution")] public string Attribution;
        [JsonProperty("source_url")] public string SourceUrl;
        [JsonProperty("triangles")] public int? Triangles;
        [JsonProperty("height")] public float Height;
        [JsonProperty("size")] public float[] Size;

        public string Credit => !string.IsNullOrEmpty(Attribution) ? Attribution : $"\"{Name}\" by {Creator}, {License} ({SourceUrl}) {LicenseUrl}";
    }

    /// <summary>
    /// Online models (Poly Pizza) kept after their first use, so saved worlds and
    /// later scenes load them offline even if the model is removed online. Each
    /// asset is lib://online/&lt;provider&gt;/&lt;id&gt; and is never overwritten.
    /// </summary>
    public sealed class OnlineAssetCache
    {
        public const string UriPrefix = "lib://online/";
        private const int MaxMeshBytes = 25 * 1024 * 1024;
        private static readonly Regex Provider = new Regex("^[a-z][a-z0-9]{0,31}\\z");
        private static readonly Regex Id = new Regex("^[A-Za-z0-9_-]{1,64}\\z");
        private static OnlineAssetCache shared;
        public static OnlineAssetCache Shared
        {
            get => shared ?? (shared = new OnlineAssetCache(
                Path.Combine(Application.persistentDataPath, "online-library")));
            set => shared = value;
        }

        public string RootPath { get; }
        private readonly object sync = new object();
        private List<OnlineAsset> entries = new List<OnlineAsset>();
        public IReadOnlyList<OnlineAsset> Entries { get { lock (sync) return entries.ToList(); } }

        public OnlineAssetCache(string rootPath)
        {
            RootPath = Path.GetFullPath(rootPath);
            Reload();
        }

        public static string UriFor(string provider, string id) => UriPrefix + provider + "/" + id;

        public void Reload()
        {
            lock (sync)
            {
                string path = Path.Combine(RootPath, "manifest.json");
                try
                {
                    entries = File.Exists(path)
                        ? (JsonConvert.DeserializeObject<List<OnlineAsset>>(File.ReadAllText(path)) ?? new List<OnlineAsset>()).Where(Valid).ToList()
                        : new List<OnlineAsset>();
                }
                catch (Exception e) when (e is IOException || e is JsonException || e is UnauthorizedAccessException)
                {
                    Debug.LogWarning("[OnlineAssetCache] Manifest unreadable, starting empty: " + e.Message);
                    entries = new List<OnlineAsset>();
                }
            }
        }

        public OnlineAsset Find(string assetUri)
        {
            lock (sync) return entries.Find(e => e.AssetUri == assetUri);
        }

        public byte[] ReadMesh(string assetUri)
        {
            var asset = Find(assetUri) ?? throw new FileNotFoundException("Online model is not in the local cache: " + assetUri);
            string path = MeshPath(asset);
            var info = new FileInfo(path);
            if (!info.Exists) throw new FileNotFoundException("Cached online model file is missing. Add it again while online.", path);
            if (info.Length > MaxMeshBytes) throw new InvalidDataException("Cached online model is too large.");
            byte[] mesh = File.ReadAllBytes(path);
            if (mesh.Length < 12 || Encoding.ASCII.GetString(mesh, 0, 4) != "glTF") throw new InvalidDataException("Cached online model is not a GLB file.");
            return mesh;
        }

        /// <summary>Stores a first download; an existing identity is kept unchanged.</summary>
        public OnlineAsset Save(OnlineAsset asset, byte[] glb)
        {
            lock (sync)
            {
                asset.AssetUri = UriFor(asset.Provider, asset.Id);
                if (!Valid(asset)) throw new InvalidDataException("Online model metadata is incomplete.");
                if (glb == null || glb.Length < 12 || glb.Length > MaxMeshBytes || Encoding.ASCII.GetString(glb, 0, 4) != "glTF")
                    throw new InvalidDataException("Online model is not a usable GLB file.");
                var existing = entries.Find(e => e.AssetUri == asset.AssetUri);
                if (existing != null) return existing;
                Directory.CreateDirectory(Path.GetDirectoryName(MeshPath(asset)));
                WriteAtomic(MeshPath(asset), glb);
                var next = new List<OnlineAsset>(entries) { asset };
                WriteAtomic(Path.Combine(RootPath, "manifest.json"), Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(next, Formatting.Indented)));
                WriteAtomic(Path.Combine(RootPath, "CREDITS.txt"), Encoding.UTF8.GetBytes(CreditsText(next)));
                entries = next;
                return asset;
            }
        }

        /// <summary>One line per cached model, as CC-BY attribution requires.</summary>
        public string CreditsText() { lock (sync) return CreditsText(entries); }

        private static string CreditsText(IEnumerable<OnlineAsset> assets) =>
            "Online models used in this application (via Poly Pizza):\n" +
            string.Join("\n", assets.OrderBy(a => a.Name).Select(a => "- " + a.Credit)) + "\n";

        private string MeshPath(OnlineAsset asset) => Path.Combine(RootPath, asset.Provider, asset.Id, "model.glb");

        private static bool Valid(OnlineAsset asset) =>
            asset != null && asset.Provider != null && Provider.IsMatch(asset.Provider) && asset.Id != null && Id.IsMatch(asset.Id) &&
            asset.AssetUri == UriFor(asset.Provider, asset.Id) && !string.IsNullOrEmpty(asset.Category) &&
            !string.IsNullOrEmpty(asset.Creator) && !string.IsNullOrEmpty(asset.License) && asset.Height > 0f;

        private static void WriteAtomic(string path, byte[] bytes)
        {
            string temp = path + ".tmp";
            File.WriteAllBytes(temp, bytes);
            if (File.Exists(path)) File.Delete(path);
            File.Move(temp, path);
        }
    }
}
