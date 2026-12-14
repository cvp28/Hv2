using System.Text;
using System.Buffers;
using System.Globalization;

namespace Hv2.Input;

public enum InputEventType
{
	None,
	Key,
	Char,
	Control,
	Mouse,
	Paste,
	FocusIn,
	FocusOut,
	CursorPos,
	DeviceAttrs,
	Unknown
}

public enum MouseButton : int
{
	None = -1,
	
	Left,
	Middle,
	Right,

	Wheel1 = 64,
	Wheel2,
	Wheel3,

	Ext1 = 128,
	Ext2,
	Ext3
}

public enum MouseAction
{
	Press,
	Release,
	Move,
	ScrollUp,
	ScrollDown,
	ScrollLeft,
	ScrollRight
}

public struct InputEvent
{
	public InputEventType Type;

	// Key / text
	// Key == 0 means no ConsoleKey mapping.
	public ConsoleKey Key;

	// Compatibility field:
	// For supplementary Unicode scalars, Char is '\0'; use Text.
	public char Char;
	public string Text;

	public bool Shift;
	public bool Alt;
	public bool Ctrl;
	public bool Meta;

	// Mouse coordinates remain terminal-native, normally 1-based.
	public int MouseX;
	public int MouseY;

	// 0=left, 1=middle, 2=right
	// -1=no button, or unidentified legacy release
	// 64..67=wheel directions
	// 128..131=extended buttons, preserving protocol codes
	public MouseButton MouseButton;
	public MouseAction MouseAction;

	public string PasteData;

	public int ReportRow;
	public int ReportCol;
	public string ReportData;

	public static InputEvent None =>
		new() { Type = InputEventType.None };

	public static InputEvent FromKey(
		ConsoleKey key,
		bool shift = false,
		bool alt = false,
		bool ctrl = false)
		=> new()
		{
			Type = InputEventType.Key,
			Key = key,
			Shift = shift,
			Alt = alt,
			Ctrl = ctrl
		};

	public static InputEvent FromChar(char c) =>
		FromText(c.ToString());

	public static InputEvent FromText(string text)
		=> new()
		{
			Type = InputEventType.Char,
			Text = text,
			Char = text.Length == 1 ? text[0] : '\0'
		};

	// Preserves the original convention:
	// FromCtrl('Q') represents Ctrl+Q, not the literal byte 0x11.
	public static InputEvent FromCtrl(char c)
		=> new()
		{
			Type = InputEventType.Control,
			Char = c,
			Ctrl = true,
			Key = c >= 'A' && c <= 'Z'
				? (ConsoleKey) ((int) ConsoleKey.A + c - 'A')
				: default
		};

	public static InputEvent FromMouse(
		int x, int y, MouseButton button, MouseAction action)
		=> new()
		{
			Type = InputEventType.Mouse,
			MouseX = x,
			MouseY = y,
			MouseButton = button,
			MouseAction = action
		};

	public static InputEvent FromPaste(string data)
		=> new()
		{
			Type = InputEventType.Paste,
			PasteData = data
		};

	public static InputEvent FromFocus(bool focused)
		=> new()
		{
			Type = focused
				? InputEventType.FocusIn
				: InputEventType.FocusOut
		};

	public static InputEvent FromCursorPos(int row, int col)
		=> new()
		{
			Type = InputEventType.CursorPos,
			ReportRow = row,
			ReportCol = col
		};

	public static InputEvent FromUnknown(string raw)
		=> new()
		{
			Type = InputEventType.Unknown,
			ReportData = raw
		};
}

/// <summary>
/// I had Copilot make this for me to handle parsing of VT escape sequences for user input</br>
/// I didn't feel like writing one of these myself. Sue me.
/// </summary>
internal sealed class VTInputParser
{
	private enum State
	{
		Ground,
		Escape,
		EscapeIntermediate,
		Csi,
		Ss3,
		LegacyMouse,
		Paste,
		Osc,
		ControlString
	}

	private const int Esc = 0x1B;
	private const string PasteEnd = "\u001b[201~";
	private const int MaxSequenceLength = 256;

	private State _state;

	private readonly StringBuilder _sequence = new();
	private bool _hasIntermediate;
	private bool _stringEsc;

	private readonly List<byte> _paste = [];
	private readonly int _maxPasteBytes;

	private readonly byte[] _legacyMouse = new byte[3];
	private int _legacyMouseCount;

	private readonly byte[] _utf8 = new byte[4];
	private int _utf8Count;
	private int _utf8Expected;
	private bool _utf8Alt;

	// Malformed UTF-8 followed by another input byte can produce
	// more than one event. The queue prevents either being lost.
	private readonly Queue<InputEvent> _events = new();

	public VTInputParser(int maxPasteBytes = 16 * 1024 * 1024)
	{
		if (maxPasteBytes < 0 ||
			maxPasteBytes > int.MaxValue - PasteEnd.Length)
		{
			throw new ArgumentOutOfRangeException(
				nameof(maxPasteBytes));
		}

		_maxPasteBytes = maxPasteBytes;
	}

	public bool IsPasting => _state == State.Paste;

	public bool HasPendingEscape => _state == State.Escape;

	// CSI 1;modifier R can mean modified F3 or a cursor report.
	// Set this immediately before sending a cursor-position query.
	// Clear it if that query times out.
	public bool ExpectCursorPositionReport { get; set; }

	/// <summary>
	/// Feeds one raw UTF-8 input byte, in the range 0..255.
	/// Returns the oldest available event, or None.
	/// Drain TryReadEvent afterward if necessary.
	/// Do not pass decoded UTF-16 chars to this method.
	/// </summary>
	public void Feed(int b)
	{
		if ((uint) b > byte.MaxValue)
			throw new ArgumentOutOfRangeException(nameof(b));

		ProcessByte(b);
	}

	public bool TryReadEvent(out InputEvent evt)
	{
		if (_events.Count != 0)
		{
			evt = _events.Dequeue();
			return true;
		}

		evt = InputEvent.None;
		return false;
	}

	/// <summary>
	/// Call only after the caller's Escape-disambiguation timeout.
	/// Never call merely because a read buffer ended.
	/// </summary>
	public void FlushEscape()
	{
		if (_state != State.Escape)
			return;

		_state = State.Ground;
		_events.Enqueue(InputEvent.FromKey(ConsoleKey.Escape));
	}

	/// <summary>
	/// Discards incomplete input and queued events.
	/// Useful after cancellation, disconnection, or a protocol error.
	/// </summary>
	public void Reset()
	{
		_state = State.Ground;
		_sequence.Clear();
		_hasIntermediate = false;
		_stringEsc = false;

		_paste.Clear();
		_legacyMouseCount = 0;

		_utf8Count = 0;
		_utf8Expected = 0;
		_utf8Alt = false;

		_events.Clear();
		ExpectCursorPositionReport = false;
	}

	private void Emit(InputEvent evt)
	{
		if (evt.Type != InputEventType.None)
			_events.Enqueue(evt);
	}

	private void ProcessByte(int b)
	{
		// Paste payload is opaque: controls and escape sequences
		// must not be interpreted as keyboard input.
		if (_state == State.Paste)
		{
			FeedPaste(b);
			return;
		}

		// Legacy mouse fields are raw bytes, not UTF-8 text.
		if (_state == State.LegacyMouse)
		{
			FeedLegacyMouse(b);
			return;
		}

		if (_state == State.Osc ||
			_state == State.ControlString)
		{
			FeedControlString(b);
			return;
		}

		// CAN / SUB cancel an incomplete escape/control sequence.
		// In Ground they retain their Ctrl+X / Ctrl+Z meaning.
		if (_state != State.Ground &&
			(b == 0x18 || b == 0x1A))
		{
			_state = State.Ground;
			_sequence.Clear();
			_hasIntermediate = false;
			return;
		}

		// A new ESC aborts an incomplete CSI/SS3/ESC sequence.
		if (b == Esc &&
			_state != State.Ground &&
			_state != State.Escape)
		{
			Emit(InputEvent.FromUnknown(_sequence.ToString()));
			BeginEscape();
			return;
		}

		switch (_state)
		{
			case State.Ground:
				FeedGround(b, alt: false);
				break;

			case State.Escape:
				FeedEscape(b);
				break;

			case State.EscapeIntermediate:
				FeedEscapeIntermediate(b);
				break;

			case State.Csi:
				FeedSequence(b, ss3: false);
				break;

			case State.Ss3:
				FeedSequence(b, ss3: true);
				break;
		}
	}

	private void BeginEscape()
	{
		_state = State.Escape;
		_sequence.Clear();
		_sequence.Append('\u001b');
		_hasIntermediate = false;
	}

	private void FeedGround(int b, bool alt)
	{
		if (_utf8Count != 0)
		{
			FeedUtf8Continuation(b);
			return;
		}

		if (b == Esc)
		{
			BeginEscape();
			return;
		}

		if (b >= 0x80)
		{
			_utf8Expected = b switch
			{
				>= 0xC2 and <= 0xDF => 2,
				>= 0xE0 and <= 0xEF => 3,
				>= 0xF0 and <= 0xF4 => 4,
				_ => 0
			};

			if (_utf8Expected == 0)
			{
				EmitText("\uFFFD", alt);
				return;
			}

			_utf8[0] = (byte) b;
			_utf8Count = 1;
			_utf8Alt = alt;
			return;
		}

		InputEvent evt;

		switch (b)
		{
			case 0x0D:
				evt = InputEvent.FromKey(ConsoleKey.Enter);
				break;

			case 0x09:
				evt = InputEvent.FromKey(ConsoleKey.Tab);
				break;

			case 0x08:
			case 0x7F:
				evt = InputEvent.FromKey(ConsoleKey.Backspace);
				break;

			default:
				if (b < 0x20)
				{
					// 0 => '@', 1..26 => 'A'..'Z',
					// 28..31 => '\', ']', '^', '_'.
					evt = InputEvent.FromCtrl((char) (b + 0x40));
				}
				else
				{
					evt = InputEvent.FromChar((char) b);
				}
				break;
		}

		evt.Alt = alt;
		Emit(evt);
	}

	private void FeedUtf8Continuation(int b)
	{
		bool valid = b >= 0x80 && b <= 0xBF;

		// Validate restricted second-byte ranges early.
		// This rejects overlong encodings, surrogates, and
		// values beyond U+10FFFF.
		if (valid && _utf8Count == 1)
		{
			valid = _utf8[0] switch
			{
				0xE0 => b >= 0xA0,
				0xED => b <= 0x9F,
				0xF0 => b >= 0x90,
				0xF4 => b <= 0x8F,
				_ => true
			};
		}

		if (!valid)
		{
			bool alt = _utf8Alt;
			_utf8Count = 0;
			_utf8Expected = 0;
			_utf8Alt = false;

			EmitText("\uFFFD", alt);

			// Reprocess the offending byte. It might be ASCII,
			// a new UTF-8 lead byte, or ESC.
			FeedGround(b, alt: false);
			return;
		}

		_utf8[_utf8Count++] = (byte) b;

		if (_utf8Count < _utf8Expected)
			return;

		OperationStatus status = Rune.DecodeFromUtf8(
			_utf8.AsSpan(0, _utf8Count),
			out Rune rune,
			out _);

		bool wasAlt = _utf8Alt;
		_utf8Count = 0;
		_utf8Expected = 0;
		_utf8Alt = false;

		EmitText(
			status == OperationStatus.Done
				? rune.ToString()
				: "\uFFFD",
			wasAlt);
	}

	private void EmitText(string text, bool alt)
	{
		InputEvent evt = InputEvent.FromText(text);
		evt.Alt = alt;
		Emit(evt);
	}

	private void FeedEscape(int b)
	{
		switch (b)
		{
			case Esc:
				// Emit the first ESC and retain the second.
				Emit(InputEvent.FromKey(ConsoleKey.Escape));
				BeginEscape();
				return;

			case '[':
				BeginSequence(State.Csi, "\u001b[");
				return;

			case 'O':
				BeginSequence(State.Ss3, "\u001bO");
				return;

			case ']':
				_state = State.Osc;
				_stringEsc = false;
				_sequence.Clear();
				return;

			case 'P':
			case 'X':
			case '^':
			case '_':
				_state = State.ControlString;
				_stringEsc = false;
				_sequence.Clear();
				return;

			case '\\':
				// Standalone ST.
				_state = State.Ground;
				_sequence.Clear();
				return;
		}

		if (b >= 0x20 && b <= 0x2F)
		{
			// ESC intermediate(s) followed by a final byte.
			// Consume the whole sequence without getting stuck.
			_sequence.Append((char) b);
			_state = State.EscapeIntermediate;
			return;
		}

		// In an input parser, ESC + ordinary text is Alt+text.
		// Do not interpret ESC c / ESC 7 / ESC 8 as output
		// commands here: that would swallow Alt+c / Alt+7 / Alt+8.
		_state = State.Ground;
		_sequence.Clear();
		FeedGround(b, alt: true);
	}

	private void BeginSequence(State state, string prefix)
	{
		_state = state;
		_sequence.Clear();
		_sequence.Append(prefix);
		_hasIntermediate = false;
	}

	private void FeedEscapeIntermediate(int b)
	{
		if (_sequence.Length >= MaxSequenceLength)
		{
			RejectSequence();
			ProcessByte(b);
			return;
		}

		_sequence.Append((char) b);

		if (b >= 0x20 && b <= 0x2F)
			return;

		// Valid final or malformed byte: either way, recover.
		RejectSequence();
	}

	private void FeedSequence(int b, bool ss3)
	{
		if (_sequence.Length >= MaxSequenceLength)
		{
			RejectSequence();
			ProcessByte(b);
			return;
		}

		_sequence.Append((char) b);

		if (b >= 0x30 && b <= 0x3F && !_hasIntermediate)
			return;

		if (b >= 0x20 && b <= 0x2F)
		{
			_hasIntermediate = true;
			return;
		}

		if (b >= 0x40 && b <= 0x7E)
		{
			string raw = _sequence.ToString();

			// Reset BEFORE dispatch: dispatch may enter Paste
			// or LegacyMouse.
			_sequence.Clear();
			_hasIntermediate = false;
			_state = State.Ground;

			string body = raw.Substring(2, raw.Length - 3);
			char final = (char) b;

			Emit(ss3
				? DispatchSs3(body, final, raw)
				: DispatchCsi(body, final, raw));

			return;
		}

		RejectSequence();
	}

	private void RejectSequence()
	{
		string raw = _sequence.ToString();
		_sequence.Clear();
		_hasIntermediate = false;
		_state = State.Ground;
		Emit(InputEvent.FromUnknown(raw));
	}

	private InputEvent DispatchCsi(
		string body, char final, string raw)
	{
		if (body == "200" && final == '~')
		{
			_paste.Clear();
			_state = State.Paste;
			return InputEvent.None;
		}

		if (body.Length == 0)
		{
			switch (final)
			{
				case 'I':
					return InputEvent.FromFocus(true);

				case 'O':
					return InputEvent.FromFocus(false);

				case 'Z':
					return InputEvent.FromKey(
						ConsoleKey.Tab, shift: true);

				case 'M':
					_legacyMouseCount = 0;
					_state = State.LegacyMouse;
					return InputEvent.None;
			}
		}

		if (body.StartsWith("<", StringComparison.Ordinal))
		{
			if ((final == 'M' || final == 'm') &&
				TryNumbers(body.Substring(1), out int[] mouse) &&
				mouse.Length == 3)
			{
				return DecodeMouse(
					mouse[0], mouse[1], mouse[2],
					sgr: true, release: final == 'm', raw: raw);
			}

			return InputEvent.FromUnknown(raw);
		}

		if (final == 'c' &&
			(body.StartsWith("?", StringComparison.Ordinal) ||
			 body.StartsWith(">", StringComparison.Ordinal) ||
			 body.StartsWith("=", StringComparison.Ordinal)))
		{
			return new InputEvent
			{
				Type = InputEventType.DeviceAttrs,
				ReportData = raw
			};
		}

		bool privateReport =
			body.StartsWith("?", StringComparison.Ordinal);

		string numericBody = privateReport
			? body.Substring(1)
			: body;

		if (!TryNumbers(numericBody, out int[] p))
			return InputEvent.FromUnknown(raw);

		if (final == 'R' &&
			p.Length == 2 &&
			p[0] > 0 &&
			p[1] > 0)
		{
			bool looksLikeModifiedF3 =
				!privateReport &&
				p[0] == 1 &&
				p[1] >= 1 &&
				p[1] <= 16;

			if (privateReport ||
				ExpectCursorPositionReport ||
				!looksLikeModifiedF3)
			{
				ExpectCursorPositionReport = false;
				return InputEvent.FromCursorPos(p[0], p[1]);
			}
		}

		if (privateReport)
		{
			// Ignore private mode set/reset if encountered.
			if (final == 'h' || final == 'l')
				return InputEvent.None;

			return InputEvent.FromUnknown(raw);
		}

		if (final == '~')
		{
			if (p.Length < 1 || p.Length > 2)
				return InputEvent.FromUnknown(raw);

			ConsoleKey key = TildeKey(p[0]);
			int modifier = p.Length == 2 ? p[1] : 1;

			return ModifiedKey(key, modifier, raw);
		}

		ConsoleKey named = LetterKey(final);

		if (named != default)
		{
			if (!TryKeyModifier(p, out int modifier))
				return InputEvent.FromUnknown(raw);

			return ModifiedKey(named, modifier, raw);
		}

		// Output SGR/mode controls are not input events.
		if (final == 'm' || final == 'h' || final == 'l')
			return InputEvent.None;

		return InputEvent.FromUnknown(raw);
	}

	private InputEvent DispatchSs3(
		string body, char final, string raw)
	{
		if (!TryNumbers(body, out int[] p) ||
			!TryKeyModifier(p, out int modifier))
		{
			return InputEvent.FromUnknown(raw);
		}

		ConsoleKey key = LetterKey(final);

		if (key == default)
		{
			key = final switch
			{
				'M' => ConsoleKey.Enter,
				'I' => ConsoleKey.Tab,
				'j' => ConsoleKey.Multiply,
				'k' => ConsoleKey.Add,
				'l' => ConsoleKey.Separator,
				'm' => ConsoleKey.Subtract,
				'n' => ConsoleKey.Decimal,
				'o' => ConsoleKey.Divide,
				>= 'p' and <= 'y' =>
					(ConsoleKey) ((int) ConsoleKey.NumPad0 +
								 final - 'p'),
				_ => default
			};
		}

		return ModifiedKey(key, modifier, raw);
	}

	private static ConsoleKey LetterKey(char final) =>
		final switch
		{
			'A' => ConsoleKey.UpArrow,
			'B' => ConsoleKey.DownArrow,
			'C' => ConsoleKey.RightArrow,
			'D' => ConsoleKey.LeftArrow,
			'E' => ConsoleKey.Clear,
			'H' => ConsoleKey.Home,
			'F' => ConsoleKey.End,
			'P' => ConsoleKey.F1,
			'Q' => ConsoleKey.F2,
			'R' => ConsoleKey.F3,
			'S' => ConsoleKey.F4,
			_ => default
		};

	private static ConsoleKey TildeKey(int number) =>
		number switch
		{
			1 or 7 => ConsoleKey.Home,
			2 => ConsoleKey.Insert,
			3 => ConsoleKey.Delete,
			4 or 8 => ConsoleKey.End,
			5 => ConsoleKey.PageUp,
			6 => ConsoleKey.PageDown,

			11 => ConsoleKey.F1,
			12 => ConsoleKey.F2,
			13 => ConsoleKey.F3,
			14 => ConsoleKey.F4,
			15 => ConsoleKey.F5,
			17 => ConsoleKey.F6,
			18 => ConsoleKey.F7,
			19 => ConsoleKey.F8,
			20 => ConsoleKey.F9,
			21 => ConsoleKey.F10,
			23 => ConsoleKey.F11,
			24 => ConsoleKey.F12,
			25 => ConsoleKey.F13,
			26 => ConsoleKey.F14,
			28 => ConsoleKey.F15,
			29 => ConsoleKey.F16,
			31 => ConsoleKey.F17,
			32 => ConsoleKey.F18,
			33 => ConsoleKey.F19,
			34 => ConsoleKey.F20,

			_ => default
		};

	private static bool TryKeyModifier(int[] p, out int modifier)
	{
		modifier = 1;

		if (p.Length == 0)
			return true;

		if (p.Length == 1 && p[0] == 1)
			return true;

		if (p.Length == 2 && p[0] == 1)
		{
			modifier = p[1];
			return modifier >= 1 && modifier <= 16;
		}

		return false;
	}

	private static InputEvent ModifiedKey(
		ConsoleKey key, int modifier, string raw)
	{
		if (key == default || modifier < 1 || modifier > 16)
			return InputEvent.FromUnknown(raw);

		int bits = modifier - 1;

		InputEvent evt = InputEvent.FromKey(
			key,
			shift: (bits & 1) != 0,
			alt: (bits & 2) != 0,
			ctrl: (bits & 4) != 0);

		evt.Meta = (bits & 8) != 0;
		return evt;
	}

	private static bool TryNumbers(string body, out int[] values)
	{
		if (body.Length == 0)
		{
			values = Array.Empty<int>();
			return true;
		}

		string[] parts = body.Split(';');
		values = new int[parts.Length];

		for (int i = 0; i < parts.Length; i++)
		{
			// Omitted parameters use zero here. Individual
			// dispatchers decide whether zero is meaningful.
			if (parts[i].Length == 0)
				continue;

			if (!int.TryParse(
					parts[i],
					NumberStyles.None,
					CultureInfo.InvariantCulture,
					out values[i]))
			{
				return false;
			}
		}

		return true;
	}

	private void FeedPaste(int b)
	{
		_paste.Add((byte) b);

		int markerStart = _paste.Count - PasteEnd.Length;

		if (markerStart >= 0)
		{
			bool matches = true;

			for (int i = 0; i < PasteEnd.Length; i++)
			{
				if (_paste[markerStart + i] != (byte) PasteEnd[i])
				{
					matches = false;
					break;
				}
			}

			if (matches)
			{
				if (markerStart > _maxPasteBytes)
					ThrowPasteTooLarge();

				byte[] bytes = _paste.ToArray();
				string text = Encoding.UTF8.GetString(
					bytes, 0, markerStart);

				_paste.Clear();
				_state = State.Ground;

				Emit(InputEvent.FromPaste(text));
				return;
			}
		}

		// Allow room for a partially received closing marker.
		if (_paste.Count > _maxPasteBytes + PasteEnd.Length)
			ThrowPasteTooLarge();
	}

	private void ThrowPasteTooLarge()
	{
		Reset();
		throw new InvalidOperationException(
			"Bracketed paste exceeded the configured byte limit.");
	}

	private void FeedLegacyMouse(int b)
	{
		_legacyMouse[_legacyMouseCount++] = (byte) b;

		if (_legacyMouseCount < 3)
			return;

		_legacyMouseCount = 0;
		_state = State.Ground;

		int button = _legacyMouse[0] - 32;
		int x = _legacyMouse[1] - 32;
		int y = _legacyMouse[2] - 32;

		string raw = "\u001b[M" +
			(char) _legacyMouse[0] +
			(char) _legacyMouse[1] +
			(char) _legacyMouse[2];

		Emit(DecodeMouse(
			button, x, y,
			sgr: false, release: false, raw: raw));
	}

	private static InputEvent DecodeMouse(
		int code, int x, int y,
		bool sgr, bool release, string raw)
	{
		if (code < 0 || code > 255 || x < 1 || y < 1)
			return InputEvent.FromUnknown(raw);

		int low = code & 3;
		bool motion = (code & 32) != 0;
		bool wheel = (code & 64) != 0;
		bool extended = (code & 128) != 0;

		if (wheel && extended)
			return InputEvent.FromUnknown(raw);

		MouseAction action;
		int button;

		if (wheel)
		{
			if (release || motion)
				return InputEvent.FromUnknown(raw);

			button = 64 + low;
			action = low switch
			{
				0 => MouseAction.ScrollUp,
				1 => MouseAction.ScrollDown,
				2 => MouseAction.ScrollLeft,
				_ => MouseAction.ScrollRight
			};
		}
		else
		{
			button = extended ? 128 + low : low;

			if (motion)
			{
				if (release)
					return InputEvent.FromUnknown(raw);

				action = MouseAction.Move;

				if (!extended && low == 3)
					button = -1;
			}
			else if (sgr)
			{
				// SGR identifies release using the final 'm',
				// not by setting a button-code bit.
				if (!extended && low == 3)
					return InputEvent.FromUnknown(raw);

				action = release
					? MouseAction.Release
					: MouseAction.Press;
			}
			else if (!extended && low == 3)
			{
				// Legacy encoding does not identify which
				// button was released.
				action = MouseAction.Release;
				button = -1;
			}
			else
			{
				action = MouseAction.Press;
			}
		}

		InputEvent evt =
			InputEvent.FromMouse(x, y, (MouseButton) button, action);

		evt.Shift = (code & 4) != 0;
		evt.Alt = (code & 8) != 0;
		evt.Ctrl = (code & 16) != 0;

		return evt;
	}

	private void FeedControlString(int b)
	{
		// OSC accepts BEL or ST. DCS/APC/PM/SOS require ST.
		bool terminated =
			(_state == State.Osc && b == 0x07) ||
			(_stringEsc && b == '\\') ||
			b == 0x18 ||
			b == 0x1A;

		if (terminated)
		{
			_state = State.Ground;
			_stringEsc = false;
			return;
		}

		// Keep ESC pending only for the immediately following byte.
		_stringEsc = b == Esc;
	}
}