using System;
using System.Collections.Generic;
using UnityEngine;

namespace SceneGen.SceneState
{
    /// <summary>
    /// Marks a GameObject as visible to the agent. Everything the LLM can see or
    /// edit about an object lives here; the snapshot exporter walks these components.
    /// </summary>
    public class AgentVisible : MonoBehaviour
    {
        [Serializable]
        public class EditableProperty
        {
            public string key;
            public string value;
        }

        [SerializeField] private string id;
        [SerializeField] private string category;
        [SerializeField] private string assetUri;
        [Tooltip("Non-empty marks this object as an agent (snapshot 'agents' list).")]
        [SerializeField] private string behavior;
        [SerializeField] private List<EditableProperty> editableProperties = new List<EditableProperty>();

        public string Id => id;
        public string Category => category;
        public string AssetUri => string.IsNullOrEmpty(assetUri) ? null : assetUri;
        public string GenerationModel { get; set; }
        public string GenerationKey { get; set; }
        public string SourceAssetUri { get; set; }
        /// <summary>Populate layer this object belongs to, or null for single objects.</summary>
        public string GroupId { get; set; }
        public string Behavior => string.IsNullOrEmpty(behavior) ? null : behavior;
        public IReadOnlyList<EditableProperty> EditableProperties => editableProperties;

        /// <summary>
        /// Initializes active or staged objects. Active objects may already have a
        /// provisional registration; inactive objects register when enabled.
        /// </summary>
        public void Initialize(string newId, string newCategory, string newAssetUri, string newBehavior)
        {
            if (!string.IsNullOrEmpty(id)) SceneObjectRegistry.Unregister(this);
            id = newId;
            category = newCategory;
            assetUri = newAssetUri;
            behavior = newBehavior;
            if (isActiveAndEnabled)
            {
                SceneObjectRegistry.Register(this);
            }
        }

        public bool HasProperty(string key)
        {
            return editableProperties.Exists(p => p.key == key);
        }

        /// <summary>Declares a key editable, keeping the value of a key already present.</summary>
        public void EnsureEditable(string key)
        {
            if (!HasProperty(key))
            {
                editableProperties.Add(new EditableProperty { key = key, value = string.Empty });
            }
        }

        public bool TrySetProperty(string key, string value)
        {
            var entry = editableProperties.Find(p => p.key == key);
            if (entry == null) return false;
            entry.value = value;
            return true;
        }

        /// <summary>World-space bounds from renderers, falling back to colliders.</summary>
        public Bounds GetWorldBounds()
        {
            var renderers = GetComponentsInChildren<Renderer>();
            if (renderers.Length > 0)
            {
                var bounds = renderers[0].bounds;
                for (int i = 1; i < renderers.Length; i++) bounds.Encapsulate(renderers[i].bounds);
                return bounds;
            }
            var colliders = GetComponentsInChildren<Collider>();
            if (colliders.Length > 0)
            {
                var bounds = colliders[0].bounds;
                for (int i = 1; i < colliders.Length; i++) bounds.Encapsulate(colliders[i].bounds);
                return bounds;
            }
            return new Bounds(transform.position, Vector3.one * 0.5f);
        }

        private void OnEnable()
        {
            if (string.IsNullOrEmpty(id))
            {
                id = SceneObjectRegistry.AllocateId(string.IsNullOrEmpty(category) ? "object" : category);
            }
            SceneObjectRegistry.Register(this);
        }

        private void OnDisable()
        {
            SceneObjectRegistry.Unregister(this);
        }
    }
}
