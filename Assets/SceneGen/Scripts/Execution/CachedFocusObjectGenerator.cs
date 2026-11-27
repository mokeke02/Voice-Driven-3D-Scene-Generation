using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SceneGen.Transport;
using UnityEngine;

namespace SceneGen.Execution
{
    /// <summary>
    /// Resolves generated assets from disk or creates a source image and mesh through
    /// the selected services. Saved model IDs and immutable cache keys remain stable
    /// when the user changes the image provider or mesh model.
    /// </summary>
    public class CachedFocusObjectGenerator : MonoBehaviour, IFocusObjectGenerator
    {
        [Tooltip("Cache folder holding <sha1>.glb plus its <sha1>.txt sidecar. A relative path resolves against the repository root.")]
        [SerializeField] private string cacheDirectory = "agent/generated";

        [Tooltip("Optional base URL for the GPU service, e.g. http://lab-box:8766.")]
        [SerializeField] private string generatorUrl = "";

        [Tooltip("How long one generation may take before reporting a timeout and removing its placeholder.")]
        [SerializeField] private float generationTimeoutSeconds = 300f;

        private static readonly HttpClient Http = new HttpClient { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        public string CachePath { get => cacheDirectory; set => cacheDirectory = value; }
        public const string LocalServiceUrl = "http://127.0.0.1:8766";
        // Saved selections of the removed Colab relay fall back to the configured default.
        private const string RemovedRelayUrl = "http://127.0.0.1:8767";
        public string DefaultServiceUrl
        {
            get
            {
                string configured = Environment.GetEnvironmentVariable("SCENEGEN_GENERATOR_URL")?.Trim().TrimEnd('/');
                if (configured != null && configured != RemovedRelayUrl) return configured;
                string sceneUrl = generatorUrl?.Trim().TrimEnd('/');
                if (!string.IsNullOrEmpty(sceneUrl) && sceneUrl != RemovedRelayUrl) return sceneUrl;
                return Application.platform is RuntimePlatform.OSXEditor or RuntimePlatform.OSXPlayer ? "" : LocalServiceUrl;
            }
        }
        public string ServiceUrl
        {
            get
            {
                string url = PlayerPrefs.GetString("SceneGen.GeneratorUrl", DefaultServiceUrl).TrimEnd('/');
                return url == RemovedRelayUrl ? DefaultServiceUrl : url;
            }
        }
        public string ServiceLocation => ServiceUrl == LocalServiceUrl ? "Local GPU" :
            ServiceUrl.Length == 0 ? "Saved objects only" : "Custom GPU";
        public string ModelSelection => "Image: " + ImageSourceLabel + " | 3D: " + MeshModelLabel +
            (SelectedMeshResolution is int resolution ? $" ({resolution})" : "");
        private bool _checkingService;
        public string ServiceStatus { get; private set; } = "Service not checked";
        public string ImageServiceStatus { get; private set; } = "Image provider not checked";
        public string ServiceCheckedAt { get; private set; }
        public string MeshLoadStatus { get; private set; }
        public bool IsLoadingMesh { get; private set; }
        public bool MeshLoadFailed { get; private set; }
        private JObject _downloadHealth;
        private string _downloadHealthUrl;
        private string _downloadActionError;
        public bool IsDownloadingMesh { get; private set; }
        private JObject DownloadHealth => _downloadHealthUrl == ServiceUrl ? _downloadHealth : null;
        public bool? SelectedMeshDownloaded => DownloadHealth?["model_downloads"]?.Value<bool?>(Selection.DownloadKey);
        public bool CanDownloadMesh => SelectedMeshDownloaded == false && !IsDownloadingMesh &&
            string.IsNullOrEmpty(DownloadHealth?.Value<string>("download_key"));
        public string MeshDownloadStatus
        {
            get
            {
                if (IsDownloadingMesh || DownloadHealth?.Value<string>("download_key") == Selection.DownloadKey)
                    return "Downloading model files...";
                if (_downloadActionError != null) return _downloadActionError;
                var error = DownloadHealth?["model_download_error"];
                if (error is JObject failure && failure.Value<string>("key") == Selection.DownloadKey)
                    return failure.Value<string>("message");
                return SelectedMeshDownloaded switch
                {
                    true => "Downloaded",
                    false => "Download required",
                    _ => DownloadHealth == null ? "Connect to a GPU to check model files" :
                        DownloadHealth["model_downloads"] is JObject ? "Model unavailable on this GPU" : "Update GPU service to check model files"
                };
            }
        }
        public const string DefaultModel = GenerationOptions.DefaultId;
        public static string MeshModelFor(string generationId) =>
            GenerationOptions.TryRead(generationId, out var options) && !options.UsesText ? options.MeshModel : DefaultModel;

        private GenerationOptions Selection
        {
            get
            {
                string id = PlayerPrefs.GetString("SceneGen.GenerationModel", DefaultModel);
                if (!GenerationOptions.TryRead(id, out var options) || options.UsesText)
                    GenerationOptions.TryRead(DefaultModel, out options);
                return options;
            }
        }

        public string SelectedModel => Selection.Id;
        public string ImageSourceLabel => Selection.Image.Label;
        public string MeshModelLabel => Selection.MeshLabel;
        public int? SelectedMeshResolution => Selection.Resolution;
        public bool CanEditSourceImage => Selection.Image.SupportsReferenceEdit;

        public void NextImageSource()
        {
            var selection = Selection;
            SetModel(selection.WithImage(selection.Image.Next()));
        }

        public void NextMeshModel()
        {
            var selection = Selection;
            SetModel(selection.WithMesh(selection.Resolution.HasValue ? "trellis1_image" : "trellis2_image"));
        }

        public void NextMeshResolution()
        {
            var selection = Selection;
            string next = selection.Resolution switch
            {
                512 => "trellis2_image_1024",
                1024 => "trellis2_image_1536",
                1536 => "trellis2_image",
                _ => null
            };
            if (next != null) SetModel(selection.WithMesh(next));
        }

        public string LastError { get; private set; }
        public GenerationProgress ActiveGeneration { get; private set; }

        private static bool SupportsMeshResolution(JObject health, int resolution) =>
            resolution == 512 || health["mesh_resolutions"]?.ToObject<List<int>>()?.Contains(resolution) == true;

        private static bool SupportsImage(JObject health, ImageSource image) =>
            health["models"]?.ToObject<List<string>>()?.Contains(image.Id) == true;

        /// <summary>Changes when the agent or GPU service reports different image choices.</summary>
        public static int ImageChoicesRevision => ImageSource.Revision;

        private string ImageServiceUrl => GetComponent<AgentConnection>()?.HttpBaseUrl;
        private string CacheRoot => !Application.isEditor ? Path.Combine(Application.persistentDataPath, "generated") :
            Path.IsPathRooted(cacheDirectory) ? cacheDirectory : Path.Combine(Directory.GetParent(Application.dataPath).FullName, cacheDirectory);
        private string CacheDirectory(string model) => model == DefaultModel ? CacheRoot : Path.Combine(CacheRoot, model);
        // Keys are local asset identities, never paths supplied by the planner.
        private static string AssetKey(string prompt, string key) => string.IsNullOrEmpty(key) ? Key(Normalize(prompt)) : Guid.ParseExact(key, "N").ToString("N");
        public Task<byte[]> SourceImage(string prompt, string model, string key)
        {
            if (!GenerationOptions.TryRead(model, out _)) return Task.FromResult<byte[]>(null);
            string directory = CacheDirectory(model);
            string path = Path.Combine(directory, AssetKey(prompt, key) + ".png");
            return Task.Run(() => File.Exists(path) ? File.ReadAllBytes(path) : null);
        }

        /// <summary>Reads the exact immutable cache entry without calling any service.</summary>
        public byte[] CachedMesh(string prompt, string model, string key = null)
        {
            if (!GenerationOptions.TryRead(model, out _))
                throw new InvalidOperationException("Saved object uses an unsupported model: " + model);
            string path = Path.Combine(CacheDirectory(model), AssetKey(prompt, key) + ".glb");
            try
            {
                if (!File.Exists(path)) throw new FileNotFoundException("Saved mesh is missing. Restore its generated cache before opening this world.", path);
                byte[] bytes = File.ReadAllBytes(path);
                if (bytes.Length < 12 || Encoding.ASCII.GetString(bytes, 0, 4) != "glTF")
                    throw new InvalidDataException("Saved mesh is corrupt. Restore its generated cache before opening this world.");
                return bytes;
            }
            catch (IOException error) { throw new IOException("Could not read saved mesh: " + error.Message, error); }
            catch (UnauthorizedAccessException error) { throw new IOException("Saved mesh cache is not readable. Check its file permissions.", error); }
        }

        public void SetModel(string model)
        {
            if (!GenerationOptions.TryRead(model, out var options))
                throw new ArgumentException("Unknown generation model.", nameof(model));
            SetModel(options);
        }

        private void SetModel(GenerationOptions options)
        {
            if (options.DownloadKey != Selection.DownloadKey) ClearMeshLoadStatus();
            PlayerPrefs.SetString("SceneGen.GenerationModel", options.Id);
            PlayerPrefs.Save();
            _downloadActionError = null;
            ServiceCheckedAt = null;
            ImageServiceStatus = options.Image.Label + ": not checked";
        }

        private void ClearMeshLoadStatus()
        {
            MeshLoadStatus = null;
            MeshLoadFailed = false;
        }

        public async Task LoadSelectedMesh()
        {
            if (IsLoadingMesh) return;
            var selection = Selection;
            string url = ServiceUrl, model = selection.MeshModel, label = selection.MeshLabel;
            int? resolution = selection.Resolution;
            IsLoadingMesh = true;
            MeshLoadFailed = false;
            MeshLoadStatus = "Loading " + label + "...";
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            var lifetime = destroyCancellationToken;
            try
            {
                if (url.Length == 0) throw new InvalidOperationException("Choose a GPU in Services, then tap Load.");
                using (var timeout = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(lifetime))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(5));
                    using (var body = new StringContent(selection.MeshRequest().ToString(), Encoding.UTF8, "application/json"))
                    using (var reply = await Http.PostAsync(url + "/models/select", body, timeout.Token))
                    {
                        if (reply.StatusCode == System.Net.HttpStatusCode.NotFound)
                            throw new InvalidOperationException("Update the GPU service, then tap Retry.");
                        if (!reply.IsSuccessStatusCode) throw await ServiceError(reply);
                    }
                }
                while (url == ServiceUrl && model == Selection.MeshModel)
                {
                    using (var timeout = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(lifetime))
                    {
                        timeout.CancelAfter(TimeSpan.FromSeconds(5));
                        using (var reply = await Http.GetAsync(url + "/health", timeout.Token))
                        {
                            if (!reply.IsSuccessStatusCode) throw await ServiceError(reply);
                            var health = JObject.Parse(await reply.Content.ReadAsStringAsync());
                            if (url != ServiceUrl || model != Selection.MeshModel) return;
                            if (health.Value<string>("model_load_error") is string error && error.Length > 0)
                                throw new InvalidOperationException(error);
                            if (health.Value<string>("loaded_model") == model && string.IsNullOrEmpty(health.Value<string>("loading_model")) &&
                                (resolution == null || health["model_downloads"] == null || health.Value<int?>("loaded_resolution") == resolution))
                            { MeshLoadStatus = label + " ready"; return; }
                            MeshLoadStatus = label + ": " + (health.Value<string>("stage") ?? "Loading") +
                                " | " + (int)elapsed.Elapsed.TotalSeconds + " s elapsed";
                        }
                    }
                    if (elapsed.Elapsed.TotalMinutes >= 15)
                        throw new InvalidOperationException("Still loading. Check Services and the GPU log, then tap Retry.");
                    await Task.Delay(1000, lifetime);
                }
                MeshLoadStatus = null;
            }
            catch (Exception error)
            {
                if (!lifetime.IsCancellationRequested && url == ServiceUrl && model == Selection.MeshModel)
                {
                    MeshLoadFailed = true;
                    MeshLoadStatus = error is InvalidOperationException ? error.Message : "Cannot reach the GPU. Start it in Services, then tap Retry.";
                }
            }
            finally { IsLoadingMesh = false; }
        }

        public void SetServiceUrl(string url)
        {
            url = (url ?? "").Trim().TrimEnd('/');
            if (url.Length > 0 && (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != "http" && uri.Scheme != "https")))
            {
                ServiceStatus = "Use an http or https service URL.";
                throw new ArgumentException(ServiceStatus);
            }
            if (url != ServiceUrl) { ClearMeshLoadStatus(); _downloadActionError = null; ImageSource.DiscoverGpu(null); }
            PlayerPrefs.SetString("SceneGen.GeneratorUrl", url);
            PlayerPrefs.Save();
            ServiceStatus = url.Length == 0 ? "Cache only" : "Service not checked";
            ServiceCheckedAt = null;
            ImageServiceStatus = url.Length == 0 ? "Images: saved previews only" : ImageSourceLabel + ": not checked";
        }

        public async Task DownloadSelectedMesh()
        {
            if (!CanDownloadMesh) return;
            string url = ServiceUrl;
            var selection = Selection;
            var lifetime = destroyCancellationToken;
            IsDownloadingMesh = true;
            _downloadActionError = null;
            try
            {
                using (var timeout = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(lifetime))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(5));
                    using (var body = new StringContent(selection.MeshRequest().ToString(), Encoding.UTF8, "application/json"))
                    using (var response = await Http.PostAsync(url + "/models/download", body, timeout.Token))
                        if (!response.IsSuccessStatusCode) throw await ServiceError(response);
                }
                while (url == ServiceUrl)
                {
                    using (var timeout = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(lifetime))
                    {
                        timeout.CancelAfter(TimeSpan.FromSeconds(5));
                        using (var response = await Http.GetAsync(url + "/health", timeout.Token))
                        {
                            if (!response.IsSuccessStatusCode) throw await ServiceError(response);
                            var health = JObject.Parse(await response.Content.ReadAsStringAsync());
                            if (url != ServiceUrl) return;
                            _downloadHealth = health;
                            _downloadHealthUrl = url;
                            if (string.IsNullOrEmpty(health.Value<string>("download_key"))) return;
                        }
                    }
                    await Task.Delay(1500, lifetime);
                }
            }
            catch (Exception error)
            {
                if (!lifetime.IsCancellationRequested && url == ServiceUrl && selection.DownloadKey == Selection.DownloadKey)
                    _downloadActionError = error is InvalidOperationException ? error.Message : "Cannot check download. Reopen AI models.";
            }
            finally { IsDownloadingMesh = false; }
        }

        public async void CheckService()
        {
            if (_checkingService) return;
            string url = ServiceUrl;
            var options = Selection;
            bool IsCurrentSelection() => url == ServiceUrl && options.Id == SelectedModel;
            var image = options.Image;
            string imageUrl = ImageServiceUrl;
            if (url.Length == 0) { ServiceStatus = "Cache only. New objects need the live service."; ImageServiceStatus = "Images: saved previews only"; return; }
            _checkingService = true;
            if (ServiceCheckedAt == null)
            {
                ServiceStatus = "Checking " + ServiceLocation + "...";
                ImageServiceStatus = image.Label + ": checking...";
            }
            Task<string> agentImageCheck = image.UsesAgent ? CheckAgentImageService(imageUrl, image) : null;
            try
            {
                using (var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(5)))
                using (var response = await Http.GetAsync(url + "/health", timeout.Token))
                {
                    string body = await response.Content.ReadAsStringAsync();
                    var health = Newtonsoft.Json.Linq.JObject.Parse(body);
                    if (url == ServiceUrl)
                    {
                        _downloadHealth = response.IsSuccessStatusCode ? health : null;
                        _downloadHealthUrl = url;
                        ImageSource.DiscoverGpu(_downloadHealth);
                    }
                    if (!image.UsesAgent) image = options.Refreshed().Image;
                    bool ready = response.IsSuccessStatusCode && health.Value<bool>("ready");
                    var supported = health["models"] as Newtonsoft.Json.Linq.JArray;
                    bool available = supported == null ? options.Id == DefaultModel : supported.ToObject<List<string>>().Contains(options.MeshModel);
                    bool resolutionAvailable = options.Resolution is not int resolution || SupportsMeshResolution(health, resolution);
                    if (image.UsesAgent) available &= health.Value<bool>("image_input");
                    string loaded = health.Value<string>("loaded_model") ?? "not reported";
                    string stage = health.Value<string>("stage") ?? "Idle";
                    if (health.Value<string>("startup_state") == "loading")
                        stage += " (" + Mathf.FloorToInt((health.Value<float?>("stage_seconds") ?? 0f) / 60f) + " min elapsed)";
                    string loadedLabel = loaded == "trellis1_image" ? "TRELLIS 1 (image)" : loaded == "trellis1_text" ? "TRELLIS 1 (text)" : loaded == "trellis2_image" ? "TRELLIS 2" : loaded;
                    if (IsCurrentSelection() && !image.UsesAgent)
                        ImageServiceStatus = options.UsesText ? "Image: skipped, TRELLIS uses the description directly" :
                            !ready ? image.Label + ": GPU service not ready" : !health.Value<bool>("image_preview") ? image.Label + ": image endpoint unavailable" :
                            !ImageSource.GpuOffers(health, image.Id) ? image.Label + ": not offered by this GPU service" :
                            image.Label + ": GPU service available; loads when needed";
                    if (IsCurrentSelection()) ServiceStatus =
                        (!ready ? (health.Value<string>("error") ?? ("Not ready: " + stage + ". Wait for startup, then retry.")) :
                            !available ? "Selected model unavailable. Start a service that supports " + MeshModelLabel + "." :
                            !resolutionAvailable ? "Selected resolution unavailable. Update the GPU service or select 512 in AI models." :
                            health.Value<bool>("busy") ? "Busy: " + stage : "Ready") +
                        " | Loaded: " + loadedLabel + (ready && available && loaded != options.MeshModel ? "\nSelected model loads on the next request." : "");
                    if (IsCurrentSelection() && !IsLoadingMesh && MeshLoadFailed && ready && available &&
                        loaded == options.MeshModel && string.IsNullOrEmpty(health.Value<string>("loading_model")) &&
                        string.IsNullOrEmpty(health.Value<string>("model_load_error")) &&
                        (options.Resolution == null || health["model_downloads"] == null ||
                            health.Value<int?>("loaded_resolution") == options.Resolution))
                    {
                        MeshLoadFailed = false;
                        MeshLoadStatus = MeshModelLabel + " ready";
                    }
                }
            }
            catch (Exception)
            {
                if (url == ServiceUrl) { _downloadHealth = null; ImageSource.DiscoverGpu(null); }
                if (IsCurrentSelection()) ServiceStatus = "No response from " + ServiceLocation + ". Check Services for process state and startup details.";
                if (IsCurrentSelection() && !image.UsesAgent)
                    ImageServiceStatus = options.UsesText ? "Image: skipped, TRELLIS uses the description directly" : image.Label + ": needs the selected GPU service";
            }
            finally
            {
                if (agentImageCheck != null)
                {
                    string result = await agentImageCheck;
                    if (IsCurrentSelection()) ImageServiceStatus = result;
                }
                _checkingService = false;
                if (IsCurrentSelection()) ServiceCheckedAt = DateTime.UtcNow.ToString("O");
            }
        }

        private static async Task<string> CheckAgentImageService(string url, ImageSource image)
        {
            string provider = image.Label;
            if (image.Id == null) return "Selected image source is unavailable. Choose one in AI models.";
            try
            {
                using (var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(5)))
                using (var response = await Http.GetAsync(url + image.HealthPath, timeout.Token))
                {
                    if (!response.IsSuccessStatusCode) return provider + ": image worker unavailable";
                    var health = JObject.Parse(await response.Content.ReadAsStringAsync());
                    if (!SupportsImage(health, image))
                        return provider + ": update the agent for this image provider";
                    string authentication = health.Value<string>("authentication");
                    if (!health.Value<bool>("installed")) return provider + ": " + (authentication ?? "configure the image provider on the agent PC");
                    return health.Value<bool>("busy") ? provider + ": worker busy" : provider + ": " + (authentication ?? "access checked on use");
                }
            }
            catch (Exception) { return provider + ": cannot reach the agent image worker"; }
        }

        /// <summary>Token-set Jaccard overlap a sidecar prompt needs to stand in for a miss.</summary>
        private const float MinimumOverlap = 0.5f;

        public Task<byte[]> GenerateAsync(string prompt)
        {
            return GenerateAsync(prompt, SelectedModel);
        }

        public Task<byte[]> GenerateAsync(string prompt, string model, string key = null, byte[] source = null, bool cacheOnly = false, GenerationProgress progress = null)
        {
            if (!GenerationOptions.TryRead(model, out var options)) return Task.FromResult<byte[]>(null);
            LastError = null;
            // Unity APIs are main-thread only, so resolve the full path before awaiting.
            string directory = CacheDirectory(model);
            // Keep the legacy cache for TRELLIS 1, isolate all other model outputs.
            string url = cacheOnly || string.IsNullOrWhiteSpace(ServiceUrl) ? null : ServiceUrl + "/generate";
            string imageUrl = ImageServiceUrl;
            string assetKey = AssetKey(prompt, key);
            if (cacheOnly)
            {
                try { return Task.FromResult(CachedMesh(prompt, model, key)); }
                catch (Exception error) { LastError = error.Message; return Task.FromResult<byte[]>(null); }
            }
            var timeout = TimeSpan.FromSeconds(generationTimeoutSeconds);
            if (progress != null)
            {
                if (!IsLoadingMesh) ClearMeshLoadStatus();
                progress.ImageProvider = options.Image.Label;
                ActiveGeneration = progress;
                if (url != null) _ = WatchProgress(progress, ServiceUrl, options);
            }
            return Task.Run(async () =>
            {
                try
                {
                    byte[] cached = source == null ? Read(directory, prompt, url == null && key == null, assetKey) : null;
                    if (cached == null && !cacheOnly && source == null && Directory.Exists(directory))
                    {
                        // Reuse an exact description, while giving this object an immutable cache identity.
                        foreach (string sidecar in Directory.GetFiles(directory, "*.txt"))
                        {
                            if (Normalize(File.ReadAllText(sidecar)) != Normalize(prompt)) continue;
                            string glb = Path.ChangeExtension(sidecar, ".glb");
                            if (!File.Exists(glb)) continue;
                            cached = File.ReadAllBytes(glb);
                            File.WriteAllBytes(Path.Combine(directory, assetKey + ".glb"), cached);
                            File.WriteAllText(Path.Combine(directory, assetKey + ".txt"), Normalize(prompt));
                            string png = Path.ChangeExtension(sidecar, ".png");
                            if (File.Exists(png)) File.WriteAllBytes(Path.Combine(directory, assetKey + ".png"), File.ReadAllBytes(png));
                            break;
                        }
                    }
                    if (cached != null && progress != null) progress.Stage = "Loading saved object";
                    return cached ?? await GenerateAndCache(directory, prompt, options, url, timeout, imageUrl, assetKey, source, progress);
                }
                catch (Exception error)
                {
                    LastError = "Checking saved objects: " + SafeErrorDetail(error.Message);
                    if (progress != null && !progress.Cancelled) progress.FailureSummary = "Saved object check failed";
                    return null;
                }
                finally { if (progress != null) progress.RequestFinished = true; }
            });
        }

        private static byte[] Read(string directory, string prompt, bool allowNearest, string key)
        {
            if (!Directory.Exists(directory)) return null;
            string normalized = Normalize(prompt);
            string path = Path.Combine(directory, key + ".glb");
            if (!File.Exists(path)) path = allowNearest ? FindNearest(directory, normalized) : null;
            return path != null ? File.ReadAllBytes(path) : null;
        }

        /// <summary>
        /// Generates the source image and mesh, then stores their exact bytes for reuse.
        /// </summary>
        private async Task<byte[]> GenerateAndCache(string directory, string prompt, GenerationOptions options, string url, TimeSpan timeout, string imageUrl, string key, byte[] source, GenerationProgress progress)
        {
            if (url == null)
            {
                LastError = "No GPU service is selected and this object is not saved. Choose a GPU service in Connections.";
                if (progress != null && !progress.Cancelled) progress.FailureSummary = "No GPU service selected";
                return null;
            }
            var image = options.Image;
            byte[] replacementReference = progress?.IsReplacement == true ? source : null;
            string normalized = Normalize(prompt);
            string stage = "Checking GPU service";
            string step = "GPU service check";
            string service = "GPU service";
            string destination = url.Substring(0, url.Length - "/generate".Length) + "/health";
            string recovery = "Open Services, start the selected GPU service, then retry.";
            try
            {
                var request = new JObject { ["prompt"] = normalized, ["model"] = options.MeshModel };
                bool imageOutput = false;
                bool imagePreview = false;
                // Old services ignore unknown JSON fields. Do not mislabel their output
                // as a different model when a user selects one of the new backends.
                using (var checkTimeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(5)))
                using (var health = await Http.GetAsync(destination, checkTimeout.Token))
                {
                    if (!health.IsSuccessStatusCode) throw await ServiceError(health);
                    var info = JObject.Parse(await health.Content.ReadAsStringAsync());
                    if (info.Value<bool?>("ready") == false)
                    {
                        recovery = info.Value<string>("error") ?? "Wait for GPU startup to finish in Services, then retry.";
                        throw new InvalidOperationException((info.Value<string>("stage") ?? "GPU service not ready") + ". " + recovery);
                    }
                    var models = info["models"] as JArray;
                    if (models == null ? options.Id != DefaultModel : !models.Values<string>().Contains(options.MeshModel))
                        throw new InvalidOperationException("The generation service does not support this model.");
                    if (options.Resolution is int resolution && resolution != 512)
                    {
                        if (!SupportsMeshResolution(info, resolution))
                        {
                            recovery = "Update the GPU service or select 512 in AI models.";
                            throw new InvalidOperationException($"The GPU service does not support TRELLIS 2 at {resolution}.");
                        }
                        request["resolution"] = resolution;
                    }
                    if (info["model_downloads"]?.Value<bool?>(options.DownloadKey) == false)
                    {
                        recovery = "Open AI models and tap Download model.";
                        throw new InvalidOperationException("The selected model files are missing. " + recovery);
                    }
                    imageOutput = info.Value<bool>("image_output") && !options.UsesText;
                    imagePreview = info.Value<bool>("image_preview");
                    if (image.UsesAgent && !info.Value<bool>("image_input"))
                        throw new InvalidOperationException("Update the GPU service to accept source images.");
                    if (!image.UsesAgent && !options.UsesText)
                    {
                        // Resolve against this request's server, which may differ from the menu's current selection.
                        var gpuImage = image.ResolveOnGpu(info);
                        if (gpuImage == null)
                            throw new InvalidOperationException(image.Id == null ? "Choose an available image source in AI models, then retry." :
                                "The GPU service does not offer " + image.Label + ". Update the GPU service or choose another image source in AI models.");
                        image = gpuImage;
                        if (progress != null) progress.ImageProvider = image.Label;
                    }
                }
                if (progress != null && !options.UsesText && !image.UsesAgent && !imagePreview)
                    throw new InvalidOperationException("Update the GPU service for image review, then retry.");
                // Without a preview, /generate creates the default SANA image itself.
                if (!options.UsesText && (image.UsesAgent || image.Id != "sana" || progress != null))
                {
                    stage = "Creating image with " + image.Label;
                    step = "Image generation";
                    service = image.UsesAgent ? "agent image worker" : "GPU service";
                    destination = image.UsesAgent ? imageUrl + "/images/generate" : url.Substring(0, url.Length - "/generate".Length) + "/image";
                    if (image.Id == null)
                        throw new InvalidOperationException("Choose an available image source in AI models, then retry.");
                    if (image.UsesAgent)
                        recovery = "Check the selected image provider on the agent PC, then retry.";
                    if (image.UsesAgent && string.IsNullOrWhiteSpace(imageUrl))
                        throw new InvalidOperationException("The agent image worker address is missing. " + recovery);
                    if (image.UsesAgent)
                    {
                        stage = "Checking " + image.Label;
                        step = "Image provider check";
                        using (var healthTimeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(5)))
                        using (var imageHealth = await Http.GetAsync(imageUrl + image.HealthPath, healthTimeout.Token))
                        {
                            if (!imageHealth.IsSuccessStatusCode) throw await ServiceError(imageHealth);
                            var capabilities = JObject.Parse(await imageHealth.Content.ReadAsStringAsync());
                            if (!SupportsImage(capabilities, image))
                                throw new InvalidOperationException("Update the agent to use " + image.Label + ".");
                            if (!capabilities.Value<bool>("installed"))
                                throw new InvalidOperationException(capabilities.Value<string>("authentication") ?? recovery);
                        }
                    }
                    stage = "Creating image with " + image.Label;
                    step = "Image generation";
                    if (progress != null)
                    {
                        progress.Cancellation.Token.ThrowIfCancellationRequested();
                        progress.CreatingImage = true;
                        progress.Stage = (image.SupportsReferenceEdit && source != null ? "Editing image with " : "Creating image with ") + image.Label;
                    }
                    prompt = progress?.Prompt ?? prompt;
                    var imageRequest = new JObject
                    {
                        ["prompt"] = prompt,
                        ["seed"] = progress != null ? progress.Seed++ : 1,
                        ["model"] = options.MeshModel,
                        ["image_model"] = image.Id
                    };
                    if (image.SupportsReferenceEdit && source != null) imageRequest["image_base64"] = Convert.ToBase64String(source);
                    using (var imageTimeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(510)))
                    using (var linked = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(imageTimeout.Token, progress?.Cancellation.Token ?? System.Threading.CancellationToken.None))
                    using (var imageContent = new StringContent(imageRequest.ToString(), Encoding.UTF8, "application/json"))
                    using (var imageResponse = await Http.PostAsync(destination, imageContent, linked.Token))
                    {
                        if (!imageResponse.IsSuccessStatusCode)
                            throw await ServiceError(imageResponse);
                        source = await imageResponse.Content.ReadAsByteArrayAsync();
                    }
                    stage = "Reading the source image";
                    step = "Source image response";
                    if (source.Length < 8 || source[0] != 137 || source[1] != 80 || source[2] != 78 || source[3] != 71)
                        throw new InvalidOperationException("Image service did not return a PNG.");
                    stage = "Saving the source image";
                    step = "Saving the source image";
                    Directory.CreateDirectory(directory);
                    File.WriteAllBytes(Path.Combine(directory, key + ".png"), source);
                    progress?.Review(source);
                    request["image_base64"] = Convert.ToBase64String(source);
                    request["prompt"] = prompt;
                }
                stage = "Building mesh with " + options.MeshLabel;
                step = "3D model generation";
                service = "GPU service";
                destination = url;
                recovery = "Open Services, start the selected GPU service, then retry.";
                if (progress != null)
                {
                    progress.Cancellation.Token.ThrowIfCancellationRequested();
                    progress.CreatingImage = false;
                    progress.Stage = (options.UsesText ? "No image preview. " : "") + "Building shape and textures with " + options.MeshLabel;
                }
                request["return_image"] = imageOutput;
                using (var cts = new System.Threading.CancellationTokenSource(timeout))
                using (var linked = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(cts.Token, progress?.Cancellation.Token ?? System.Threading.CancellationToken.None))
                using (var content = new StringContent(request.ToString(), Encoding.UTF8, "application/json"))
                {
                    var sending = Http.PostAsync(url, content, linked.Token);
                    if (progress?.Decision != null && await Task.WhenAny(sending, progress.Decision) == progress.Decision)
                    {
                        linked.Cancel();
                        try { using (var discarded = await sending) { } } catch (OperationCanceledException) { }
                        progress.Cancellation.Token.ThrowIfCancellationRequested();
                        return await GenerateAndCache(directory, progress.Prompt, options, url, timeout, imageUrl, key,
                            replacementReference ?? (progress.Prompt == prompt ? null : source), progress);
                    }
                    using var response = await sending;
                    if (!response.IsSuccessStatusCode) throw await ServiceError(response);

                    stage = "Reading the 3D model";
                    step = "3D model response";
                    byte[] glb = await response.Content.ReadAsByteArrayAsync();
                    if (imageOutput)
                    {
                        var result = JObject.Parse(Encoding.UTF8.GetString(glb));
                        glb = Convert.FromBase64String(result.Value<string>("glb_base64"));
                        string png = result.Value<string>("image_base64");
                        if (!string.IsNullOrEmpty(png)) source = Convert.FromBase64String(png);
                    }
                    if (glb.Length < 12 || Encoding.ASCII.GetString(glb, 0, 4) != "glTF")
                        throw new InvalidOperationException("GPU service did not return a GLB model.");
                    // A retry arriving with the HTTP response must win before cache publication.
                    if (progress != null && !progress.TryFinishMesh())
                        return await GenerateAndCache(directory, progress.Prompt, options, url, timeout, imageUrl, key,
                            replacementReference ?? (progress.Prompt == prompt ? null : source), progress);
                    stage = "Saving the 3D model";
                    step = "Saving the 3D model";
                    Directory.CreateDirectory(directory);
                    if (source != null) File.WriteAllBytes(Path.Combine(directory, key + ".png"), source);
                    File.WriteAllBytes(Path.Combine(directory, key + ".glb"), glb);
                    File.WriteAllText(Path.Combine(directory, key + ".txt"), Normalize(prompt));
                    return glb;
                }
            }
            catch (Exception e)
            {
                string context = stage + " (" + image.Label + " / " + options.MeshLabel + ")";
                string address = Uri.TryCreate(destination, UriKind.Absolute, out var endpoint)
                    ? endpoint.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped) : "configured address";
                LastError = progress != null && progress.Cancelled ? "Cancelled" :
                    e is HttpRequestException ? context + ": cannot reach the " + service + " at " + address + ". " + recovery :
                    e is OperationCanceledException ? context + ": request to " + address + " timed out. Check the service status and log before retrying." :
                    context + " at " + address + ": " + SafeErrorDetail(e.Message);
                if (progress != null)
                {
                    if (!progress.Cancelled)
                        progress.FailureSummary = e is HttpRequestException ? step + ": service unreachable"
                            : e is OperationCanceledException ? step + " timed out" : step + " failed";
                    progress.Stage = progress.Cancelled ? "Cancelled" : "Generation failed. " + LastError;
                }
                if (progress == null || !progress.Cancelled) Debug.LogWarning("[CachedFocusObjectGenerator] " + LastError);
                return null;
            }
        }

        private static async Task<Exception> ServiceError(HttpResponseMessage response)
        {
            string detail = null;
            try
            {
                var body = JObject.Parse(await response.Content.ReadAsStringAsync());
                if (body["detail"]?.Type == JTokenType.String) detail = body.Value<string>("detail");
            }
            catch (Newtonsoft.Json.JsonException) { }
            return new InvalidOperationException("HTTP " + (int)response.StatusCode + ". " +
                (string.IsNullOrWhiteSpace(detail) ? "Check the service log for details." : SafeErrorDetail(detail)));
        }

        private static string SafeErrorDetail(string detail)
        {
            // Keep the service's useful diagnosis, but never display echoed credentials or URLs.
            detail = Regex.Replace(detail ?? "", @"https?://\S+", "[service address]", RegexOptions.IgnoreCase);
            detail = Regex.Replace(detail, @"\bBearer\s+\S+|\bsk-[A-Za-z0-9_-]+|\b(?:api[_-]?key|token|password|secret)\s*[:=]\s*\S+", "[redacted]", RegexOptions.IgnoreCase);
            detail = Regex.Replace(detail, @"\s+", " ").Trim();
            return detail.Length > 240 ? detail.Substring(0, 237) + "..." : detail;
        }

        private void OnDestroy() => ActiveGeneration?.Cancel();

        private async Task WatchProgress(GenerationProgress progress, string url, GenerationOptions options)
        {
            var image = options.Image;
            while (!progress.RequestFinished && !progress.Cancelled)
            {
                try
                {
                    await Task.Delay(2000, progress.Cancellation.Token);
                    if (progress.RequestFinished || (progress.CreatingImage && image.UsesAgent)) continue;
                    using (var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(4)))
                    using (var response = await Http.GetAsync(url + "/health", timeout.Token))
                    {
                        var health = JObject.Parse(await response.Content.ReadAsStringAsync());
                        string stage = health.Value<string>("stage");
                        if (!progress.RequestFinished && !progress.Cancelled && health.Value<bool>("busy") && !string.IsNullOrEmpty(stage) && stage != "Idle")
                            if (!(progress.CreatingImage && image.UsesAgent))
                                progress.Stage = (progress.CreatingImage ? progress.ImageProvider : options.MeshLabel) + ": " + stage;
                    }
                }
                catch (Exception) { /* The generation request owns connection error reporting. */ }
            }
        }

        /// <summary>
        /// Trim, lowercase, collapse internal whitespace runs to single spaces. Must stay
        /// identical to normalize() in agent/tools/warm_cache.py. Test vector:
        /// Normalize("  Small   GLOWING crystal ") == "small glowing crystal".
        /// </summary>
        private static string Normalize(string prompt)
        {
            if (string.IsNullOrEmpty(prompt)) return string.Empty;
            var tokens = prompt.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            return string.Join(" ", tokens).ToLowerInvariant();
        }

        /// <summary>sha1 of the normalized prompt's UTF-8 bytes, lowercase hex.</summary>
        private static string Key(string normalized)
        {
            using (var sha1 = SHA1.Create())
            {
                byte[] hash = sha1.ComputeHash(Encoding.UTF8.GetBytes(normalized));
                var hex = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) hex.Append(b.ToString("x2"));
                return hex.ToString();
            }
        }

        /// <summary>
        /// Closest warm entry by token-set Jaccard overlap against the sidecar prompts, so
        /// "a small glowing crystal" still answers with the entry warmed for
        /// "small glowing crystal" instead of falling through to the catalog.
        /// </summary>
        private static string FindNearest(string directory, string normalized)
        {
            var wanted = new HashSet<string>(normalized.Split(' '));
            string best = null;
            float bestOverlap = MinimumOverlap;
            foreach (string sidecar in Directory.GetFiles(directory, "*.txt"))
            {
                var other = new HashSet<string>(Normalize(File.ReadAllText(sidecar)).Split(' '));
                int shared = 0;
                foreach (string token in wanted)
                {
                    if (other.Contains(token)) shared++;
                }
                float overlap = (float)shared / (wanted.Count + other.Count - shared);
                if (overlap < bestOverlap) continue;
                string glb = Path.ChangeExtension(sidecar, ".glb");
                if (!File.Exists(glb)) continue;
                best = glb;
                bestOverlap = overlap;
            }
            return best;
        }
    }
}
