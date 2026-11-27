using System.Collections.Generic;

namespace SceneGen.SceneState
{
    /// <summary>Id-to-object lookup for every active AgentVisible in the scene.</summary>
    public static class SceneObjectRegistry
    {
        private static readonly Dictionary<string, AgentVisible> Objects = new Dictionary<string, AgentVisible>();
        private static readonly Dictionary<string, int> IdCounters = new Dictionary<string, int>();

        public static IEnumerable<AgentVisible> All => Objects.Values;
        public static int Count => Objects.Count;

        public static bool Contains(string id) => Objects.ContainsKey(id);

        public static bool TryGet(string id, out AgentVisible obj) => Objects.TryGetValue(id, out obj);

        public static void Register(AgentVisible obj)
        {
            Objects[obj.Id] = obj;
        }

        public static void Unregister(AgentVisible obj)
        {
            if (Objects.TryGetValue(obj.Id, out var current) && current == obj)
            {
                Objects.Remove(obj.Id);
            }
        }

        /// <summary>
        /// Produces an unused id like "pine_1" from the last taxonomy segment of a category.
        /// </summary>
        public static string AllocateId(string category)
        {
            int dot = category.LastIndexOf('.');
            string stem = dot >= 0 ? category.Substring(dot + 1) : category;
            IdCounters.TryGetValue(stem, out int counter);
            string id;
            do
            {
                counter++;
                id = $"{stem}_{counter}";
            } while (Objects.ContainsKey(id));
            IdCounters[stem] = counter;
            return id;
        }
    }
}
