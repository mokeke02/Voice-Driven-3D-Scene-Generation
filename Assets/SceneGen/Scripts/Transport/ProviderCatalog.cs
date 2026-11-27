using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;

namespace SceneGen.Transport
{
    public static class ProviderCatalog
    {
        private static CatalogResponse _options;
        private static string _responseJson;

        public static int Revision { get; private set; }
        public static IReadOnlyList<ImageSourceOption> ImageSources =>
            _options?.ImageSources ?? Array.Empty<ImageSourceOption>();
        internal static IReadOnlyList<PlannerOption> Planners => _options?.Planners ?? Array.Empty<PlannerOption>();
        internal static PlannerDefaults DefaultPlanner => _options?.PlannerDefault;

        internal static void Update(string json)
        {
            if (json == _responseJson) return;
            var options = json == null ? null : JsonConvert.DeserializeObject<CatalogResponse>(json);
            if (options != null && !options.IsValid)
                throw new JsonSerializationException("Invalid provider options.");
            _options = options;
            _responseJson = json;
            Revision++;
        }

        private sealed class CatalogResponse
        {
            [JsonProperty("planners")] public PlannerOption[] Planners { get; set; }
            [JsonProperty("planner_default")] public PlannerDefaults PlannerDefault { get; set; }
            [JsonProperty("image_sources")] public IReadOnlyList<ImageSourceOption> ImageSources { get; set; }

            public bool IsValid => Planners?.Length > 0 && ValidChoices(Planners) &&
                Planners.All(option => option.Models?.Length > 0 && ValidChoices(option.Models) &&
                    ValidChoices(option.Efforts)) && ValidChoices(ImageSources);
        }

        private static bool ValidChoices(IEnumerable<Option> choices) => choices != null &&
            choices.All(option => option != null && !string.IsNullOrWhiteSpace(option.Id) &&
                !string.IsNullOrWhiteSpace(option.Label)) &&
            choices.Select(option => option.Id).Distinct(StringComparer.Ordinal).Count() == choices.Count();

        public class Option
        {
            [JsonProperty("id")] public string Id { get; internal set; }
            [JsonProperty("label")] public string Label { get; internal set; }

        }

        public sealed class ImageSourceOption : Option
        {
            [JsonProperty("supports_reference_edit")] public bool SupportsReferenceEdit { get; private set; }
        }

        internal sealed class PlannerOption : Option
        {
            [JsonProperty("models")] public Option[] Models { get; set; }
            [JsonProperty("efforts")] public Option[] Efforts { get; set; } = Array.Empty<Option>();
        }

        internal sealed class PlannerDefaults
        {
            [JsonProperty("provider")] public string Provider { get; set; }
            [JsonProperty("model")] public string Model { get; set; }
            [JsonProperty("effort")] public string Effort { get; set; }
        }
    }
}
