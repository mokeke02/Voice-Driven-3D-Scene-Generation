using System.Threading.Tasks;

namespace SceneGen.Execution
{
    /// <summary>
    /// Generates focus objects through the cache and configured GPU service.
    /// </summary>
    public interface IFocusObjectGenerator
    {
        /// <summary>
        /// Produces GLB bytes for the given text prompt. Returns null on failure.
        /// </summary>
        Task<byte[]> GenerateAsync(string prompt);
    }
}
