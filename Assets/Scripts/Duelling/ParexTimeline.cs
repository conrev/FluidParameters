using Parex;

// A standalone checkpoint scrubber, shared by the duel and result phases instead of living inside either UI.
// Put this on a persistent object; assign the Slider and the ParexRunPlayer. Dragging the slider scrubs the
// loaded run by checkpoint, and it re-ranges itself automatically whenever a run opens (via the player's
// OnRunOpened event), so no caller has to sync it.
//
// All of the scrubbing, playback and readout behaviour lives in ParexScrubber, which the in-plugin run preview
// shares. What is particular to the timeline is only this: it appears and disappears between phases, via
// Show()/Hide().
public class ParexTimeline : ParexScrubber
{
    protected override void Awake()
    {
        base.Awake();

        Hide();
    }

    /// <summary>Reveal the scrubber and range it to the currently loaded run.</summary>
    public void Show()
    {
        if (slider != null)
        {
            slider.gameObject.SetActive(true);
        }

        if (playButton != null)
        {
            playButton.gameObject.SetActive(true);
        }

        visible = true;

        Sync();
    }

    public void Hide()
    {
        // Never leave the run stepping itself while the timeline is off screen.
        Pause();

        if (slider != null)
        {
            slider.gameObject.SetActive(false);
        }

        if (playButton != null)
        {
            playButton.gameObject.SetActive(false);
        }

        // The readout stays on screen and dims rather than vanishing, so the bar keeps its shape.
        visible = false;

        UpdateCheckpointText();
    }
}
