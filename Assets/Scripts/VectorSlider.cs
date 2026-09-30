using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Events;

public class VectorSlider : MonoBehaviour
{
    [Header("Sliders")]
    public Slider xSlider;
    public Slider ySlider;
    public Slider zSlider;

    [Header("Current Value")]
    public Vector3 value;

    [System.Serializable]
    public class Vector3Event : UnityEvent<Vector3> { }

    public Vector3Event OnValueChanged;

    void Awake()
    {
        xSlider.onValueChanged.AddListener(OnSliderChanged);
        ySlider.onValueChanged.AddListener(OnSliderChanged);
        zSlider.onValueChanged.AddListener(OnSliderChanged);
    }

    void Start()
    {
        UpdateVector();
    }

    void OnSliderChanged(float _)
    {
        UpdateVector();
    }

    void UpdateVector()
    {
        value = new Vector3(
            xSlider.value,
            ySlider.value,
            zSlider.value
        );

        OnValueChanged?.Invoke(value);
    }

    public void SetValue(Vector3 v)
    {
        xSlider.SetValueWithoutNotify(v.x);
        ySlider.SetValueWithoutNotify(v.y);
        zSlider.SetValueWithoutNotify(v.z);

        value = v;
        OnValueChanged?.Invoke(value);
    }

    public Vector3 GetValue()
    {
        return value;
    }
}
