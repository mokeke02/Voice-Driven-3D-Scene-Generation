using System;
using System.Linq;
using UnityEngine;

namespace SceneGen.Transport
{
    public static class SessionSelection
    {
        private const string PlannerPreference = "SceneGen.PlannerModel";
        private const string CodexModelPreference = "SceneGen.CodexPlannerModel";
        private const string CodexEffortPreference = "SceneGen.CodexPlannerEffort";
        private const string BackendPreference = "SceneGen.PlannerBackend";

        private static string PreferredBackend => PlayerPrefs.GetString(BackendPreference);

        private static ProviderCatalog.PlannerOption ExplicitPlanner => FindPlanner(PreferredBackend);
        private static ProviderCatalog.PlannerOption Planner =>
            ExplicitPlanner ?? FindPlanner(ProviderCatalog.DefaultPlanner?.Provider) ?? ProviderCatalog.Planners.FirstOrDefault();
        private static ProviderCatalog.PlannerDefaults Defaults =>
            ProviderCatalog.DefaultPlanner?.Provider == Planner?.Id ? ProviderCatalog.DefaultPlanner : null;

        public static string Backend => ExplicitPlanner?.Id;
        public static string Model => ExplicitPlanner == null ? null : SelectedModel?.Id;
        public static string Effort => ExplicitPlanner == null ? null : SelectedEffort?.Id;
        public static string ProviderLabel => Planner?.Label ?? "Agent options unavailable";
        public static string ModelLabel => SelectedModel?.Label ?? "Unavailable";
        public static string EffortLabel => SelectedEffort?.Label;
        public static bool HasPlannerOverride => PreferredBackend.Length > 0;
        public static bool HasEfforts => (Planner?.Efforts.Length ?? 0) > 0;
        public static bool CanCycleProvider => ProviderCatalog.Planners.Count > 1;
        public static bool CanCycleModel => (Planner?.Models.Length ?? 0) > 1;
        public static bool CanCycleEffort => (Planner?.Efforts.Length ?? 0) > 1;

        private static ProviderCatalog.Option SelectedModel =>
            Select(Planner?.Models, ExplicitPlanner == null ? null : ModelPreference(Planner?.Id), Defaults?.Model);
        private static ProviderCatalog.Option SelectedEffort =>
            Select(Planner?.Efforts, ExplicitPlanner == null ? null : EffortPreference(Planner?.Id), Defaults?.Effort);

        public static void NextBackend()
        {
            var planners = ProviderCatalog.Planners;
            var currentId = Planner?.Id;
            for (int i = 0; i < planners.Count; i++)
            {
                if (planners[i].Id != currentId) continue;
                PlayerPrefs.SetString(BackendPreference, planners[(i + 1) % planners.Count].Id);
                PlayerPrefs.Save();
                return;
            }
        }

        public static void NextModel() => NextChoice(Planner?.Models, SelectedModel, ModelPreference(Planner?.Id));
        public static void NextEffort() => NextChoice(Planner?.Efforts, SelectedEffort, EffortPreference(Planner?.Id));

        public static void UseAgentDefault()
        {
            PlayerPrefs.SetString(BackendPreference, "");
            PlayerPrefs.Save();
        }

        private static ProviderCatalog.PlannerOption FindPlanner(string id) =>
            ProviderCatalog.Planners.FirstOrDefault(planner => planner.Id == id);

        private static ProviderCatalog.Option Select(ProviderCatalog.Option[] choices, string preference, string defaultId)
        {
            string id = preference == null ? defaultId : PlayerPrefs.GetString(preference, defaultId ?? "");
            return choices?.FirstOrDefault(choice => choice.Id == id) ?? choices?.FirstOrDefault();
        }

        private static void NextChoice(ProviderCatalog.Option[] choices, ProviderCatalog.Option current, string preference)
        {
            if (choices == null || choices.Length < 2) return;
            PlayerPrefs.SetString(BackendPreference, Planner.Id);
            PlayerPrefs.SetString(preference, choices[(Array.IndexOf(choices, current) + 1) % choices.Length].Id);
            PlayerPrefs.Save();
        }

        private static string ModelPreference(string provider) => provider switch
        {
            "openai" => PlannerPreference,
            "codex" => CodexModelPreference,
            _ => BackendPreference + "." + provider + ".Model",
        };

        private static string EffortPreference(string provider) =>
            provider == "codex" ? CodexEffortPreference : BackendPreference + "." + provider + ".Effort";

        public const string ModeStorytelling = "storytelling";
        public static string Mode { get; set; } = ModeStorytelling;
    }
}
