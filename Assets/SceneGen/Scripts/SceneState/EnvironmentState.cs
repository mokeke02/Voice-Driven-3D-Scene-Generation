namespace SceneGen.SceneState
{
    /// <summary>
    /// Current skybox, lighting and landscape values for the snapshot exporter.
    /// Written by the environment controllers in the Execution assembly.
    /// </summary>
    public static class EnvironmentState
    {
        public static string SkyboxPrompt;
        public static string TimeOfDay = "day";
        public static float LightingIntensity = 1.0f;
        /// <summary>Generated landscape, or null while the scene's original ground is shown.</summary>
        public static SceneGen.Transport.EnvironmentSettings Landscape;
    }
}
