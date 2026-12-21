using System.Text;
using System.Text.RegularExpressions;
using System.Diagnostics;

using Cosmo;

namespace Hv2.Widgets;

using Input;

public enum InputFilter
{
	None,
	Numerics,
	NumericsWithDots,
	NumericsWithSingleDot,
}

public partial class InputField : Widget
{
	public int X { get; set; } = 0;
	public int Y { get; set; } = 0;

	public int Width { get; set; } = 30;

	public string Prompt { get; set; } = string.Empty;

	public string EmptyMessage { get; set; } = string.Empty;
	public Color24 EmptyMessageForeground { get; set; } = new Color24(138, 138, 138); // Equivalent color to "Argent" from Haven Gen. 1
	public Color24 EmptyMessageBackground { get; set; } = Color24.Black;

	public bool ClearOnSubmit { get; set; } = false;

	public int CursorX => (X + Prompt.Length + CurrentBufferIndex) % Width;
	public int CursorY => ((X + Prompt.Length + CurrentBufferIndex) / Width) + Y;

	public bool CursorVisible { get; set; } = true;

	public int CursorBlinkIntervalMs { get; set; } = 500;

	public Color24 CursorForeground { get; set; } = Color24.Black;
	public Color24 CursorBackground { get; set; } = Color24.White;

	public bool HistoryEnabled { get; set; } = true;
	public List<Rune[]> History { get; set; } = [];
	public int CurrentHistoryIndex { get; private set; } = 0;

	public bool HighlightingEnabled { get; set; } = false;
	public Action<IEnumerable<Token>> OnHighlight { get; set; }

	public Func<Token, IEnumerable<Token>, IEnumerable<string>> OnRetrieveSuggestions { get; set; }

	public InputFilter Filter { get; set; } = InputFilter.None;

	public int BufferLength => Buffer.Count;

	public Action<string> OnInputReady { get; set; }
	public Func<string, bool> OnCharInput { get; set; }

	#region Non-Public Members
	internal List<Rune> Buffer = new();
	private int CurrentBufferIndex = 0;

	private readonly List<Token> CurrentTokens = [];
	private readonly List<Token> TempTokens = [];

	private readonly List<int> SnapPoints = [];

	private bool InAutoCompleteMode = false;
	private bool InHistoryMode = false;

	private string[] AutoCompleteSuggestions;
	private int CurrentCompletionsIndex = 0;

	private string BufferBackup;

	[GeneratedRegex("\"(.*?)\"|([\\S]*)", RegexOptions.IgnoreCase)]
	private static partial Regex TokenizerRegex();

	private readonly Stopwatch CursorTimer = new();
	private bool InternalDrawCursor = true;
	#endregion

	public InputField()
	{
		CursorTimer.Start();

		// Spin up the cursor draw task
		Task.Run(delegate
		{
			while (this is not null)
			{
				while (CursorTimer.ElapsedMilliseconds < CursorBlinkIntervalMs)
					Thread.Sleep(1);

				InternalDrawCursor = !InternalDrawCursor;
				CursorTimer.Restart();
			}
		});
	}

	public void EnsureCursorVisible()
	{
		InternalDrawCursor = true;
		CursorTimer.Restart();
	}

    public override void OnFocused()
    {
		CursorVisible = true;
    }

    public override void OnDefocused()
    {
		CursorVisible = false;
    }

    public override void Draw(RendererBase r)
	{
		r.WriteAt(X, Y, Prompt);

		if (Buffer.Count == 0 && EmptyMessage is not null && EmptyMessage.Length > 0)
			r.WriteAt(X + Prompt.Length, Y, EmptyMessage, EmptyMessageForeground, EmptyMessageBackground, Style.None);

		//	// Draw buffer using tokens from tokenizer
		//	foreach (var Token in CurrentTokens)
		//	{
		//		var (TokenX, TokenY) = Hv2App.GetCoordsFromOffsetEx(r, X + Prompt.Length, Y, Token.StartIndex);
		//		r.WriteAt(TokenX, TokenY, Token.RawContent, Token.HighlightForeground, Token.HighlightBackground, Style.None);
		//	}

		for (int i = 0; i < Buffer.Count; i++)
			r.WriteAt(X + Prompt.Length + i, Y, Buffer[i]);

		if (CursorVisible && InternalDrawCursor)
		{
			if (Buffer.Count > 0 && CurrentBufferIndex != Buffer.Count)
				r.WriteAt(CursorX, CursorY, $"{Buffer[CurrentBufferIndex]}", CursorForeground, CursorBackground, Style.None);
			else if (Buffer.Count == 0 && EmptyMessage is not null && EmptyMessage.Length > 0)
				r.WriteAt(CursorX, CursorY, (Rune) EmptyMessage[0], CursorForeground, CursorBackground, Style.None);
			else
				r.WriteAt(CursorX, CursorY, (Rune) ' ', CursorForeground, CursorBackground, Style.None);
		}
	}

	public override void OnInput(InputEvent evt)
	{
		if (evt.Type != InputEventType.Key && evt.Type != InputEventType.Char)
			return;

		if (evt.Key != ConsoleKey.Tab)
			InAutoCompleteMode = false;

		if (evt.Key != ConsoleKey.UpArrow && evt.Key != ConsoleKey.DownArrow)
		{
			InHistoryMode = false;
			CurrentHistoryIndex = 0;
		}

		// If any key is pressed, ensure cursor visibility and restart the cursor timer
		InternalDrawCursor = true;
		CursorTimer.Restart();

		bool RaiseInputEvent = false;

		switch (evt.Key)
		{
			case ConsoleKey.Tab:
				var SelectedToken = CurrentTokens.FirstOrDefault(t => t.Selected);

				// If there is no currently selected token, break
				if (SelectedToken is null)
				{
					CurrentCompletionsIndex = 0;
					InAutoCompleteMode = false;
					break;
				}

				int Index = CurrentTokens.IndexOf(SelectedToken);

				// If token is not found in list (for whatever reason), break
				if (Index == -1)
				{
					CurrentCompletionsIndex = 0;
					InAutoCompleteMode = false;
					break;
				}

				// If suggestions handler is null, break
				if (OnRetrieveSuggestions is null)
				{
					CurrentCompletionsIndex = 0;
					InAutoCompleteMode = false;
					break;
				}

				// This is ugly, I know
				void SetCurrentToken(string NewTokenContent, bool InsertQuotes)
				{
					if (SelectedToken.Quoted)
					{
						Buffer.RemoveRange(SelectedToken.StartIndex, SelectedToken.Content.GetRuneCount() + 2);
						//Buffer.Remove(SelectedToken.StartIndex, SelectedToken.Content.Length + 2);

						if (InsertQuotes)
						{
							var Runes = $"\"{NewTokenContent}\"".EnumerateRunes();

							foreach (var r in Runes)
								Buffer.Add(r);

							//Buffer.Insert(SelectedToken.StartIndex, $"\"{NewTokenContent}\"");
							CurrentBufferIndex = SelectedToken.StartIndex + Runes.Count() + 2;
						}
						else
						{
							var Runes = NewTokenContent.EnumerateRunes();

							foreach (var r in Runes)
								Buffer.Add(r);

							//Buffer.Insert(SelectedToken.StartIndex, NewTokenContent);
							CurrentBufferIndex = SelectedToken.StartIndex + Runes.Count();
						}

					}
					else
					{
						Buffer.RemoveRange(SelectedToken.StartIndex, SelectedToken.Content.GetRuneCount());

						if (InsertQuotes)
						{
							var Runes = $"\"{NewTokenContent}\"".EnumerateRunes();

							foreach (var r in Runes)
								Buffer.Add(r);

							//Buffer.Insert(SelectedToken.StartIndex, $"\"{NewTokenContent}\"");
							CurrentBufferIndex = SelectedToken.StartIndex + Runes.Count() + 2;
						}
						else
						{
							var Runes = NewTokenContent.EnumerateRunes();

							foreach (var r in Runes)
								Buffer.Add(r);

							//Buffer.Insert(SelectedToken.StartIndex, NewTokenContent);
							CurrentBufferIndex = SelectedToken.StartIndex + Runes.Count();
						}
					}
				}

				if (!InAutoCompleteMode)
				{
					CurrentCompletionsIndex = 0;
					InAutoCompleteMode = true;

					var temp = OnRetrieveSuggestions(SelectedToken, CurrentTokens)?.ToArray();

					// If the caller returned null (for whatever reason) or the returned container did not have any elements
					if (temp is null || temp.Length == 0)
					{
						CurrentCompletionsIndex = 0;
						InAutoCompleteMode = false;
						break;
					}

					AutoCompleteSuggestions = temp;
				}
				else
				{
					if (CurrentCompletionsIndex == AutoCompleteSuggestions.Length - 1)
						CurrentCompletionsIndex = 0;
					else
						CurrentCompletionsIndex++;
				}

				SetCurrentToken(AutoCompleteSuggestions[CurrentCompletionsIndex], AutoCompleteSuggestions[CurrentCompletionsIndex].Contains(' '));
				break;

			case ConsoleKey.UpArrow:
				if (History.Count == 0)
					break;

				if (!InHistoryMode)
				{
					BufferBackup = Buffer.ToString();
					InHistoryMode = true;

					if (History.Count > 0)
						CurrentHistoryIndex = History.Count - 1;
				}
				else
				{
					if (History.Count > 0)
						CurrentHistoryIndex = DecrementInRange(CurrentHistoryIndex, -1, History.Count - 1);
					else
						break;
				}

				if (CurrentHistoryIndex == -1)
				{
					Buffer.Clear();
					Buffer.AddRange(BufferBackup.EnumerateRunes());

					if (Buffer.Count == 0)
						CurrentBufferIndex = 0;
					else
						CurrentBufferIndex = Buffer.Count;

					InHistoryMode = false;
				}
				else
				{
					Buffer.Clear();
					Buffer.AddRange(History[CurrentHistoryIndex]);
					CurrentBufferIndex = Buffer.Count;
				}
				break;

			case ConsoleKey.DownArrow:
				if (History.Count == 0)
					break;

				if (!InHistoryMode)
				{
					BufferBackup = Buffer.ToString();
					InHistoryMode = true;

					CurrentHistoryIndex = 0;
				}
				else
				{
					if (History.Count > 0)
						CurrentHistoryIndex = IncrementInRange(CurrentHistoryIndex, -1, History.Count - 1);
					else
						break;
				}

				if (CurrentHistoryIndex == -1)
				{
					Buffer.Clear();
					Buffer.AddRange(BufferBackup.EnumerateRunes());

					if (Buffer.Count == 0)
						CurrentBufferIndex = 0;
					else
						CurrentBufferIndex = Buffer.Count;

					InHistoryMode = false;
				}
				else
				{
					Buffer.Clear();
					Buffer.AddRange(History[CurrentHistoryIndex]);
					CurrentBufferIndex = Buffer.Count;
				}
				break;

			case ConsoleKey.LeftArrow:
				if (evt.Ctrl)
				{
					var ValidSnapPoints = SnapPoints.Where(p => p < CurrentBufferIndex);

					if (ValidSnapPoints.Any())
					{
						CurrentBufferIndex = ValidSnapPoints.Last();
						break;
					}
					else
						break;
				}

				CursorLeft();
				break;

			case ConsoleKey.RightArrow:
				if (evt.Ctrl)
				{
					var ValidSnapPoints = SnapPoints.Where(p => p > CurrentBufferIndex);

					if (ValidSnapPoints.Any())
					{
						CurrentBufferIndex = ValidSnapPoints.First();
						break;
					}
					else
						break;
				}

				CursorRight();
				break;

			case ConsoleKey.Delete:
				if (evt.Ctrl)
				{
					Clear();
					break;
				}

				InverseBackspace();
				break;

			case ConsoleKey.Backspace:
				Backspace();
				break;

			case ConsoleKey.Home:
				CursorToStart();
				break;

			case ConsoleKey.End:
				CursorToEnd();
				break;

			case ConsoleKey.Escape:
                if (ReadLineTask is not null) CancelGetResult = true;
                break;

			case ConsoleKey.Enter:
				RaiseInputEvent = true;
				break;

			default:
				foreach (var r in evt.Text.EnumerateRunes())
				{
					InsertChar(r);

					// Just padding to give emojis some breathing room
					if (r.Utf16SequenceLength == 2)
						InsertChar((Rune) ' ');
				}
				break;
		}

		if (OnCharInput is not null && OnCharInput(string.Concat(Buffer)))
			RaiseInputEvent = true;

		if (RaiseInputEvent)
		{
			string Result = string.Concat(Buffer);

			OnInputReady?.Invoke(Result);

			if (ReadLineTask is not null)
				ReadLineResult = Result;

			if (Result.Length > 0 && HistoryEnabled)
				History.Add([.. Buffer]);

			if (ClearOnSubmit)
			{
				Buffer.Clear();
				CurrentBufferIndex = 0;
			}
		}

		// Clear current tokens list
		//CurrentTokens.Clear();

		// Clear cursor snap point list (Makes CTRL+LeftArrow/CTRL+RightArrow behavior work)
		//SnapPoints.Clear();

		/*
		// Tokenize buffer
		var tokens = Tokenize(string.Concat(Buffer));

		// Determine currently selected token
		for (int i = 0; i < tokens.Length; i++)
		{
			Token CurrentToken = tokens[i];

			int Offset = 0;

			if (CurrentToken.Quoted)
			{
				bool IsTokenImmediatelyAfter = tokens.FirstOrDefault(t => t.StartIndex == CurrentToken.StartIndex + CurrentToken.Content.Length + 2) is not null;

				Offset = IsTokenImmediatelyAfter ? 2 : 3;
			}
			else
			{
				Offset = 1;
			}

			if (CurrentBufferIndex >= CurrentToken.StartIndex && CurrentBufferIndex < CurrentToken.StartIndex + CurrentToken.Content.Length + Offset)
				CurrentToken.Selected = true;

			CurrentTokens.Add(CurrentToken);

			// Add a cursor snap point at the start and end of this token
			SnapPoints.Add(CurrentToken.StartIndex);
			SnapPoints.Add(CurrentToken.StartIndex + CurrentToken.FullLength - 1);
		}

		// Add a cursor snap point at the end of the buffer
		SnapPoints.Add(Buffer.Count);

		// Perform syntax highlighting via user-set rules if enabled
		if (HighlightingEnabled && OnHighlight is not null)
			OnHighlight(CurrentTokens);
		*/
	}

	private void InsertChar(Rune r)
	{
		bool Valid = false;

		switch (Filter)
		{
			case InputFilter.None:
				Valid = Rune.IsLetterOrDigit(r) || Rune.IsPunctuation(r) || Rune.IsWhiteSpace(r) || Rune.IsSymbol(r);
				break;

			case InputFilter.Numerics:
				Valid = Rune.IsDigit(r);
				break;

			case InputFilter.NumericsWithDots:
				Valid = Rune.IsDigit(r) || r == (Rune) '.';
				break;

			case InputFilter.NumericsWithSingleDot:
				if (Buffer.ToString().Contains('.'))
					Valid = Rune.IsDigit(r);
				else
					Valid = Rune.IsDigit(r) || r == (Rune) '.';

				break;
		}

		if (!Valid)
			return;

		Buffer.Insert(CurrentBufferIndex, r);
		CurrentBufferIndex++;
	}

	private Task<string> ReadLineTask = null;
	private string ReadLineResult = string.Empty;

	private bool CancelGetResult = false;

	public async Task<string> ReadLineAsync()
	{
		// Only allows one thread to wait at a time for a result
		// All other threads will immediately get an empty string if another thread is waiting
		if (ReadLineTask is not null)
			return string.Empty;

		ReadLineTask = Task.Run(delegate
		{
			// Simply check 20 times a second for a result to come in
			while (ReadLineResult == string.Empty)
			{
                if (CancelGetResult)
                {
                    CancelGetResult = false;
					ReadLineResult = string.Empty;
                    ReadLineTask = null;
                    return null;
                }

                Thread.Sleep(50);
			}

			var temp = ReadLineResult;

			// Reset state
			ReadLineResult = string.Empty;
			ReadLineTask = null;

            return temp;
		});

		return await ReadLineTask;
	}

	public void Clear()
	{
		Buffer.Clear();
		CurrentBufferIndex = 0;
		CurrentTokens.Clear();
		SnapPoints.Clear();
	}

	private Token[] Tokenize(string Buffer)
	{
		TempTokens.Clear();

		foreach (Match m in TokenizerRegex().Matches(Buffer).Cast<Match>())
		{
			if (m.Value.Length == 0)
				continue;

			TempTokens.Add(new()
			{
				StartIndex = m.Index,
				Content = m.Value.Trim('\"'),
				RawContent = m.Value,

				Quoted = m.Value.StartsWith('\"') && m.Value.EndsWith('\"'),

				HighlightForeground = Color24.White,
				HighlightBackground = Color24.Black
			});
		}

		return [.. TempTokens];
	}

	private void CursorToStart()
	{
		CurrentBufferIndex = 0;
	}

	private void CursorToEnd()
	{
		CurrentBufferIndex = Buffer.Count;
	}

	private void CursorLeft()
	{
		if (CurrentBufferIndex == 0)
			return;

		CurrentBufferIndex--;
	}

	private void CursorRight()
	{
		if (CurrentBufferIndex == Buffer.Count)
			return;

		CurrentBufferIndex++;
	}

	private void InverseBackspace()
	{
		if (CurrentBufferIndex == Buffer.Count)
			return;

		Buffer.RemoveAt(CurrentBufferIndex);
	}

	private void Backspace(bool Force = false)
	{
		if (!Force)
			if (CurrentBufferIndex == 0)
				return;

		// Remove 1 character starting at the current buffer index
		Buffer.RemoveAt(CurrentBufferIndex - 1);
		CursorLeft();
	}

	private static int IncrementInRange(int Value, int LowerBound, int UpperBound)
	{
		if (Value < UpperBound)
			return Value + 1;
		else
			return LowerBound;
	}

	private static int DecrementInRange(int Value, int LowerBound, int UpperBound)
	{
		if (Value > LowerBound)
			return Value - 1;
		else
			return UpperBound;
	}
}

public static class StringExtensions
{
	public static int GetRuneCount(this string str) => str.EnumerateRunes().Count();
}