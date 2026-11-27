using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using SceneGen.Transport;

namespace SceneGen.Execution
{
    internal sealed class ImageSource
    {
        public string Prefix { get; }
        public string Id { get; }
        public string Label { get; }
        public bool UsesAgent { get; }
        public bool SupportsReferenceEdit { get; }
        public string HealthPath => "/images/health?image_model=" + Uri.EscapeDataString(Id);

        private ImageSource(string prefix, string id, string label, bool usesAgent, bool supportsReferenceEdit)
        {
            Prefix = prefix;
            Id = id;
            Label = label;
            UsesAgent = usesAgent;
            SupportsReferenceEdit = supportsReferenceEdit;
        }

        private static ImageSource Hosted(string prefix, string id, string label, bool supportsReferenceEdit) =>
            new ImageSource(prefix, id, label, usesAgent: true, supportsReferenceEdit: supportsReferenceEdit);

        private static ImageSource Local(string prefix, string id, string label) =>
            new ImageSource(prefix, id, label, usesAgent: false, supportsReferenceEdit: false);

        private const string Sunburst = "gpt-image-2.5-sunburst";
        private static readonly Regex HostedPrefix = new Regex(@"^image_[0-9a-f]{32}_\z");
        private static readonly Regex GpuPrefix = new Regex(@"^gpu_[0-9a-f]{32}_\z");
        private static readonly Dictionary<string, string> SavedHostedPrefixes = new Dictionary<string, string>
        {
            [Sunburst] = "gpt_",
            ["gpt-image-2.5-flare"] = "flare_",
            ["codex"] = "codex_",
        };
        // Saved generation IDs predate hashed GPU prefixes. The GPU health response lists the choices.
        private static readonly Dictionary<string, string> SavedGpuPrefixes = new Dictionary<string, string>
        {
            ["sana"] = "",
            ["z-image-turbo"] = "zimage_",
        };

        public static readonly ImageSource DirectText = Local("", null, "No image (direct text)");

        private static ImageSource[] _gpuImages = Array.Empty<ImageSource>();
        private static int _gpuRevision;
        private static Tuple<int, List<ImageSource>> _choices;

        public static int Revision => ProviderCatalog.Revision + _gpuRevision;

        /// <summary>Reads the GPU's image choices from its health response. Null clears them.</summary>
        public static void DiscoverGpu(JObject health)
        {
            var images = GpuChoices(health).ToArray();
            if (images.Select(image => (image.Id, image.Label)).SequenceEqual(_gpuImages.Select(image => (image.Id, image.Label)))) return;
            _gpuImages = images;
            _gpuRevision++;
        }

        public static bool GpuOffers(JObject health, string id) =>
            id != null && GpuIds(health).Contains(id);

        public ImageSource ResolveOnGpu(JObject health) => GpuChoices(health).FirstOrDefault(image => image.Prefix == Prefix);

        private static IEnumerable<string> GpuIds(JObject health) =>
            health == null ? Array.Empty<string>() :
            health["image_models"]?.Values<string>() ?? new[] { "sana" };

        private static IEnumerable<ImageSource> GpuChoices(JObject health)
        {
            var labels = health?["image_labels"] as JObject;
            foreach (string id in GpuIds(health).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct())
            {
                string label = labels?.Value<string>(id);
                string prefix = SavedGpuPrefixes.TryGetValue(id, out var saved) ? saved : HashPrefix("gpu_", id);
                yield return Local(prefix, id, "Local " + (string.IsNullOrWhiteSpace(label) ? id : label));
            }
        }

        private static List<ImageSource> Choices()
        {
            int revision = Revision;
            var cached = _choices;
            if (cached?.Item1 == revision) return cached.Item2;

            var choices = new List<ImageSource>();
            foreach (var option in ProviderCatalog.ImageSources)
            {
                string prefix = SavedHostedPrefixes.TryGetValue(option.Id, out var saved) ? saved : HashPrefix("image_", option.Id);
                choices.Add(Hosted(prefix, option.Id, option.Label, option.SupportsReferenceEdit));
            }
            choices.AddRange(_gpuImages);
            _choices = Tuple.Create(revision, choices);
            return choices;
        }

        public static ImageSource Resolve(string prefix)
        {
            var source = Choices().Find(candidate => candidate.Prefix == prefix);
            if (source != null) return source;
            // Keep the cache address readable while a source is undiscovered or removed.
            foreach (var saved in SavedGpuPrefixes)
                if (saved.Value == prefix) return Local(prefix, saved.Key, "Local " + saved.Key);
            if (GpuPrefix.IsMatch(prefix)) return Local(prefix, null, "Unavailable image source");
            return SavedHostedPrefixes.ContainsValue(prefix) || HostedPrefix.IsMatch(prefix)
                ? Hosted(prefix, null, "Unavailable image source", false) : null;
        }

        public ImageSource Next()
        {
            var choices = Choices();
            if (choices.Count == 0) return this;
            int index = choices.FindIndex(source => source.Prefix == Prefix);
            return choices[(index + 1) % choices.Count];
        }

        private static string HashPrefix(string kind, string id)
        {
            // Source IDs can contain punctuation and exceed the saved ID's length limit.
            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(id));
            return kind + BitConverter.ToString(hash, 0, 16).Replace("-", "").ToLowerInvariant() + "_";
        }
    }

    internal readonly struct GenerationOptions
    {
        private static readonly string[] MeshVariants =
        {
            "trellis1_image", "trellis2_image", "trellis2_image_1024", "trellis2_image_1536"
        };

        public const string DefaultId = "trellis1_image";

        public ImageSource Image { get; }
        public string MeshVariant { get; }
        public bool UsesText => MeshVariant == "trellis1_text";
        public int? Resolution => MeshVariant switch
        {
            "trellis2_image" => 512,
            "trellis2_image_1024" => 1024,
            "trellis2_image_1536" => 1536,
            _ => null
        };
        public string MeshModel => Resolution.HasValue ? "trellis2_image" : MeshVariant;
        public string MeshLabel => Resolution.HasValue ? "TRELLIS 2" : "TRELLIS 1";
        public string DownloadKey => Resolution is int resolution ? $"trellis2_image_{resolution}" : MeshModel;
        public string Id => Image.Prefix + MeshVariant;

        private GenerationOptions(ImageSource image, string meshVariant)
        {
            Image = image;
            MeshVariant = meshVariant;
        }

        public static bool TryRead(string id, out GenerationOptions options)
        {
            if (id == "trellis1_text")
            {
                options = new GenerationOptions(ImageSource.DirectText, id);
                return true;
            }
            if (id != null)
            {
                foreach (string variant in MeshVariants)
                {
                    if (!id.EndsWith(variant, StringComparison.Ordinal)) continue;
                    string prefix = id.Substring(0, id.Length - variant.Length);
                    var image = ImageSource.Resolve(prefix);
                    if (image != null)
                    {
                        options = new GenerationOptions(image, variant);
                        return true;
                    }
                    break;
                }
            }
            options = default;
            return false;
        }

        /// <summary>Re-reads this ID against the current image choices, e.g. after GPU discovery.</summary>
        public GenerationOptions Refreshed() => !UsesText && TryRead(Id, out var current) ? current : this;
        public GenerationOptions WithImage(ImageSource image) => new GenerationOptions(image, MeshVariant);
        public GenerationOptions WithMesh(string variant) => new GenerationOptions(Image, variant);

        public JObject MeshRequest()
        {
            var request = new JObject { ["model"] = MeshModel };
            if (Resolution is int resolution) request["resolution"] = resolution;
            return request;
        }
    }
}
