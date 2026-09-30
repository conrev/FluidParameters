using UnityEditor;
using UnityEngine;

namespace Parex.EditorTools
{
    // Renders a SweepRange as one compact row: min | max | step, instead of a three-line foldout.
    [CustomPropertyDrawer(typeof(SweepRange))]
    public class SweepRangeDrawer : PropertyDrawer
    {
        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            EditorGUI.BeginProperty(position, label, property);

            position = EditorGUI.PrefixLabel(position, GUIUtility.GetControlID(FocusType.Passive), label);

            var previousLabelWidth = EditorGUIUtility.labelWidth;
            var previousIndent      = EditorGUI.indentLevel;
            EditorGUIUtility.labelWidth = 30f;
            EditorGUI.indentLevel       = 0;

            var cell = (position.width - 2f * 6f) / 3f;

            EditorGUI.PropertyField(new Rect(position.x,                     position.y, cell, position.height),
                property.FindPropertyRelative("min"), new GUIContent("min"));
            EditorGUI.PropertyField(new Rect(position.x + cell + 6f,         position.y, cell, position.height),
                property.FindPropertyRelative("max"), new GUIContent("max"));
            EditorGUI.PropertyField(new Rect(position.x + 2f * (cell + 6f),  position.y, cell, position.height),
                property.FindPropertyRelative("step"), new GUIContent("step"));

            EditorGUIUtility.labelWidth = previousLabelWidth;
            EditorGUI.indentLevel       = previousIndent;

            EditorGUI.EndProperty();
        }
    }
}
