using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace QuestVision.StreamUdp.Editor
{
	static class StreamUdpEditorUi
	{
		public static Label MakeStatPill(string label, string value, Color accent)
		{
			Label pill = new();
			pill.Background(new Color(0.1f, 0.1f, 0.12f))
				.BorderRadius(6)
				.BorderColor(accent)
				.BorderWidth(1)
				.Padding(8, 8, 4, 4)
				.Margin(0, 6, 0, 4)
				.AlignItems(Align.Center)
				.Name("pill_" + label);

			Label lbl = new Label(label.ToUpper()).Font(8, FontStyle.Bold)
				.TextColor(accent)
				.Name("pill_lbl");

			Label val = new Label(value).Font(13, FontStyle.Bold)
				.TextColor(Color.white)
				.Name("pill_val");
			return pill.With(lbl).With(val);
		}

		public static void SetStatValue(VisualElement pill, string value)
		{
			Label val = pill.Q<Label>("pill_val");
			if(val != null)
				val.text = value;
		}

		public static Foldout MakeSectionFoldout(string title)
		{
			Foldout foldout = new() { text = title, value = true };
			foldout.Background(new Color(0.16f, 0.16f, 0.18f))
				.BorderRadius(4)
				.Padding(8, 8, 0, 6)
				.Margin(0, 0, 0, 6);
			return foldout;
		}

		public static VisualElement MakeIntField(string label, int init, int min, int max, Action<int> onChange, string tooltip = "")
		{
			VisualElement row = new VisualElement().FlexRow()
				.AlignItems(Align.Center)
				.Margin(0, 0, 3, 0);

			Label lbl = new Label(label).Width(220)
				.Font(11)
				.TextColor(new Color(0.75f, 0.75f, 0.78f))
				.FlexShrink(0);
			if(!string.IsNullOrEmpty(tooltip))
				lbl.tooltip = tooltip;

			IntegerField field = new() { value = init };
			field.FlexGrow(1).Font(10);
			field.RegisterValueChangedCallback(e => onChange(Mathf.Clamp(e.newValue, min, max)));
			return row.With(lbl).With(field);
		}

		public static VisualElement MakeToggle(string label, bool init, Action<bool> onChange, string tooltip = "")
		{
			Toggle toggle = new(label) { value = init };
			toggle.Margin(0, 14, 3, 0)
				.Font(11)
				.TextColor(new Color(0.75f, 0.75f, 0.78f));
			if(!string.IsNullOrEmpty(tooltip))
				toggle.tooltip = tooltip;
			toggle.RegisterValueChangedCallback(e => onChange(e.newValue));
			return toggle;
		}
	}
}
