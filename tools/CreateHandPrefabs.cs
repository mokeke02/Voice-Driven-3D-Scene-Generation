using UnityEditor;
using UnityEngine;
using Oculus.Interaction;
using Oculus.Interaction.Input;
using System.Linq;

// Run with Unity CLI. Creates variants of Meta's Hand Tracking prefab, not a scene edit.
public static class CreateHandPrefabs
{
    public static string Run()
    {
        System.IO.Directory.CreateDirectory("Assets/SceneGen/Prefabs/Hands");
        AssetDatabase.Refresh();
        var source = AssetDatabase.LoadAssetAtPath<GameObject>("Packages/com.meta.xr.sdk.core/Prefabs/OVRHandPrefab.prefab");
        for (int hand = 0; hand < 2; hand++)
        {
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(source);
            try
            {
                var serialized = new SerializedObject(instance.GetComponent<OVRHand>());
                serialized.FindProperty("HandType").intValue = hand;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                var skeleton = new SerializedObject(instance.GetComponent<OVRSkeleton>());
                skeleton.FindProperty("_skeletonType").intValue = hand;
                skeleton.ApplyModifiedPropertiesWithoutUndo();
                var mesh = new SerializedObject(instance.GetComponent<OVRMesh>());
                mesh.FindProperty("_meshType").intValue = hand;
                mesh.ApplyModifiedPropertiesWithoutUndo();
                PrefabUtility.SaveAsPrefabAsset(instance, "Assets/SceneGen/Prefabs/Hands/" + (hand == 0 ? "LeftHand" : "RightHand") + ".prefab");
            }
            finally { Object.DestroyImmediate(instance); }
        }
        CreateInteractionPrefab();
        return "Created Meta hand tracking and Interaction SDK prefab variants";
    }

    private static void CreateInteractionPrefab()
    {
        var root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(
            "Packages/com.meta.xr.sdk.interaction.ovr/Runtime/Prefabs/OVRInteraction.prefab"));
        try
        {
            var hands = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(
                "Packages/com.meta.xr.sdk.interaction.ovr/Runtime/Prefabs/OVRHands.prefab"), root.transform);
            foreach (var source in hands.GetComponentsInChildren<FromOVRHandDataSource>(true))
            {
                var fields = new SerializedObject(source);
                fields.FindProperty("_cameraRigRef").objectReferenceValue = root.GetComponent<OVRCameraRigRef>();
                fields.FindProperty("_trackingToWorldTransformer").objectReferenceValue = root.GetComponent<TrackingToWorldTransformerOVR>();
                fields.ApplyModifiedPropertiesWithoutUndo();
            }
            foreach (var component in hands.GetComponentsInChildren<MonoBehaviour>(true))
            {
                var fields = new SerializedObject(component);
                var hmd = fields.FindProperty("_hmd");
                if (hmd == null) continue;
                hmd.objectReferenceValue = root.GetComponentInChildren<Hmd>(true);
                fields.ApplyModifiedPropertiesWithoutUndo();
            }
            var rayPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Packages/com.meta.xr.sdk.interaction/Runtime/Prefabs/Ray/HandRayInteractor.prefab");
            foreach (string side in new[] { "Left", "Right" })
            {
                var hand = hands.GetComponentsInChildren<Hand>(true).Single(h => h.name == side + "Hand");
                var ray = (GameObject)PrefabUtility.InstantiatePrefab(rayPrefab, hand.transform);
                ray.name = side + " Meta hand ray";
                ray.GetComponent<HandRef>().InjectHand(hand);
                PrefabUtility.RecordPrefabInstancePropertyModifications(ray.GetComponent<HandRef>());
            }
            PrefabUtility.SaveAsPrefabAsset(root, "Assets/SceneGen/Prefabs/Hands/HandInteraction.prefab");
        }
        finally { Object.DestroyImmediate(root); }
    }
}
