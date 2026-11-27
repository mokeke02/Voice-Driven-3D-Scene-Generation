using System;
using System.Collections.Generic;
using SceneGen.Transport;
using UnityEngine;

namespace SceneGen.Execution
{
    /// <summary>
    /// Placement for populate: turns one area and its item counts into ground
    /// positions, yaw and scale. Pure and seeded, so the same group and scene give
    /// the same layout. Spacing uses circular footprints instead of physics
    /// queries, which keeps a 120-object layer to a few milliseconds.
    /// </summary>
    public static class PopulateLayout
    {
        public static readonly string[] Arrangements = { "scatter", "cluster", "row", "ring", "grid", "street" };
        public static readonly string[] Facings = { "random", "center", "outward", "user", "fixed" };

        private const int Attempts = 40;
        private const float UserClearance = 1.8f;
        private const float DefaultScaleMin = 0.85f;
        private const float DefaultScaleMax = 1.15f;

        public struct Footprint
        {
            public Vector2 Center;
            public float Radius;
            public Footprint(Vector2 center, float radius) { Center = center; Radius = radius; }
        }

        public struct Placement
        {
            public int Item;
            public Vector2 Position;
            public float Yaw;
            public float Scale;
        }

        /// <summary>
        /// itemRadii holds each item's footprint radius at scale 1; a negative radius
        /// skips an item without assets. blocked reports ground that cannot hold an
        /// object, such as water. Objects that find no free spot are left out.
        /// </summary>
        public static List<Placement> Plan(PopulateParams p, IReadOnlyList<float> itemRadii, List<Footprint> occupied,
            Vector2 user, Func<float, float, bool> blocked, int seed, float halfExtent)
        {
            var random = new System.Random(seed);
            string arrangement = p.Arrangement ?? "scatter";
            string facing = p.Facing ?? (arrangement == "ring" || arrangement == "street" ? "center" : arrangement == "row" ? "user" : arrangement == "grid" ? "fixed" : "random");
            var center = new Vector2(p.Center[0], p.Center[2]);
            float yaw = p.RotationY ?? 0f;
            var forward = new Vector2(Mathf.Sin(yaw * Mathf.Deg2Rad), Mathf.Cos(yaw * Mathf.Deg2Rad));
            var right = new Vector2(forward.y, -forward.x);
            float width = p.Size != null ? p.Size[0] : 2f * p.Radius.Value;
            float depth = p.Size != null ? p.Size[1] : 2f * p.Radius.Value;
            float extent = Mathf.Min(width, depth) * 0.5f;

            var queue = new List<int>();
            for (int i = 0; i < p.Items.Count; i++)
                if (itemRadii[i] >= 0f) for (int n = 0; n < p.Items[i].Count; n++) queue.Add(i);
            if (arrangement == "scatter" || arrangement == "cluster")
                queue.Sort((a, b) => itemRadii[b].CompareTo(itemRadii[a]));
            else
                for (int i = queue.Count - 1; i > 0; i--) { int j = random.Next(i + 1); (queue[i], queue[j]) = (queue[j], queue[i]); }

            var placed = new List<Placement>();
            var taken = new List<Footprint>(occupied);
            var clusters = new List<Vector2>();
            if (arrangement == "cluster")
                for (int i = Mathf.Max(1, Mathf.CeilToInt(queue.Count / 7f)); i > 0; i--) clusters.Add(InArea(random, center, right, forward, width, depth, p.Size != null));

            for (int slot = 0; slot < queue.Count; slot++)
            {
                int item = queue[slot];
                var spec = p.Items[item];
                float low = spec.ScaleMin ?? Mathf.Min(DefaultScaleMin, spec.ScaleMax ?? DefaultScaleMin);
                float high = spec.ScaleMax ?? Mathf.Max(DefaultScaleMax, low);
                float scale = Mathf.Lerp(low, high, (float)random.NextDouble());
                float radius = Mathf.Max(0.2f, itemRadii[item] * scale);
                bool found = false;
                Vector2 position = default;
                for (int attempt = 0; attempt < Attempts && !found; attempt++)
                {
                    switch (arrangement)
                    {
                        case "cluster":
                            var cluster = clusters[slot % clusters.Count];
                            float sigma = Mathf.Max(radius * 2f, extent * 0.18f);
                            position = cluster + new Vector2(Gaussian(random), Gaussian(random)) * sigma;
                            break;
                        case "row":
                            float length = Mathf.Max(width, depth);
                            float t = -length * 0.5f + (slot + 0.5f) * length / queue.Count;
                            float slide = attempt == 0 ? 0f : (attempt % 2 == 0 ? 1f : -1f) * (attempt + 1) / 2 * 0.6f;
                            position = center + forward * (t + slide);
                            break;
                        case "street":
                            // Even slots alternate sides; each side spreads its share along the road.
                            int side = slot % 2 == 0 ? 1 : -1;
                            int perSide = Mathf.Max(1, (queue.Count + 1) / 2);
                            float roadLength = p.Size != null ? p.Size[0] : 2f * p.Radius.Value;
                            float roadHalf = p.Size != null ? p.Size[1] * 0.5f : 4f;
                            float along = -roadLength * 0.5f + (slot / 2 + 0.5f) * roadLength / perSide;
                            float shift = attempt == 0 ? 0f : (attempt % 2 == 0 ? 1f : -1f) * (attempt + 1) / 2 * 0.8f;
                            position = center + forward * (along + shift) + right * (side * (roadHalf + radius + (attempt > 2 ? 1f : 0f)));
                            break;
                        case "ring":
                            // A blocked seat slides around the circle and slightly in or out.
                            float wobble = Mathf.Min(1f, attempt / 6f);
                            float angle = (yaw * Mathf.Deg2Rad) + (slot + ((float)random.NextDouble() - 0.5f) * wobble) * Mathf.PI * 2f / queue.Count;
                            float ringRadius = extent * (1f + ((float)random.NextDouble() - 0.5f) * 0.25f * wobble);
                            position = center + new Vector2(Mathf.Sin(angle), Mathf.Cos(angle)) * ringRadius;
                            break;
                        case "grid":
                            int columns = Mathf.Max(1, Mathf.RoundToInt(Mathf.Sqrt(queue.Count * width / Mathf.Max(0.1f, depth))));
                            int rows = Mathf.CeilToInt(queue.Count / (float)columns);
                            float gx = ((slot % columns) + 0.5f) / columns - 0.5f, gz = ((slot / columns) + 0.5f) / rows - 0.5f;
                            position = center + right * (gx * width) + forward * (gz * depth);
                            if (attempt > 0) position += new Vector2(Gaussian(random), Gaussian(random)) * 0.3f * attempt;
                            break;
                        default:
                            position = InArea(random, center, right, forward, width, depth, p.Size != null);
                            break;
                    }
                    found = IsFree(position, radius, taken, user, blocked, halfExtent, p.Spacing);
                    if (found && arrangement == "cluster" && !InsideArea(position, center, right, forward, width * 1.15f, depth * 1.15f, p.Size != null))
                        found = false;
                    // Rows and grids keep their structure: only small slides are worth trying.
                    if (!found && (arrangement == "row" || arrangement == "grid" || arrangement == "street") && attempt >= 6) break;
                }
                if (!found) continue;
                taken.Add(new Footprint(position, radius));
                // On a street, "center" means the nearest point of the road line.
                var focus = arrangement == "street" ? center + forward * Vector2.Dot(position - center, forward) : center;
                placed.Add(new Placement { Item = item, Position = position, Scale = scale, Yaw = Yaw(facing, position, focus, user, yaw, random) });
            }
            return placed;
        }

        /// <summary>Stable across runs and platforms, unlike string.GetHashCode.</summary>
        public static int StableHash(string text)
        {
            unchecked
            {
                uint hash = 2166136261;
                foreach (char c in text) hash = (hash ^ c) * 16777619;
                return (int)(hash & 0x7fffffff);
            }
        }

        private static bool IsFree(Vector2 position, float radius, List<Footprint> taken, Vector2 user,
            Func<float, float, bool> blocked, float halfExtent, float? spacing)
        {
            if (Mathf.Abs(position.x) > halfExtent || Mathf.Abs(position.y) > halfExtent) return false;
            // Full footprint: a wide canopy must not hang over the user's head.
            if (Vector2.Distance(position, user) < UserClearance + radius) return false;
            if (blocked != null && blocked(position.x, position.y)) return false;
            foreach (var other in taken)
            {
                // Canopies may touch: without a requested gap, centers keep 75% of
                // the summed radii so biome layers can remain dense.
                float needed = spacing.HasValue ? radius + other.Radius + spacing.Value : (radius + other.Radius) * 0.75f;
                if ((position - other.Center).sqrMagnitude < needed * needed) return false;
            }
            return true;
        }

        private static Vector2 InArea(System.Random random, Vector2 center, Vector2 right, Vector2 forward, float width, float depth, bool rectangle)
        {
            if (rectangle)
                return center + right * (((float)random.NextDouble() - 0.5f) * width) + forward * (((float)random.NextDouble() - 0.5f) * depth);
            float angle = (float)random.NextDouble() * Mathf.PI * 2f;
            float distance = width * 0.5f * Mathf.Sqrt((float)random.NextDouble());
            return center + new Vector2(Mathf.Sin(angle), Mathf.Cos(angle)) * distance;
        }

        private static bool InsideArea(Vector2 position, Vector2 center, Vector2 right, Vector2 forward, float width, float depth, bool rectangle)
        {
            var offset = position - center;
            if (!rectangle) return offset.magnitude <= width * 0.5f;
            return Mathf.Abs(Vector2.Dot(offset, right)) <= width * 0.5f && Mathf.Abs(Vector2.Dot(offset, forward)) <= depth * 0.5f;
        }

        private static float Yaw(string facing, Vector2 position, Vector2 center, Vector2 user, float fixedYaw, System.Random random)
        {
            switch (facing)
            {
                case "center": return Heading(center - position, fixedYaw);
                case "outward": return Heading(position - center, fixedYaw);
                case "user": return Heading(user - position, fixedYaw);
                case "fixed": return fixedYaw;
                default: return (float)random.NextDouble() * 360f;
            }
        }

        private static float Heading(Vector2 direction, float fallback) =>
            direction.sqrMagnitude < 0.0001f ? fallback : Mathf.Atan2(direction.x, direction.y) * Mathf.Rad2Deg;

        private static float Gaussian(System.Random random)
        {
            double u = 1.0 - random.NextDouble(), v = random.NextDouble();
            return (float)(Math.Sqrt(-2.0 * Math.Log(u)) * Math.Cos(2.0 * Math.PI * v));
        }
    }
}
