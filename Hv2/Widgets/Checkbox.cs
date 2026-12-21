using Cosmo;

namespace Hv2.Widgets;
using Input;

/// <summary>
/// Supports mouse input
/// </summary>
public class Checkbox : Widget
{
	public int X { get; set { if (value >= 0) field = value; } }
	public int Y { get; set { if (value >= 0) field = value; } }

	public string Label { get; set { if (value is not null) field = value; } }

	public Action<bool> OnChanged { get; set { if (value is not null) field = value; } }

	public string CheckedText { get; set; } = "🗹";
	public string UncheckedText { get; set; } = "☐";

	private bool Hovered = false;
	public bool Checked = false;

	public Color24 RegularForeground = Color24.White, HoveredForeground = Color24.White, CheckedForeground = Color24.White;
	public Color24 RegularBackground = Color24.Black, HoveredBackground = Color24.Black, CheckedBackground = Color24.Black;

	public Style RegularStyle = Style.None, CheckedStyle = Style.None;
	public Style HoveredStyle = Style.Bold;

	public Checkbox(int X, int Y, string Label, bool Checked = false, Action<bool> OnChanged = null)
	{
		this.X = X;
		this.Y = Y;

		this.Checked = Checked;

		this.Label = Label;
		this.OnChanged = OnChanged;
	}

	public override void Draw(RendererBase r)
	{
		Color24 Foreground = Hovered ? HoveredForeground : Checked ? CheckedForeground : RegularForeground;
		Color24 Background = Hovered ? HoveredBackground : Checked ? CheckedBackground : RegularBackground;
		Style Style = Hovered ? HoveredStyle : Checked ? CheckedStyle : RegularStyle;

		r.WriteAt(X, Y, Label + (Checked ? CheckedText : UncheckedText), Foreground, Background, Style);
	}

	public override void OnAllInput(InputEvent evt)
	{
		if (evt.Type != InputEventType.Mouse)
			return;

		Hovered = HasMouse(evt.MouseX - 1, evt.MouseY - 1);

		if (!Hovered)
			return;

		if (evt.MouseAction != MouseAction.Press)
			return;

		Checked = !Checked;
		OnChanged(Checked);
	}

	private bool HasMouse(int MouseX, int MouseY)
	{
		bool XContains = MouseX >= X && MouseX <= X + Label.Length + 1 + (Checked ? CheckedText.Length : UncheckedText.Length);
		bool YContains = MouseY == Y;

		return XContains && YContains;
	}
}
