using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneGen.SceneState
{
    public sealed class GeneratedLibraryAsset
    {
        [JsonProperty("asset_uri")] public string AssetUri { get; private set; }
        [JsonProperty("name")] public string Name { get; private set; }
        [JsonProperty("category")] public string Category { get; private set; }
        [JsonProperty("description")] public string Description { get; private set; }
        [JsonProperty("generation_model")] public string GenerationModel { get; private set; }
        [JsonProperty("generation_key")] public string GenerationKey { get; private set; }
        [JsonProperty("parent_asset_uri")] public string ParentAssetUri { get; private set; }
        private float[] size;
        [JsonProperty("size")] public float[] Size { get => size == null ? null : (float[])size.Clone(); private set => size = value; }
        private Dictionary<string, string> properties = new Dictionary<string, string>();
        [JsonProperty("properties", ObjectCreationHandling = ObjectCreationHandling.Replace)] public Dictionary<string, string> Properties
        {
            get => new Dictionary<string, string>(properties);
            private set => properties = value;
        }
        [JsonProperty("mesh_sha256")] internal string MeshSha256 { get; private set; }
        [JsonProperty("image_sha256")] internal string ImageSha256 { get; private set; }
        [JsonProperty("removed", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public bool Removed { get; private set; }

        internal GeneratedLibraryAsset WithRemoval(bool removed)
        {
            var copy = (GeneratedLibraryAsset)MemberwiseClone();
            copy.Removed = removed;
            return copy;
        }

        internal static GeneratedLibraryAsset Create(string name, string category, string description,
            string model, string key, string parent, float[] dimensions, byte[] mesh, byte[] image, Dictionary<string, string> properties) =>
            new GeneratedLibraryAsset
            {
                AssetUri = "lib://generated/" + model + "/" + key,
                Name = name, Category = category, Description = description ?? "",
                GenerationModel = model, GenerationKey = key, ParentAssetUri = parent,
                Size = dimensions == null ? null : (float[])dimensions.Clone(),
                Properties = properties == null ? new Dictionary<string, string>() : new Dictionary<string, string>(properties),
                MeshSha256 = GeneratedAssetLibrary.Hash(mesh),
                ImageSha256 = image == null ? null : GeneratedAssetLibrary.Hash(image)
            };
    }

    /// <summary>Immutable, self-contained generated meshes. Cache and world files are never moved.</summary>
    public sealed class GeneratedAssetLibrary
    {
        private const int MaxAssets = 512;
        private const int MaxManifestBytes = 4 * 1024 * 1024;
        private const int MaxMeshBytes = 256 * 1024 * 1024;
        private const int MaxImageBytes = 64 * 1024 * 1024;
        private static readonly Regex ModelToken = new Regex("^[a-z][a-z0-9_]{0,63}\\z");
        private static readonly Regex KeyToken = new Regex("^[a-f0-9]{32}\\z");
        private static readonly Regex HashToken = new Regex("^[a-f0-9]{64}\\z");
        private static readonly Regex CategoryToken = new Regex("^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)*\\z");
        private static GeneratedAssetLibrary shared;
        public static GeneratedAssetLibrary Shared
        {
            get => shared ?? (shared = new GeneratedAssetLibrary(
                Path.Combine(Application.persistentDataPath, "generated-library")));
            set => shared = value;
        }
        public string RootPath { get; }
        public string LoadError { get; private set; }
        private readonly object sync = new object();
        private List<GeneratedLibraryAsset> entries = new List<GeneratedLibraryAsset>();
        public IReadOnlyList<GeneratedLibraryAsset> Entries => entries.Where(asset => !asset.Removed).ToList();

        public GeneratedAssetLibrary(string rootPath)
        {
            if (string.IsNullOrWhiteSpace(rootPath)) throw new ArgumentException("Library root is required.");
            RootPath = Path.GetFullPath(rootPath);
            Reload();
        }

        public void Reload()
        {
            lock (sync)
            {
                string path = Path.Combine(RootPath, "manifest.json");
                try
                {
                    using (var file = File.OpenRead(path)) entries = ParseManifest(ReadBounded(file, file.Length, MaxManifestBytes));
                    LoadError = null;
                }
                catch (Exception e) when (e is FileNotFoundException || e is DirectoryNotFoundException)
                {
                    entries = new List<GeneratedLibraryAsset>();
                    LoadError = null;
                }
                catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException || e is JsonException || e is OverflowException)
                {
                    entries = new List<GeneratedLibraryAsset>();
                    LoadError = "Generated library manifest could not load. Restore manifest.json from a matching backup and reopen the app. " + e.Message;
                }
            }
        }

        private void EnsureLoaded()
        {
            if (LoadError != null) throw new InvalidDataException(LoadError);
        }

        // Exact lookups include assets retained for saved worlds.
        public GeneratedLibraryAsset Find(string assetUri)
        {
            lock (sync) return entries.Find(asset => asset.AssetUri == assetUri);
        }

        public string Delete(string assetUri, bool keepForWorlds)
        {
            lock (sync)
            {
                Reload();
                var asset = RequireAsset(assetUri);
                if (asset.Removed) throw new InvalidOperationException("This variant was already removed from the library.");
                if (keepForWorlds)
                {
                    WriteManifest(entries.Select(entry => entry == asset ? asset.WithRemoval(true) : entry).ToList());
                    return null;
                }

                var next = entries.Where(entry => entry != asset).ToList();
                string directory = AssetDirectory(asset);
                string staged = Path.Combine(RootPath, ".deleted-" + Guid.NewGuid().ToString("N"));
                bool hasFiles = Directory.Exists(directory);
                if (hasFiles) Directory.Move(directory, staged);
                try { WriteManifest(next); }
                catch
                {
                    if (hasFiles) Directory.Move(staged, directory);
                    throw;
                }
                if (!hasFiles) return null;

                try
                {
                    if ((File.GetAttributes(staged) & FileAttributes.ReparsePoint) == 0)
                    {
                        File.Delete(Path.Combine(staged, "mesh.glb"));
                        File.Delete(Path.Combine(staged, "source.png"));
                    }
                    Directory.Delete(staged);
                    return null;
                }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                {
                    return "Some files could not be removed from " + staged + ". " + error.Message;
                }
            }
        }

        public GeneratedLibraryAsset Save(string name, string category, string description, string model,
            string key, byte[] glb, byte[] sourcePng, string parentAssetUri, float[] size, Dictionary<string, string> properties = null)
        {
            lock (sync)
            {
                EnsureLoaded();
                if (glb == null) throw new InvalidDataException("A generated library asset requires GLB bytes.");
                var mesh = (byte[])glb.Clone();
                var image = sourcePng == null ? null : (byte[])sourcePng.Clone();
                var asset = GeneratedLibraryAsset.Create(name, category, description, model, key, parentAssetUri, size, mesh, image, properties);
                ValidateMetadata(asset);
                ValidatePayload(asset, mesh, image);
                return Commit(asset, mesh, image);
            }
        }

        public byte[] ReadMesh(string assetUri)
        {
            lock (sync)
            {
                var asset = RequireAsset(assetUri);
                byte[] mesh = ReadFile(Path.Combine(AssetDirectory(asset), "mesh.glb"), MaxMeshBytes);
                ValidateMesh(asset, mesh);
                return mesh;
            }
        }

        public byte[] ReadImage(string assetUri)
        {
            lock (sync)
            {
                var asset = RequireAsset(assetUri);
                if (asset.ImageSha256 == null) return null;
                byte[] image = ReadFile(Path.Combine(AssetDirectory(asset), "source.png"), MaxImageBytes);
                ValidateImage(asset, image);
                return image;
            }
        }

        private GeneratedLibraryAsset Commit(GeneratedLibraryAsset asset, byte[] mesh, byte[] image)
        {
            // Account for external changes to the manifest since the library opened.
            Reload();
            EnsureLoaded();
            var previous = Find(asset.AssetUri);
            if (previous != null)
            {
                if (!JToken.DeepEquals(JObject.FromObject(previous.WithRemoval(false)), JObject.FromObject(asset)))
                    throw new InvalidDataException("Immutable library identity conflicts: " + asset.AssetUri);
                ReadMesh(asset.AssetUri);
                ReadImage(asset.AssetUri);
                if (previous.Removed)
                {
                    WriteManifest(entries.Select(entry => entry == previous ? asset : entry).ToList());
                    return asset;
                }
                return previous;
            }

            string target = AssetDirectory(asset);
            if (Directory.Exists(target))
                throw new InvalidDataException("Unregistered asset directory already exists: " + asset.AssetUri);
            var next = entries.Append(asset).ToList();
            CheckEntryLimit(next);
            byte[] manifest = ManifestBytes(next);
            string staging = Path.Combine(RootPath, ".save-" + Guid.NewGuid().ToString("N"));
            bool moved = false;
            try
            {
                string payload = Path.Combine(staging, "payload");
                Directory.CreateDirectory(payload);
                File.WriteAllBytes(Path.Combine(payload, "mesh.glb"), mesh);
                if (image != null) File.WriteAllBytes(Path.Combine(payload, "source.png"), image);
                string stagedManifest = Path.Combine(staging, "manifest.json");
                File.WriteAllBytes(stagedManifest, manifest);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                Directory.Move(payload, target);
                moved = true;
                ReplaceFile(stagedManifest, Path.Combine(RootPath, "manifest.json"));
                entries = next;
                return asset;
            }
            catch (Exception failure)
            {
                if (moved)
                {
                    try { Directory.Delete(target, true); }
                    catch (Exception rollback) when (rollback is IOException || rollback is UnauthorizedAccessException)
                    {
                        throw new AggregateException("Library save failed and the new files could not be removed: " + target, failure, rollback);
                    }
                }
                throw;
            }
            finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
        }

        private GeneratedLibraryAsset RequireAsset(string uri)
        {
            EnsureLoaded();
            return Find(uri) ?? throw new FileNotFoundException("Generated library asset is not registered: " + uri);
        }
        private static string RelativeDirectory(GeneratedLibraryAsset asset) => "assets/" + asset.GenerationModel + "/" + asset.GenerationKey;
        private string AssetDirectory(GeneratedLibraryAsset asset) => Path.Combine(RootPath, RelativeDirectory(asset));

        private void WriteManifest(List<GeneratedLibraryAsset> next)
        {
            CheckEntryLimit(next);
            string temp = Path.Combine(RootPath, ".manifest-" + Guid.NewGuid().ToString("N"));
            try
            {
                File.WriteAllBytes(temp, ManifestBytes(next));
                ReplaceFile(temp, Path.Combine(RootPath, "manifest.json"));
                entries = next;
            }
            finally { File.Delete(temp); }
        }

        private static void CheckEntryLimit(List<GeneratedLibraryAsset> assets)
        {
            if (assets.Count(asset => !asset.Removed) > MaxAssets)
                throw new InvalidDataException("Library exceeds the 512 asset limit.");
        }

        private static byte[] ManifestBytes(List<GeneratedLibraryAsset> assets)
        {
            var manifest = new JObject { ["version"] = 1, ["assets"] = JArray.FromObject(assets) };
            byte[] bytes = Encoding.UTF8.GetBytes(manifest.ToString(Formatting.Indented));
            if (bytes.Length > MaxManifestBytes) throw new InvalidDataException("Library manifest exceeds 4 MiB.");
            return bytes;
        }

        private static List<GeneratedLibraryAsset> ParseManifest(byte[] bytes)
        {
            JObject json = ParseJson(Encoding.UTF8.GetString(bytes));
            if (json.Count != 2 || json["version"]?.Type != JTokenType.Integer || (int)json["version"] != 1 || !(json["assets"] is JArray assets))
                throw new InvalidDataException("Expected generated library manifest version 1 and assets array.");
            var result = new List<GeneratedLibraryAsset>();
            var identities = new HashSet<string>(StringComparer.Ordinal);
            string[] strings = { "asset_uri", "name", "category", "description", "generation_model", "generation_key", "mesh_sha256" };
            var fields = new HashSet<string>(strings.Concat(new[] { "size", "parent_asset_uri", "image_sha256", "properties", "removed" }));
            foreach (var token in assets)
            {
                if (!(token is JObject item) || item.Properties().Any(p => !fields.Contains(p.Name)) || strings.Any(f => item[f]?.Type != JTokenType.String) ||
                    !(item["size"] is JArray dimensions) || dimensions.Count != 2 || dimensions.Any(d => d.Type != JTokenType.Integer && d.Type != JTokenType.Float) ||
                    (item["removed"] != null && item["removed"].Type != JTokenType.Boolean) ||
                    new[] { "parent_asset_uri", "image_sha256" }.Any(f => item[f] != null && item[f].Type != JTokenType.Null && item[f].Type != JTokenType.String))
                    throw new InvalidDataException("Invalid library asset metadata schema.");
                if (item["properties"] != null && (!(item["properties"] is JObject props) || props.Properties().Any(p => p.Value.Type != JTokenType.String)))
                    throw new InvalidDataException("Library properties must be a string dictionary.");
                var asset = item.ToObject<GeneratedLibraryAsset>();
                ValidateMetadata(asset);
                if (!identities.Add(asset.AssetUri)) throw new InvalidDataException("Duplicate library asset identity: " + asset.AssetUri);
                result.Add(asset);
            }
            CheckEntryLimit(result);
            return result;
        }

        private static JObject ParseJson(string text)
        {
            try
            {
                using (var reader = new JsonTextReader(new StringReader(text)) { MaxDepth = 64, DateParseHandling = DateParseHandling.None })
                {
                    var json = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                    if (reader.Read()) throw new InvalidDataException("JSON has trailing content.");
                    return json;
                }
            }
            catch (JsonException e) { throw new InvalidDataException("Invalid library JSON: " + e.Message, e); }
        }

        private static void ValidateMetadata(GeneratedLibraryAsset asset)
        {
            if (asset.GenerationModel == null || !ModelToken.IsMatch(asset.GenerationModel) || asset.GenerationKey == null || !KeyToken.IsMatch(asset.GenerationKey))
                throw new InvalidDataException("Library identity requires a lowercase model token and a 32-character lowercase hex generation key.");
            if (asset.AssetUri != "lib://generated/" + asset.GenerationModel + "/" + asset.GenerationKey)
                throw new InvalidDataException("Library URI does not match generation identity.");
            if (string.IsNullOrWhiteSpace(asset.Name) || asset.Name.Length > 200 || asset.Name.Any(char.IsControl) ||
                asset.Category == null || asset.Category.Length > 200 || !CategoryToken.IsMatch(asset.Category) || asset.Description == null || asset.Description.Length > 8000)
                throw new InvalidDataException("Library requires a name, category and bounded description.");
            if (asset.ParentAssetUri != null && (!asset.ParentAssetUri.StartsWith("lib://", StringComparison.Ordinal) || asset.ParentAssetUri.Length > 300 || asset.ParentAssetUri.Any(char.IsWhiteSpace) || asset.ParentAssetUri.Any(char.IsControl) || asset.ParentAssetUri == asset.AssetUri))
                throw new InvalidDataException("Invalid parent library asset URI.");
            float[] dimensions = asset.Size;
            if (dimensions == null || dimensions.Length != 2 || dimensions.Any(d => float.IsNaN(d) || float.IsInfinity(d) || d <= 0))
                throw new InvalidDataException("Library size must contain positive finite width and height in meters.");
            var properties = asset.Properties;
            if (properties.Count > 64 || properties.Any(p => string.IsNullOrWhiteSpace(p.Key) || p.Key.Length > 100 || p.Value == null || p.Value.Length > 1000))
                throw new InvalidDataException("Library editable properties exceed their metadata limits.");
            if (asset.MeshSha256 == null || !HashToken.IsMatch(asset.MeshSha256) || (asset.ImageSha256 != null && !HashToken.IsMatch(asset.ImageSha256)))
                throw new InvalidDataException("Invalid library SHA256 metadata.");
        }

        private static void ValidatePayload(GeneratedLibraryAsset asset, byte[] mesh, byte[] image)
        {
            ValidateMesh(asset, mesh);
            ValidateImage(asset, image);
        }

        private static void ValidateMesh(GeneratedLibraryAsset asset, byte[] mesh)
        {
            if (mesh.Length > MaxMeshBytes || Hash(mesh) != asset.MeshSha256) throw new InvalidDataException("GLB hash or size mismatch: " + asset.AssetUri);
            ValidateGlb(mesh);
        }

        private static void ValidateImage(GeneratedLibraryAsset asset, byte[] image)
        {
            if ((image == null) != (asset.ImageSha256 == null)) throw new InvalidDataException("Missing library source image: " + asset.AssetUri);
            if (image != null)
            {
                byte[] signature = { 137, 80, 78, 71, 13, 10, 26, 10 };
                if (image.Length > MaxImageBytes || image.Length < signature.Length || !signature.SequenceEqual(image.Take(8)) || Hash(image) != asset.ImageSha256)
                    throw new InvalidDataException("PNG signature, hash or size mismatch: " + asset.AssetUri);
            }
        }

        private static void ValidateGlb(byte[] bytes)
        {
            if (bytes.Length < 20 || UInt32(bytes, 0) != 0x46546c67 || UInt32(bytes, 4) != 2 || UInt32(bytes, 8) != bytes.Length)
                throw new InvalidDataException("Library mesh must be a complete GLB version 2 file.");
            int offset = 12, chunks = 0, binLength = 0;
            JObject gltf = null;
            while (offset < bytes.Length)
            {
                if (bytes.Length - offset < 8) throw new InvalidDataException("Truncated GLB chunk header.");
                uint length = UInt32(bytes, offset), type = UInt32(bytes, offset + 4);
                if (length % 4 != 0 || length > bytes.Length - offset - 8) throw new InvalidDataException("Invalid GLB chunk length.");
                if (chunks == 0 && type == 0x4e4f534a) gltf = ParseJson(Encoding.UTF8.GetString(bytes, offset + 8, (int)length));
                else if (chunks == 1 && type == 0x004e4942) binLength = (int)length;
                else throw new InvalidDataException("Expected GLB JSON and optional binary chunks.");
                offset += 8 + (int)length;
                chunks++;
            }
            if (gltf?["asset"]?["version"]?.ToString() != "2.0") throw new InvalidDataException("Missing glTF 2.0 asset metadata.");
            foreach (var property in gltf.Descendants().OfType<JProperty>().Where(p => p.Name == "uri"))
                if (property.Value.Type != JTokenType.String || !property.Value.ToString().StartsWith("data:", StringComparison.Ordinal))
                    throw new InvalidDataException("Library GLB cannot refer to external resources.");
            foreach (string field in new[] { "buffers", "images" })
            {
                if (gltf[field] != null && !(gltf[field] is JArray)) throw new InvalidDataException("Invalid glTF resource array.");
                foreach (var resource in gltf[field] as JArray ?? new JArray())
                {
                    if (!(resource is JObject)) throw new InvalidDataException("Invalid glTF resource.");
                    var uri = resource["uri"];
                    if (field == "buffers")
                    {
                        var length = resource["byteLength"];
                        if (length?.Type != JTokenType.Integer || (long)length < 0 || (uri == null && (long)length > binLength))
                            throw new InvalidDataException("GLB buffer length does not fit its binary chunk.");
                    }
                }
            }
        }

        private static uint UInt32(byte[] bytes, int offset) => (uint)(bytes[offset] | bytes[offset + 1] << 8 | bytes[offset + 2] << 16 | bytes[offset + 3] << 24);
        internal static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return string.Concat(sha.ComputeHash(bytes).Select(b => b.ToString("x2")));
        }
        private static byte[] ReadFile(string path, int limit)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("Generated library file is missing. Restore it from a matching library backup: " + path, path);
            using (var file = File.OpenRead(path)) return ReadBounded(file, file.Length, limit);
        }
        private static byte[] ReadBounded(Stream stream, long length, int limit)
        {
            if (length < 0 || length > limit) throw new InvalidDataException("Library file exceeds its size limit.");
            byte[] bytes = new byte[(int)length];
            int offset = 0;
            while (offset < bytes.Length)
            {
                int read = stream.Read(bytes, offset, bytes.Length - offset);
                if (read == 0) throw new InvalidDataException("Truncated library file.");
                offset += read;
            }
            if (stream.ReadByte() != -1) throw new InvalidDataException("Library file exceeds its declared length.");
            return bytes;
        }
        private static void ReplaceFile(string source, string target)
        {
            if (File.Exists(target)) File.Replace(source, target, null);
            else File.Move(source, target);
        }
    }
}
