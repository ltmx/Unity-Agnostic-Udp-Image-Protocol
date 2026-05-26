using UnityEngine;
using UnityEngine.UIElements;

namespace QuestVision.StreamUdp.Editor
{
	static class StreamUdpEditorVisualElementExtensions
	{
		public static T With<T>(this T parent, VisualElement child) where T : VisualElement
		{
			parent.Add(child);
			return parent;
		}

		public static T AddTo<T>(this T child, VisualElement parent) where T : VisualElement
		{
			parent.Add(child);
			return child;
		}

		public static T Background<T>(this T element, Color color) where T : VisualElement
		{
			element.style.backgroundColor = color;
			return element;
		}

		public static T BorderRadius<T>(this T element, float radius) where T : VisualElement
		{
			element.style.borderTopLeftRadius = radius;
			element.style.borderTopRightRadius = radius;
			element.style.borderBottomLeftRadius = radius;
			element.style.borderBottomRightRadius = radius;
			return element;
		}

		public static T BorderColor<T>(this T element, Color color) where T : VisualElement
		{
			element.style.borderTopColor = color;
			element.style.borderBottomColor = color;
			element.style.borderLeftColor = color;
			element.style.borderRightColor = color;
			return element;
		}

		public static T BorderWidth<T>(this T element, float width) where T : VisualElement
		{
			element.style.borderTopWidth = width;
			element.style.borderBottomWidth = width;
			element.style.borderLeftWidth = width;
			element.style.borderRightWidth = width;
			return element;
		}

		public static T Padding<T>(this T element, float left, float right, float top, float bottom) where T : VisualElement
		{
			element.style.paddingLeft = left;
			element.style.paddingRight = right;
			element.style.paddingTop = top;
			element.style.paddingBottom = bottom;
			return element;
		}
		
		public static T Padding<T>(this T element, float padding) where T : VisualElement
		{
			element.style.paddingLeft   = padding;
			element.style.paddingRight  = padding;
			element.style.paddingTop    = padding;
			element.style.paddingBottom = padding;
			return element;
		}

		public static T Margin<T>(this T element, float left, float right, float top, float bottom) where T : VisualElement
		{
			element.style.marginLeft = left;
			element.style.marginRight = right;
			element.style.marginTop = top;
			element.style.marginBottom = bottom;
			return element;
		}

		public static T Font<T>(this T element, int size, FontStyle style = FontStyle.Normal) where T : VisualElement
		{
			element.style.fontSize = size;
			element.style.unityFontStyleAndWeight = style;
			return element;
		}

		public static T UnityTextAlign<T>(this T element, TextAnchor textAnchor) where T : VisualElement
		{
			element.style.unityTextAlign = textAnchor;
			return element;
		}

		public static T TextColor<T>(this T element, Color color) where T : VisualElement
		{
			element.style.color = color;
			return element;
		}

		public static T Text<T>(this T element, string text) where T : TextElement
		{
			element.text = text;
			return element;
		}

		public static T Width<T>(this T element, float width) where T : VisualElement
		{
			element.style.width = width;
			return element;
		}

		public static T Height<T>(this T element, float height) where T : VisualElement
		{
			element.style.height = height;
			return element;
		}

		public static T MinHeight<T>(this T element, float value) where T : VisualElement
		{
			element.style.minHeight = value;
			return element;
		}

		public static T FlexGrow<T>(this T element, float value) where T : VisualElement
		{
			element.style.flexGrow = value;
			return element;
		}

		public static T FlexShrink<T>(this T element, float value) where T : VisualElement
		{
			element.style.flexShrink = value;
			return element;
		}

		public static T FlexRow<T>(this T element, Wrap wrap = Wrap.NoWrap) where T : VisualElement
		{
			element.style.flexDirection = FlexDirection.Row;
			element.style.flexWrap = wrap;
			return element;
		}

		public static T AlignItems<T>(this T element, Align align) where T : VisualElement
		{
			element.style.alignItems = align;
			return element;
		}

		public static T Name<T>(this T element, string name) where T : VisualElement
		{
			element.name = name;
			return element;
		}

		public static T BorderTopRadius<T>(this T element, float radius) where T : VisualElement
		{
			element.style.borderTopLeftRadius = radius;
			element.style.borderTopRightRadius = radius;
			return element;
		}

		public static T BorderBottom<T>(this T element, float width, Color color) where T : VisualElement
		{
			element.style.borderBottomWidth = width;
			element.style.borderBottomColor = color;
			return element;
		}

		public static T Enabled<T>(this T element, bool value) where T : VisualElement
		{
			element.SetEnabled(value);
			return element;
		}

		public static Button StyleActionButton(this Button button, Color background)
		{
			return button.Background(background)
				.TextColor(Color.white)
				.BorderRadius(4)
				.BorderWidth(0)
				.Margin(0, 0, 4, 0)
				.Padding(10, 10, 0, 0)
				.Height(24);
		}
	}
}
