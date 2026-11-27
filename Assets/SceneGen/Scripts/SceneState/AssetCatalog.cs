using System;
using System.Collections.Generic;
using System.Linq;
using SceneGen.Transport;

namespace SceneGen.SceneState
{
    public static class AssetCatalog
    {
        private static IEnumerable<CatalogAssetManifest> Entries()
        {
            foreach (var asset in GeneratedAssetLibrary.Shared.Entries)
                yield return new CatalogAssetManifest
                {
                    AssetUri = asset.AssetUri,
                    Category = asset.Category,
                    Name = asset.Name,
                    Description = asset.Description ?? "",
                    ParentAssetUri = asset.ParentAssetUri,
                    Size = asset.Size
                };
            foreach (var asset in OnlineAssetCache.Shared.Entries)
                yield return new CatalogAssetManifest
                {
                    AssetUri = asset.AssetUri,
                    Category = asset.Category,
                    Name = string.IsNullOrWhiteSpace(asset.Name) ? asset.Category : asset.Name,
                    Description = $"Online model by {asset.Creator}, {asset.License}",
                    Size = asset.Size?.Length == 2 ? (float[])asset.Size.Clone() : null
                };
        }

        /// <summary>
        /// Resolve an explicit URI exactly. For a category, try exact, parent, then child categories.
        /// </summary>
        public static CatalogAssetManifest Resolve(string category, string assetUri = null)
        {
            if (!string.IsNullOrEmpty(assetUri))
            {
                return Entries().FirstOrDefault(entry => entry.AssetUri == assetUri);
            }

            string current = category;
            while (!string.IsNullOrEmpty(current))
            {
                var match = Entries().FirstOrDefault(entry => entry.Category == current);
                if (match != null) return match;
                int dot = current.LastIndexOf('.');
                current = dot > 0 ? current.Substring(0, dot) : null;
            }

            return string.IsNullOrEmpty(category) ? null :
                Entries().FirstOrDefault(entry => entry.Category.StartsWith(category + ".", StringComparison.Ordinal));
        }

        /// <summary>
        /// Every library variant a populate layer may mix, using Resolve's order: the
        /// exact category, then its parents, then its direct subtypes of typical size
        /// (a bare tree mixes tree.pine, tree.leafy and the other tree kinds).
        /// </summary>
        public static List<CatalogAssetManifest> ResolveVariants(string category)
        {
            var variants = Entries().ToList();
            string current = category;
            while (!string.IsNullOrEmpty(current))
            {
                var matches = variants.FindAll(entry => entry.Category == current);
                if (matches.Count > 0) return matches;
                int dot = current.LastIndexOf('.');
                current = dot > 0 ? current.Substring(0, dot) : null;
            }
            if (string.IsNullOrEmpty(category)) return new List<CatalogAssetManifest>();
            string prefix = category + ".";
            var descendants = variants.FindAll(entry => entry.Category.StartsWith(prefix, StringComparison.Ordinal));
            var children = descendants.FindAll(entry => entry.Category.IndexOf('.', prefix.Length) < 0);
            if (children.Count == 0) children = descendants;
            // A layer must not pull backdrops into scenery: rock would otherwise
            // mix 40 m mountains and cliffs among boulders.
            var widths = children.Where(entry => entry.Size != null).Select(entry => entry.Size[0]).OrderBy(width => width).ToArray();
            if (widths.Length == 0) return children;
            float limit = widths[widths.Length / 2] * 3f;
            return children.FindAll(entry => entry.Size == null || entry.Size[0] <= limit);
        }

        public static CatalogManifest BuildManifest()
        {
            var manifest = new CatalogManifest();
            foreach (var entry in Entries())
            {
                manifest.Assets.Add(entry);
                if (entry.Size != null && (!manifest.Sizes.TryGetValue(entry.Category, out var previous) || entry.Size[0] > previous[0]))
                {
                    manifest.Sizes[entry.Category] = entry.Size;
                }
            }
            return manifest;
        }
    }
}
