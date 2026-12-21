using System.Drawing;

using Cosmo;

namespace Hv2.Widgets;
using Input;

/// <summary>
/// Supports mouse input
/// </summary>
public class Button : Widget
{
	public int X { get; set { if (value >= 0) field = value; } }
	public int Y { get; set { if (value >= 0) field = value; } }

	public int Width { get; set { if (value == -1) field = Label.Length + 2; else field = value; } }
	public int Height { get; set { if (value > 0) field = value; } }

	/// <summary>
	/// Fire attached event on button press if true, button release if false
	/// </summary>
	public bool FireOnPress { get; set; } = true;

	private Rectangle Bounds => new(X, Y, Width, Height);

	public string Label { get; set { if (value is not null) field = value; } }
	public Action OnLeftClick { get; set { if (value is not null) field = value; } }
	public Action OnRightClick { get; set { if (value is not null) field = value; } }

	private bool Hovered = false;

	public Button(int X, int Y, int Width, int Height, string Label, Action OnLeftClick = null, Action OnRightClick = null)
	{
		this.X = X;
		this.Y = Y;

		this.Label = Label;

		this.Width = Width;
		this.Height = Height;

		this.OnLeftClick = OnLeftClick;
		this.OnRightClick = OnRightClick;
	}

	public override void Draw(RendererBase r)
	{
		if (Height == 1)
		{
			Style LabelStyle = Hovered ? Style.Bold | Style.Underlined : Style.None;
			r.WriteAt(X, Y, "[", LabelStyle, Label, Style.None, "]");
			//	int Padding = (Width - Label.Length) / 2;
			//	
			//	string PaddingStr = new(' ', Padding);
			//	
			//	r.WriteAt(X, Y, "[", PaddingStr, Hovered ? Style.Bold | Style.Underlined : Style.None, Label);
			//	r.WriteAt(X + Width - 1, Y, "]");
		}
		else
		{
			r.DrawBox(X, Y, Width, Height);

			int OffsetX = Width / 2 - Label.Length / 2;
			int OffsetY = Height / 2;

			r.WriteAt(X + OffsetX, Y + OffsetY, Label, Color24.White, Color24.Black, Hovered ? Style.Bold | Style.Underlined : Style.None);
		}	
	}

	public override void OnAllInput(InputEvent evt)
	{
		if (evt.Type != InputEventType.Mouse)
			return;

		Hovered = HasMouse(evt.MouseX - 1, evt.MouseY - 1);

		if (!Hovered)
			return;

		switch (evt.MouseAction)
		{
			case MouseAction.Press:
			case MouseAction.Release:
				if (evt.MouseAction == (FireOnPress ? MouseAction.Release : MouseAction.Press))
					break;

				// handle click event
				if (evt.MouseButton == MouseButton.Left && OnLeftClick is not null)
					OnLeftClick();

				else if (evt.MouseButton == MouseButton.Right && OnRightClick is not null)
					OnRightClick();
				break;
		}
	}

	private bool HasMouse(int MouseX, int MouseY) => Bounds.Contains(MouseX, MouseY);
}
