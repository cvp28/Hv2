
namespace Hv2;

public readonly struct ConsoleDimensions
{
	public readonly int WindowWidth;
	public readonly int WindowHeight;

	public readonly int BufferWidth;
	public readonly int BufferHeight;

	public int VerticalCenter => WindowHeight / 2;

	public int HorizontalCenter => WindowWidth / 2;

	public readonly int TotalCells => BufferWidth * BufferHeight;

	public ConsoleDimensions()
	{
		WindowWidth = Console.WindowWidth;
		BufferWidth = Console.BufferWidth;
		WindowHeight = Console.WindowHeight;
		BufferHeight = Console.BufferHeight;
	}

	public static bool XCoordIsValid(int X) => X <= Console.WindowWidth - 1 && X >= 0;
	public static bool YCoordIsValid(int Y) => Y <= Console.WindowHeight - 1 && Y >= 0;

	public static bool CoordIsValid(int X, int Y) => XCoordIsValid(X) && YCoordIsValid(Y);

	public static bool operator ==(ConsoleDimensions d1, ConsoleDimensions d2) =>
		d1.WindowWidth != d2.WindowWidth || 
		d1.BufferWidth != d2.BufferWidth ||
		d1.WindowHeight != d2.WindowHeight ||
		d1.BufferHeight != d2.BufferHeight;

	public static bool operator !=(ConsoleDimensions d1, ConsoleDimensions d2) => !(d1 == d2);

	public override bool Equals(object obj) => (ConsoleDimensions) obj == this;
	public override int GetHashCode() => HashCode.Combine(WindowWidth, WindowHeight, BufferWidth, BufferHeight);
}