using UnityEngine;
using UnityEngine.UI;

namespace Parex
{
    /// <summary>Everything a checkpoint scrubber does, shared by every UI that offers one.
    ///
    /// Dragging the slider scrubs the loaded run by checkpoint; the optional Play button steps through them on
    /// a timer; and a readout reports which checkpoint is on screen. It re-ranges itself whenever a run opens
    /// (via the player's OnRunOpened event), so no caller has to remember to sync it.
    ///
    /// This lives in the Parex plugin deliberately: predefined assemblies are one-way, so firstpass cannot see
    /// Assets/Scripts, but Assets/Scripts can see firstpass. Putting it here is what lets both the in-plugin
    /// preview and the duelling timeline share one implementation instead of drifting apart as copies.
    ///
    /// Subclasses add whatever is particular to them -- a run picker, or show/hide behaviour.</summary>
    public abstract class ParexScrubber : MonoBehaviour
    {
        [SerializeField]
        protected Slider slider;

        [SerializeField]
        protected ParexRunPlayer player;

        [Header("Playback")]
        [Tooltip("Optional. Steps through the loaded run's checkpoints on a timer. Touching the slider pauses it.")]
        [SerializeField]
        protected Button playButton;

        [Tooltip("Optional label on the play button; toggles between Play and Pause.")]
        [SerializeField]
        protected TMPro.TMP_Text playButtonLabel;

        [Tooltip("Real seconds each checkpoint is held before stepping to the next.")]
        [SerializeField, Min(0.01f)]
        private float secondsPerStep = 0.5f;

        [Tooltip("Wrap back to the first checkpoint at the end instead of stopping.")]
        [SerializeField]
        private bool loop = true;

        [Tooltip("Keep playing when a different run is opened. Off: a new run always arrives paused at its " +
                 "first checkpoint.")]
        [SerializeField]
        private bool keepPlayingOnRunChange = false;

        [Header("Readout")]
        [Tooltip("Optional. Shows the current checkpoint, e.g. Checkpoint 7 / 24.")]
        [SerializeField]
        private TMPro.TMP_Text checkpointText;

        [Tooltip("Count checkpoints from 1. Off counts from 0, matching the slider value and the frame numbers " +
                 "the PNG exporter writes.")]
        [SerializeField]
        private bool oneBasedIndex = true;

        [Tooltip("Append the checkpoint's simulated time, e.g. Checkpoint 7 / 24   t=180s.")]
        [SerializeField]
        private bool showSimTime = true;

        [Tooltip("Multiplied into the readout's colour while the scrubber is hidden or no run is open. This is " +
                 "how a disabled Selectable dims itself; Unity's default disabled tint is (0.78, 0.78, 0.78, 0.5).")]
        [SerializeField]
        private Color checkpointDisabledTint = new Color(0.78f, 0.78f, 0.78f, 0.5f);

        [Tooltip("Text the readout shows while there is nothing to scrub.")]
        [SerializeField]
        private string checkpointPlaceholder = "Checkpoint - / -";

        private bool  wired;
        private bool  playing;
        private float timer;

        // The readout never deactivates, so "hidden" is tracked here and expressed as a dim instead. Defaults
        // to true: a scrubber that never hides (the preview) is live from the start.
        protected bool visible = true;

        private Color checkpointBaseColor = Color.white;

        // Locked = there is nothing the viewer is entitled to scrub yet, even though a run may still be open
        // underneath. Distinct from hidden: the bar stays on screen and greys out, so its absence never reads
        // as a missing control.
        private bool locked;

        public bool IsPlaying
        {
            get { return playing; }
        }

        public bool IsInteractable
        {
            get { return locked == false; }
        }

        /// <summary>Enable or disable scrubbing and playback without hiding the bar. Locking stops playback and
        /// greys the slider, play button and readout.
        ///
        /// This exists because closing a run is not the same question as forbidding scrubbing: a duel clears the
        /// fluid but leaves the previous run's container open, so without a lock the viewer could replay the last
        /// answer into the new question.</summary>
        public void SetInteractable(bool value)
        {
            locked = value == false;

            if (locked == true)
            {
                Pause();
            }

            ApplyInteractable();
            UpdateCheckpointText();
        }

        private void ApplyInteractable()
        {
            var usable = locked == false && player != null && player.IsOpen == true;

            if (slider != null)
            {
                slider.interactable = usable;
            }

            if (playButton != null)
            {
                playButton.interactable = usable == true && player.CheckpointCount > 1;
            }
        }

        protected virtual void Awake()
        {
            // Captured before anything dims it, so the tint always multiplies the authored colour.
            if (checkpointText != null)
            {
                checkpointBaseColor = checkpointText.color;
            }

            if (slider != null)
            {
                slider.onValueChanged.AddListener(OnSliderChanged);
            }

            if (playButton != null)
            {
                playButton.onClick.AddListener(TogglePlay);
            }

            Subscribe();

            wired = true;

            UpdatePlayLabel();
            UpdateCheckpointText();
        }

        protected virtual void OnDestroy()
        {
            Unsubscribe();
        }

        /// <summary>Point the scrubber at a player. Safe to call at runtime; re-subscribes the sync hook.</summary>
        public void SetPlayer(ParexRunPlayer runPlayer)
        {
            if (player == runPlayer)
            {
                return;
            }

            Unsubscribe();

            player = runPlayer;

            if (wired == true)
            {
                Subscribe();
            }
        }

        /// <summary>Re-range to the loaded run's checkpoints and reset to the first, without re-triggering a
        /// restore. Called automatically when a run opens.</summary>
        public void Sync()
        {
            // A newly opened run rewinds to its first checkpoint. Whether playback carries across is a policy
            // choice: stopping is predictable, continuing keeps the animation running as the user flips runs.
            if (keepPlayingOnRunChange == false)
            {
                SetPlaying(false);
            }
            else
            {
                timer = 0f;   // hold the new run's first checkpoint a full interval before stepping on
            }

            if (slider == null || player == null)
            {
                UpdateCheckpointText();

                return;
            }

            slider.minValue     = 0;
            slider.maxValue     = Mathf.Max(0, player.CheckpointCount - 1);
            slider.wholeNumbers = true;
            slider.SetValueWithoutNotify(0);   // the run is already at checkpoint 0; don't restore it again

            ApplyInteractable();

            UpdateCheckpointText();
        }

        private void OnSliderChanged(float value)
        {
            if (player != null)
            {
                player.ShowCheckpoint((int)value);
            }

            // A manual scrub takes over from playback; the next step waits a full interval.
            SetPlaying(false);

            UpdateCheckpointText();
        }

        /// <summary>Play/pause stepping through the checkpoints. Wired to the Play button, and safe to call
        /// from code or another UI element.</summary>
        public void TogglePlay()
        {
            SetPlaying(playing == false);
        }

        /// <summary>Stop playback, leaving the current checkpoint on screen.</summary>
        public void Pause()
        {
            SetPlaying(false);
        }

        protected void SetPlaying(bool value)
        {
            // Locked means there is nothing legitimate to play; refuse rather than relying on the button being
            // greyed, since TogglePlay is public and reachable from code and other UI.
            if (value == true && locked == true)
            {
                return;
            }

            // Pressing Play at the last checkpoint (with looping off) restarts from the beginning.
            if (value == true && loop == false && player != null && player.IsOpen == true &&
                player.CurrentIndex >= player.CheckpointCount - 1)
            {
                ShowFrame(0);
            }

            timer   = 0f;
            playing = value;

            UpdatePlayLabel();
        }

        protected virtual void Update()
        {
            if (playing == false || player == null || player.IsOpen == false)
            {
                return;
            }

            if (player.CheckpointCount <= 1)   // nothing to step through
            {
                return;
            }

            timer += Time.deltaTime;

            if (timer < secondsPerStep)
            {
                return;
            }

            timer -= secondsPerStep;

            var next = Mathf.Max(0, player.CurrentIndex) + 1;

            if (next >= player.CheckpointCount)
            {
                if (loop == false)
                {
                    SetPlaying(false);

                    return;
                }

                next = 0;
            }

            ShowFrame(next);
        }

        // Step to a checkpoint and keep the slider in sync without re-triggering its scrub handler -- otherwise
        // playback would immediately pause itself.
        protected void ShowFrame(int index)
        {
            if (player != null)
            {
                player.ShowCheckpoint(index);
            }

            if (slider != null)
            {
                slider.SetValueWithoutNotify(index);
            }

            UpdateCheckpointText();
        }

        // "Checkpoint 7 / 24", optionally with the simulated time. Driven from every place the shown checkpoint
        // can change: opening a run, scrubbing, and each playback step.
        protected void UpdateCheckpointText()
        {
            if (checkpointText == null)
            {
                return;
            }

            // Same condition the slider's interactable uses, plus whether the scrubber is on show at all.
            var live = visible == true && locked == false &&
                       player != null && player.IsOpen == true && player.CheckpointCount > 0;

            if (live == false)
            {
                checkpointText.text  = checkpointPlaceholder;
                checkpointText.color = checkpointBaseColor * checkpointDisabledTint;

                return;
            }

            // CurrentIndex is -1 until a checkpoint has actually been restored (ClearFluid resets it), so clamp
            // rather than reporting a negative frame.
            var index = Mathf.Max(0, player.CurrentIndex);

            var shown = oneBasedIndex == true ? index + 1 : index;
            var last  = oneBasedIndex == true ? player.CheckpointCount : player.CheckpointCount - 1;

            checkpointText.color = checkpointBaseColor;
            checkpointText.text  = showSimTime == true
                ? $"Checkpoint {shown} / {last}   t={player.CurrentSimTime:0.#}s"
                : $"Checkpoint {shown} / {last}";
        }

        protected void UpdatePlayLabel()
        {
            if (playButtonLabel != null)
            {
                playButtonLabel.text = playing == true ? "Pause" : "Play";
            }
        }

        private void Subscribe()
        {
            if (player != null)
            {
                player.OnRunOpened += Sync;
            }
        }

        private void Unsubscribe()
        {
            if (player != null)
            {
                player.OnRunOpened -= Sync;
            }
        }
    }
}
