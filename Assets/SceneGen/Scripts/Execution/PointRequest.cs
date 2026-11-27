using UnityEngine;

namespace SceneGen.Execution
{
    /// <summary>What a steadily aimed ground position is for.</summary>
    public enum PointPurpose { Move, Place, Teleport }

    /// <summary>One pending ground position, confirmed or cancelled by the input layer.</summary>
    public sealed class PointRequest
    {
        public PointPurpose Purpose { get; }
        /// <summary>The object a move keeps fixed while the user aims. Null for placing and teleporting.</summary>
        public string ObjectId { get; }
        public bool Finished { get; private set; }
        public Vector3 Position { get; private set; }
        public string Error { get; private set; }

        public PointRequest(PointPurpose purpose, string objectId = null)
        {
            Purpose = purpose;
            ObjectId = objectId;
        }

        public void Confirm(Vector3 position)
        {
            if (Finished) return;
            Position = position;
            Finished = true;
        }

        public void Cancel(string error)
        {
            if (Finished) return;
            Error = error;
            Finished = true;
        }
    }
}
