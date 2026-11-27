using System;
using System.Threading;
using System.Threading.Tasks;

namespace SceneGen.Execution
{
    /// <summary>One generation's image revisions and cancellation, shared with its UI.</summary>
    public sealed class GenerationProgress
    {
        public readonly string ObjectId;
        public readonly bool IsReplacement;
        public bool IsRegeneratingImage { get; private set; }
        public readonly DateTime Started = DateTime.UtcNow;
        public readonly CancellationTokenSource Cancellation = new CancellationTokenSource();
        public volatile string Stage = "Checking saved objects";
        public volatile string FailureSummary;
        public string ImageProvider { get; internal set; } = "Image";
        public volatile bool CreatingImage;
        public volatile byte[] Image;
        public volatile string Prompt;
        public bool Finished { get; private set; }
        public volatile bool RequestFinished;
        private bool _committing;
        private DateTime? _completed;
        public int Seed = 1;
        private volatile TaskCompletionSource<string> _decision;
        private readonly object _sync = new object();
        public bool AwaitingReview => !Finished && !RequestFinished && _decision != null && !_decision.Task.IsCompleted;
        public Task<string> Decision => _decision?.Task;
        public bool Cancelled => Cancellation.IsCancellationRequested;
        public bool CanCancel => !Finished && !_committing && !Cancelled;
        public int ElapsedSeconds => (int)((_completed ?? DateTime.UtcNow) - Started).TotalSeconds;
        public string Status => Stage + "  |  " + ElapsedSeconds + "s";

        public GenerationProgress(string objectId, string prompt, bool isReplacement = false)
        {
            ObjectId = objectId;
            Prompt = prompt;
            IsReplacement = isReplacement;
        }

        public Task<string> Review(byte[] image)
        {
            Image = image;
            _decision = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            Stage = ImageProvider + " image ready. Building 3D; you can still change the image";
            if (Cancelled) _decision.TrySetCanceled();
            return _decision.Task;
        }

        public void Retry(string description = null)
        {
            lock (_sync)
            {
                if (!AwaitingReview) return;
                if (!string.IsNullOrWhiteSpace(description)) Prompt = description.Trim();
                IsRegeneratingImage = true;
                Stage = "Regenerating the image";
                _decision.TrySetResult("retry");
            }
        }

        public bool TryFinishMesh()
        {
            lock (_sync)
            {
                Cancellation.Token.ThrowIfCancellationRequested();
                if (_decision != null && _decision.Task.IsCompleted) return false;
                RequestFinished = true;
                Stage = "Loading object into the scene";
                return true;
            }
        }

        // Once ownership transfers to the new mesh, finish its comfort transition.
        public bool BeginSwap()
        {
            lock (_sync)
            {
                if (Cancelled) return false;
                _committing = true;
                Stage = IsReplacement ? "Swapping in the replacement" : "Placing object in the scene";
                return true;
            }
        }

        public void Complete(string status)
        {
            lock (_sync)
            {
                if (Finished) return;
                Stage = Cancelled ? "Cancelled" : status;
                _completed = DateTime.UtcNow;
                Finished = true;
            }
        }

        public void Cancel()
        {
            lock (_sync)
            {
                if (!CanCancel) return;
                Cancellation.Cancel();
                _decision?.TrySetCanceled();
                Stage = "Cancelling generation";
            }
        }
    }
}
