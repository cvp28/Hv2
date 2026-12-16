using System.Text;

using Cosmo;

namespace Hv2.Widgets;

internal struct TextBoxModifyAction
{
	public TextBoxModifyType Type;

	// Move Type
	public int CursorX;
	public int CursorY;

	// Write Type
	public Rune Character;

	public Color24 Foreground;
	public Color24 Background;
}

internal enum TextBoxModifyType
{
	MoveCursor,
	WriteCharInPlace,
	Write
}