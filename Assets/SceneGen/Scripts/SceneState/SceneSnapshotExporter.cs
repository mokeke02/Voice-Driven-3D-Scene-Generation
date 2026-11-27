using SceneGen.Transport;
using UnityEngine;

namespace SceneGen.SceneState
{
    /// <summary>
    /// Walks all AgentVisible components and produces the compact scene snapshot
    /// defined in the research repository's resources/app-docs/protocol.md. Unity is the single source of truth: this is
    /// always generated from live components, never cached.
    /// </summary>
    public class SceneSnapshotExporter : MonoBehaviour
    {
        [Tooltip("Left empty, a random 4-hex id is generated on Awake.")]
        [SerializeField] private string sceneId = "";
        [Tooltip("Head transform, e.g. CenterEyeAnchor. Exported so the agent can resolve \"to my left\".")]
        [SerializeField] private Transform headTransform;

        public string SelectedObjectId { get; set; }
        public System.Func<GenerationState> GenerationStateProvider { get; set; }
        public System.Func<ServiceState> ServiceStateProvider { get; set; }

        private void Awake()
        {
            if (string.IsNullOrEmpty(sceneId))
            {
                sceneId = Random.Range(0, 0x10000).ToString("x4");
            }
        }

        public SceneGraph BuildSnapshot()
        {
            var graph = new SceneGraph
            {
                SceneId = sceneId,
                SelectedObjectId = SelectedObjectId,
                Generation = GenerationStateProvider?.Invoke(),
                Services = ServiceStateProvider?.Invoke(),
                Skybox = new SkyboxState { Prompt = EnvironmentState.SkyboxPrompt },
                Lighting = new LightingState
                {
                    TimeOfDay = EnvironmentState.TimeOfDay,
                    Intensity = EnvironmentState.LightingIntensity
                },
                Environment = EnvironmentState.Landscape
            };

            if (headTransform != null)
            {
                // Flattened to the horizontal plane: looking up or down should not
                // tilt where "in front of me" places an object.
                Vector3 forward = headTransform.forward;
                forward.y = 0f;
                forward = forward.sqrMagnitude > 0.0001f ? forward.normalized : Vector3.forward;
                Vector3 right = Vector3.Cross(Vector3.up, forward);

                graph.User = new UserPose
                {
                    Position = ProtocolVector.FromVector3(headTransform.position),
                    Forward = ProtocolVector.FromVector3(forward),
                    Right = ProtocolVector.FromVector3(right),
                    Yaw = Quaternion.LookRotation(forward).eulerAngles.y
                };
            }

            foreach (var visible in SceneObjectRegistry.All)
            {
                if (visible.Behavior != null)
                {
                    var agentEntry = new SceneAgent { Behavior = visible.Behavior };
                    FillObject(agentEntry, visible);
                    graph.Agents.Add(agentEntry);
                }
                else
                {
                    var objectEntry = new SceneObject();
                    FillObject(objectEntry, visible);
                    graph.Objects.Add(objectEntry);
                }
            }
            return graph;
        }

        private static void FillObject(SceneObject entry, AgentVisible visible)
        {
            var t = visible.transform;
            entry.Id = visible.Id;
            entry.Category = visible.Category;
            entry.AssetUri = visible.AssetUri;
            entry.GenerationModel = visible.GenerationModel;
            entry.GenerationKey = visible.GenerationKey;
            entry.SourceAssetUri = visible.SourceAssetUri;
            entry.GroupId = visible.GroupId;
            entry.Position = ProtocolVector.FromVector3(t.position);
            entry.RotationY = t.eulerAngles.y;
            entry.Scale = t.localScale.x;
            foreach (var property in visible.EditableProperties)
            {
                entry.Properties[property.key] = property.value ?? "";
            }
        }
    }
}
