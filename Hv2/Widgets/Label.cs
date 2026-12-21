using Cosmo;

namespace Hv2.Widgets;

public class Label(int X, int Y, string Text, Color24 Foreground, Color24 Background, Style Style) : Widget
{
	public int X { get; set; } = X;
	public int Y { get; set; } = Y;

	public string Text { get; set; } = Text;

	public Color24 Foreground { get; set; } = Foreground;
	public Color24 Background { get; set; } = Background;

	public Style Style { get; set; } = Style;

	#region Constructors
	public Label() : this(0, 0, "", Color24.White, Color24.Black, Style.None) { }
	public Label(int X, int Y, string Text) : this(X, Y, Text, Color24.White, Color24.Black, Style.None) { }
	public Label(int X, int Y, string Text, Color24 Foreground, Color24 Background) : this(X, Y, Text, Foreground, Background, Style.None) { }
	#endregion

	public override void Draw(RendererBase r)
	{
		r.WriteAt(X, Y, Text, Foreground, Background, Style);
	}
}