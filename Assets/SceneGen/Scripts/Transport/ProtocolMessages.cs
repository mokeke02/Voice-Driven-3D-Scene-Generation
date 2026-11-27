using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneGen.Transport
{
    // GPU /models/select and /health loading fields are HTTP-only; see the research repository's resources/app-docs/protocol.md.
    /// <summary>Optional WebSocket query keys, defined in the research repository's resources/app-docs/protocol.md.</summary>
    public static class SessionParameters
    {
        public const string Backend = "backend";
        public const string Mode = "mode";
        public const string Model = "model";
        public const string Effort = "effort";
    }

    /// <summary>A Live delegation. Description text is scoped to an explicit capture request.</summary>
    public class VoiceTaskMessage
    {
        [JsonProperty("type")] public string Type = "voice_task";
        [JsonProperty("delegation_id")] public string DelegationId;
        [JsonProperty("text")] public string Text;
        [JsonProperty("latest_user_text", NullValueHandling = NullValueHandling.Ignore)] public string LatestUserText;
    }

    public class GenerationState
    {
        [JsonProperty("object_id")] public string ObjectId;
        [JsonProperty("prompt")] public string Prompt;
        [JsonProperty("stage")] public string Stage;
        [JsonProperty("finished")] public bool Finished;
        [JsonProperty("cancelled")] public bool Cancelled;
        [JsonProperty("object_present")] public bool ObjectPresent;
    }

    public class VoiceStoppedMessage
    {
        [JsonProperty("type")] public string Type = "voice_stopped";
        [JsonProperty("reason")] public string Reason;
        [JsonProperty("message")] public string Message;
    }

    public class ServiceState
    {
        [JsonProperty("location")] public string Location;
        [JsonProperty("selected_model")] public string SelectedModel;
        [JsonProperty("gpu_status")] public string GpuStatus;
        [JsonProperty("image_status")] public string ImageStatus;
        [JsonProperty("checked_at")] public string CheckedAt;
        [JsonProperty("process_status")] public string ProcessStatus;
    }

    public class VoiceGenerationMessage
    {
        [JsonProperty("type")] public string Type = "voice_generation";
        [JsonProperty("generation")] public GenerationState Generation;
        [JsonProperty("services", NullValueHandling = NullValueHandling.Ignore)] public ServiceState Services;
    }

    /// <summary>
    /// C# side of the research repository's resources/app-docs/protocol.md. Field names must stay in sync with that file
    /// and with agent/scene_agent/protocol.py.
    /// </summary>
    public static class MessageTypes
    {
        public const string SceneSnapshot = "scene_snapshot";
        public const string UserUtterance = "user_utterance";
        public const string OperationBatch = "operation_batch";
        public const string ExecutionResult = "execution_result";
        public const string StatusUpdate = "status_update";
    }

    public static class OperationNames
    {
        public const string Add = "add";
        public const string Remove = "remove";
        public const string Move = "move";
        public const string Rotate = "rotate";
        public const string Scale = "scale";
        public const string Replace = "replace";
        public const string CancelGeneration = "cancel_generation";
        public const string SetProperty = "set_property";
        public const string SetSkybox = "set_skybox";
        public const string SetLighting = "set_lighting";
        public const string SetEnvironment = "set_environment";
        public const string Populate = "populate";
        public const string Teleport = "teleport";
    }

    public static class AgentStates
    {
        public const string Processing = "processing";
        public const string Executing = "executing";
        public const string Done = "done";
        public const string Error = "error";
    }

    // ---- Scene graph ----

    public class SceneGraph
    {
        [JsonProperty("scene_id")] public string SceneId;
        [JsonProperty("skybox")] public SkyboxState Skybox = new SkyboxState();
        [JsonProperty("lighting")] public LightingState Lighting = new LightingState();
        // Optional: older saves and clients omit it and keep the scene's original ground.
        [JsonProperty("environment", NullValueHandling = NullValueHandling.Ignore)] public EnvironmentSettings Environment;
        [JsonProperty("objects")] public List<SceneObject> Objects = new List<SceneObject>();
        [JsonProperty("agents")] public List<SceneAgent> Agents = new List<SceneAgent>();
        [JsonProperty("user")] public UserPose User;
        [JsonProperty("selected_object_id", NullValueHandling = NullValueHandling.Ignore)] public string SelectedObjectId;
        [JsonProperty("generation", NullValueHandling = NullValueHandling.Ignore)] public GenerationState Generation;
        [JsonProperty("services", NullValueHandling = NullValueHandling.Ignore)] public ServiceState Services;
    }

    /// <summary>
    /// Head pose, so the agent can resolve direction words like "to my left"
    /// against where the user actually faces. See the research repository's resources/app-docs/protocol.md.
    /// </summary>
    public class UserPose
    {
        [JsonProperty("position")] public float[] Position;
        [JsonProperty("forward")] public float[] Forward;
        [JsonProperty("right")] public float[] Right;
        [JsonProperty("yaw")] public float Yaw;
    }

    public class SkyboxState
    {
        [JsonProperty("prompt")] public string Prompt;
    }

    public class LightingState
    {
        [JsonProperty("time_of_day")] public string TimeOfDay = "day";
        [JsonProperty("intensity")] public float Intensity = 1.0f;
    }

    /// <summary>Ground and landscape. water_yaw and seed make the terrain reproducible.</summary>
    public class EnvironmentSettings
    {
        [JsonProperty("ground")] public string Ground = "grass";
        [JsonProperty("terrain")] public string Terrain = "flat";
        [JsonProperty("water")] public string Water = "none";
        [JsonProperty("fog")] public string Fog = "none";
        // v1.7: clear, cloudy, overcast, rain, snow or storm; drives the procedural sky.
        [JsonProperty("weather")] public string Weather = "clear";
        [JsonProperty("water_yaw")] public float WaterYaw;
        [JsonProperty("seed")] public int Seed;
    }

    public class SceneObject
    {
        [JsonProperty("id")] public string Id;
        [JsonProperty("category")] public string Category;
        [JsonProperty("asset_uri")] public string AssetUri;
        [JsonProperty("source_asset_uri", NullValueHandling = NullValueHandling.Ignore)] public string SourceAssetUri;
        // Other image sources use image_ or gpu_ followed by a stable hash. Unprefixed image IDs use SANA.
        [JsonProperty("generation_model", NullValueHandling = NullValueHandling.Ignore)] public string GenerationModel;
        [JsonProperty("generation_key", NullValueHandling = NullValueHandling.Ignore)] public string GenerationKey;
        [JsonProperty("group_id", NullValueHandling = NullValueHandling.Ignore)] public string GroupId;
        [JsonProperty("position")] public float[] Position = new float[3];
        [JsonProperty("rotation_y")] public float RotationY;
        [JsonProperty("scale")] public float Scale = 1.0f;
        [JsonProperty("properties")] public Dictionary<string, string> Properties = new Dictionary<string, string>();
    }

    public class SceneAgent : SceneObject
    {
        [JsonProperty("behavior")] public string Behavior;
    }

    // ---- Catalog manifest (protocol v1.1) ----

    /// <summary>Local asset inventory sent to the planner with a scene snapshot.</summary>
    public class CatalogManifest
    {
        /// <summary>Width and height of the widest asset in each category, in meters.</summary>
        [JsonProperty("sizes")] public Dictionary<string, float[]> Sizes = new Dictionary<string, float[]>();
        [JsonProperty("assets")] public List<CatalogAssetManifest> Assets = new List<CatalogAssetManifest>();
    }

    public class CatalogAssetManifest
    {
        [JsonProperty("asset_uri")] public string AssetUri;
        [JsonProperty("category")] public string Category;
        [JsonProperty("name")] public string Name = "";
        [JsonProperty("description")] public string Description = "";
        [JsonProperty("size", NullValueHandling = NullValueHandling.Ignore)] public float[] Size;
        [JsonProperty("parent_asset_uri", NullValueHandling = NullValueHandling.Ignore)] public string ParentAssetUri;
    }

    // ---- Messages ----

    public class SceneSnapshotMessage
    {
        [JsonProperty("type")] public string Type = MessageTypes.SceneSnapshot;
        [JsonProperty("scene")] public SceneGraph Scene;
        [JsonProperty("catalog", NullValueHandling = NullValueHandling.Ignore)]
        public CatalogManifest Catalog;
    }

    public class UserUtteranceMessage
    {
        [JsonProperty("type")] public string Type = MessageTypes.UserUtterance;
        [JsonProperty("utterance_id")] public string UtteranceId;
        [JsonProperty("text")] public string Text;
        // catalog preserves old clients; auto supports spoken generation decisions.
        [JsonProperty("module")] public string Module = "catalog";
        [JsonProperty("generation_offer_id", NullValueHandling = NullValueHandling.Ignore)] public string GenerationOfferId;
    }

    public class GenerationOffer
    {
        [JsonProperty("id")] public string Id;
        [JsonProperty("description")] public string Description;
    }

    public class OperationBatchMessage
    {
        [JsonProperty("type")] public string Type = MessageTypes.OperationBatch;
        [JsonProperty("batch_id")] public string BatchId;
        [JsonProperty("utterance_id")] public string UtteranceId;
        [JsonProperty("operations")] public List<Operation> Operations = new List<Operation>();
    }

    public class Operation
    {
        [JsonProperty("op_id")] public string OpId;
        [JsonProperty("op")] public string Op;
        [JsonProperty("params")] public JObject Params;
    }

    public class ExecutionResultMessage
    {
        [JsonProperty("type")] public string Type = MessageTypes.ExecutionResult;
        [JsonProperty("batch_id")] public string BatchId;
        [JsonProperty("results")] public List<OperationResult> Results = new List<OperationResult>();
        [JsonProperty("scene")] public SceneGraph Scene;
    }

    public class OperationResult
    {
        [JsonProperty("op_id")] public string OpId;
        [JsonProperty("status")] public string Status;
        [JsonProperty("error")] public string Error;
        // Optional note on a successful operation, e.g. a populate that placed fewer objects.
        [JsonProperty("message", NullValueHandling = NullValueHandling.Ignore)] public string Message;

        public static OperationResult Ok(string opId, string message = null) =>
            new OperationResult { OpId = opId, Status = "ok", Error = null, Message = message };

        public static OperationResult Fail(string opId, string error) =>
            new OperationResult { OpId = opId, Status = "error", Error = error };
    }

    public class StatusUpdateMessage
    {
        [JsonProperty("utterance_id", NullValueHandling = NullValueHandling.Ignore)] public string UtteranceId;
        [JsonProperty("generation_offer", NullValueHandling = NullValueHandling.Ignore)] public GenerationOffer GenerationOffer;
        [JsonProperty("type")] public string Type = MessageTypes.StatusUpdate;
        [JsonProperty("state")] public string State;
        [JsonProperty("message")] public string Message;
    }

    // ---- Operation params ----

    public class AddParams
    {
        [JsonProperty("id")] public string Id;
        [JsonProperty("category")] public string Category;
        [JsonProperty("asset_uri")] public string AssetUri;
        [JsonProperty("position")] public float[] Position;
        // "point" instead of position: Unity places the object where the user holds a steady aim (v1.8).
        [JsonProperty("destination", NullValueHandling = NullValueHandling.Ignore)] public string Destination;
        [JsonProperty("rotation_y")] public float RotationY = 0f;
        [JsonProperty("scale")] public float Scale = 1.0f;
        [JsonProperty("behavior")] public string Behavior;
        // Target height in metres for an online://polypizza download (v1.6).
        [JsonProperty("height")] public float? Height;
    }

    public class CancelGenerationParams
    {
        [JsonProperty("id")] public string Id;
    }

    public class RemoveParams
    {
        [JsonProperty("id")] public string Id;
        [JsonProperty("group_id")] public string GroupId;
        [JsonProperty("category")] public string Category;
    }

    public class MoveParams
    {
        [JsonProperty("id")] public string Id;
        [JsonProperty("position")] public float[] Position;
        [JsonProperty("destination", NullValueHandling = NullValueHandling.Ignore)] public string Destination;
    }

    /// <summary>Moves the user to a spoken position or to where they hold a steady aim (v1.8).</summary>
    public class TeleportParams
    {
        [JsonProperty("position")] public float[] Position;
        [JsonProperty("destination", NullValueHandling = NullValueHandling.Ignore)] public string Destination;
    }

    public class RotateParams
    {
        [JsonProperty("id")] public string Id;
        [JsonProperty("rotation_y")] public float RotationY;
    }

    public class ScaleParams
    {
        [JsonProperty("id")] public string Id;
        [JsonProperty("scale")] public float Scale;
    }

    public class ReplaceParams
    {
        [JsonProperty("id")] public string Id;
        [JsonProperty("category")] public string Category;
        [JsonProperty("asset_uri")] public string AssetUri;
        [JsonProperty("height")] public float? Height;
    }

    public class SetPropertyParams
    {
        [JsonProperty("id")] public string Id;
        [JsonProperty("key")] public string Key;
        [JsonProperty("value")] public string Value;
    }

    public class SetSkyboxParams
    {
        [JsonProperty("prompt")] public string Prompt;
        [JsonProperty("url")] public string Url;
    }

    public class SetEnvironmentParams
    {
        [JsonProperty("ground")] public string Ground;
        [JsonProperty("terrain")] public string Terrain;
        [JsonProperty("water")] public string Water;
        [JsonProperty("fog")] public string Fog;
        [JsonProperty("weather")] public string Weather;
    }

    public class PopulateItem
    {
        [JsonProperty("category")] public string Category;
        [JsonProperty("count")] public int Count;
        [JsonProperty("asset_uri")] public string AssetUri;
        [JsonProperty("height")] public float? Height;
        [JsonProperty("scale_min")] public float? ScaleMin;
        [JsonProperty("scale_max")] public float? ScaleMax;
    }

    public class PopulateParams
    {
        [JsonProperty("group_id")] public string GroupId;
        [JsonProperty("items")] public List<PopulateItem> Items;
        [JsonProperty("center")] public float[] Center;
        [JsonProperty("radius")] public float? Radius;
        [JsonProperty("size")] public float[] Size;
        [JsonProperty("rotation_y")] public float? RotationY;
        [JsonProperty("arrangement")] public string Arrangement;
        [JsonProperty("facing")] public string Facing;
        [JsonProperty("spacing")] public float? Spacing;
    }

    public class SetLightingParams
    {
        [JsonProperty("time_of_day")] public string TimeOfDay;
        [JsonProperty("intensity")] public float? Intensity;
    }

    public static class ProtocolVector
    {
        public static Vector3 ToVector3(float[] xyz) =>
            xyz != null && xyz.Length == 3 ? new Vector3(xyz[0], xyz[1], xyz[2]) : Vector3.zero;

        public static float[] FromVector3(Vector3 v) => new[] { v.x, v.y, v.z };
    }
}
