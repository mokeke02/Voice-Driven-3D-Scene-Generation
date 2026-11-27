// Isolated library storage checks. Does not use generation services, caches or saved worlds.
// unity command run_script --file tests/unity/GeneratedLibraryStorageSmoke.cs --entry GeneratedLibraryStorageSmoke.Run
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SceneGen.SceneState;

public static class GeneratedLibraryStorageSmoke
{
    public static string Run()
    {
        string scratch = Path.GetFullPath("Temp/library-storage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);

        try
        {
            byte[] mesh = File.ReadAllBytes("Assets/StreamingAssets/focus_test.glb");
            byte[] image = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aJ1sAAAAASUVORK5CYII=");
            var library = new GeneratedAssetLibrary(Path.Combine(scratch, "source"));
            const string key = "11111111111111111111111111111111";
            var properties = new Dictionary<string, string> { ["color"] = "#ff0000" };
            var first = library.Save("Red teapot", "prop.teapot", "Ceramic teapot", "trellis2_image", key, mesh, image, null, new[] { 1.2f, 0.8f }, properties);
            Require(first.AssetUri == "lib://generated/trellis2_image/" + key, "Stable URI mismatch");
            library.Reload();
            Require(library.Find(first.AssetUri).Properties.TryGetValue("color", out string restoredColor) && restoredColor == "#ff0000",
                "Manifest reload lost copied editable properties");
            Require(library.Save("Red teapot", "prop.teapot", "Ceramic teapot", "trellis2_image", key, mesh, image, null, new[] { 1.2f, 0.8f }, properties).AssetUri == first.AssetUri && library.Entries.Count == 1, "Save was not idempotent");
            MustFail(() => library.Save("Changed name", "prop.teapot", "Ceramic teapot", "trellis2_image", key, mesh, image, null, new[] { 1.2f, 0.8f }, properties), "Conflicting save accepted");
            Require(library.Find(first.AssetUri).Name == "Red teapot", "Conflicting save overwrote metadata");
            first.Size[0] = 500;
            first.Properties["color"] = "#000000";
            Require(first.Size[0] == 1.2f && first.Properties["color"] == "#ff0000", "Record metadata is mutable");

            var revision = library.Save("Blue teapot", "prop.teapot", "Blue revision", "trellis2_image", "22222222222222222222222222222222", mesh, null, first.AssetUri, new[] { 1.2f, 0.8f });
            Require(revision.ParentAssetUri == first.AssetUri && library.ReadImage(revision.AssetUri) == null, "Revision provenance or optional image failed");
            // Destroy the input arrays, then reopen from files owned by the library.
            Array.Clear(mesh, 0, mesh.Length);
            Array.Clear(image, 0, image.Length);
            properties["color"] = "#000000";
            library = new GeneratedAssetLibrary(library.RootPath);
            byte[] offlineMesh = library.ReadMesh(first.AssetUri);
            byte[] offlineImage = library.ReadImage(first.AssetUri);
            Require(offlineMesh.SequenceEqual(File.ReadAllBytes("Assets/StreamingAssets/focus_test.glb")) && offlineImage[0] == 137 && library.Find(first.AssetUri).Properties["color"] == "#ff0000", "Offline library bytes or properties changed");

            var recipientPath = Path.Combine(scratch, "receiver");
            foreach (string file in Directory.GetFiles(library.RootPath, "*", SearchOption.AllDirectories))
            {
                string destination = Path.Combine(recipientPath, Path.GetRelativePath(library.RootPath, file));
                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                File.Copy(file, destination);
            }
            var recipient = new GeneratedAssetLibrary(recipientPath);
            Require(recipient.Entries.Count == 2 &&
                recipient.ReadMesh(first.AssetUri).SequenceEqual(offlineMesh) &&
                recipient.ReadImage(first.AssetUri).SequenceEqual(offlineImage) &&
                recipient.Find(revision.AssetUri).ParentAssetUri == first.AssetUri,
                "Copied library lost content, metadata or exact identity");

            const string unusedKey = "33333333333333333333333333333333";
            MustFail(() => recipient.Save("Invalid", first.Category, "", first.GenerationModel, unusedKey,
                new byte[] { 0 }, null, null, new[] { 1f, 1f }), "Invalid GLB accepted");
            MustFail(() => recipient.Save("Invalid", first.Category, "", first.GenerationModel, unusedKey,
                offlineMesh, new byte[] { 0 }, null, new[] { 1f, 1f }), "Invalid PNG accepted");
            byte[] external = JsonGlb("{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":4,\"uri\":\"https://example.invalid/mesh.bin\"}]}");
            MustFail(() => recipient.Save("Invalid", first.Category, "", first.GenerationModel, unusedKey,
                external, null, null, new[] { 1f, 1f }), "External glTF resource accepted");
            Require(recipient.Entries.Count == 2, "Invalid save registered an asset");

            string meshPath = Path.Combine(recipientPath, "assets", first.GenerationModel, key, "mesh.glb");
            string imagePath = Path.Combine(Path.GetDirectoryName(meshPath), "source.png");
            File.WriteAllBytes(meshPath, new byte[] { 0 });
            MustFail(() => recipient.ReadMesh(first.AssetUri), "Corrupt mesh accepted");
            Require(recipient.ReadImage(first.AssetUri).SequenceEqual(offlineImage), "Damaged mesh blocked its reference image");
            File.WriteAllBytes(meshPath, offlineMesh);
            File.Delete(imagePath);
            try { recipient.ReadImage(first.AssetUri); throw new Exception("Missing image accepted"); }
            catch (FileNotFoundException error) { Require(error.Message.Contains("matching library backup"), "Missing backup recovery instruction"); }
            Require(recipient.ReadMesh(first.AssetUri).SequenceEqual(offlineMesh), "Missing reference image blocked its mesh");
            File.WriteAllBytes(imagePath, offlineImage);

            string manifest = Path.Combine(recipientPath, "manifest.json");
            byte[] validManifest = File.ReadAllBytes(manifest);
            const string brokenManifest = "{ invalid manifest";
            File.WriteAllText(manifest, brokenManifest);
            MustFail(() => recipient.Save("Blocked", first.Category, "", first.GenerationModel, unusedKey,
                offlineMesh, null, null, new[] { 1f, 1f }), "Save overwrote a corrupt manifest");
            Require(File.ReadAllText(manifest) == brokenManifest && !string.IsNullOrEmpty(recipient.LoadError), "Invalid manifest was modified or advertised");
            File.WriteAllBytes(manifest, validManifest);
            recipient.Reload();
            Require(recipient.LoadError == null && recipient.Entries.Count == 2, "Reload did not recover restored manifest");

            Require(recipient.Delete(first.AssetUri, keepForWorlds: false) == null, "Unused variant deletion left files");
            recipient.Reload();
            Require(recipient.Find(first.AssetUri) == null && !File.Exists(meshPath) && !File.Exists(imagePath) &&
                recipient.Entries.Single().AssetUri == revision.AssetUri && recipient.ReadMesh(revision.AssetUri).SequenceEqual(offlineMesh),
                "Deleting an unused variant must remove its entry and files and keep the other variant usable");

            return "Immutable library storage, copy, corruption recovery and deletion passed.";
        }
        finally
        {
            Directory.Delete(scratch, true);
        }
    }

    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void MustFail(Action action, string message)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception(message);
    }
    private static byte[] JsonGlb(string json)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json.PadRight((Encoding.UTF8.GetByteCount(json) + 3) / 4 * 4));
        using (var stream = new MemoryStream())
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write(0x46546c67u); writer.Write(2u); writer.Write((uint)(20 + bytes.Length));
            writer.Write((uint)bytes.Length); writer.Write(0x4e4f534au); writer.Write(bytes);
            return stream.ToArray();
        }
    }
}
