using System.Text;
using System.Diagnostics;

using Cosmo;

namespace Hv2.Widgets;
using Input;

public class ScrollableMenu : Widget
{
	public int X { get; set; }
	public int Y { get; set; }
	
	public int Height { get; set; }
	
	// Called whenever the user selects an action
	public Action<int, string> OnSubmit;

	private Task<Maybe<MenuOption>> SubmitTask = null;
	private MenuOption SubmitResult = null;

	public bool EnableSearching { get; set; }
	
	private int ScrollY = 0; // Index that tracks where in the menu we have scrolled to
	private int ScrollYMax => Options.Count <= Height ? 0 : Options.Count - Height;
	
	private List<MenuOption> Options;
	
	public MenuOption this[int Index]
	{
		get
		{
			if (!IsValidIndex(Index))
				return null;

			return Options[Index];
		}

		set
		{
			if (!IsValidIndex(Index))
				return;

			Options[Index] = value;
		}
	}

	public int OptionCount => Options.Count;

	public MenuStyle SelectedOptionStyle { get; set; }
	public Alignment TextAlignment { get; set; }

	/// <summary>
	/// Determines if the options will always be drawn styled regardless of if the menu is focused
	/// </summary>
	public bool DoStyle { get; set; }

	public int SelectedOption { get; internal set; }
	
	/// <summary>
	/// Called whenever the user selects an option with the arrow keys. Receives current index and option text.
	/// </summary>
	public Action<int, string> OnSelectionChange { get; set; }
	
	public ScrollableMenu(int X, int Y, int Height)
	{
		this.X = X;
		this.Y = Y;
		this.Height = Height;
		
		SelectedOption = 0;

		EnableSearching = false;

		DoStyle = true;
		SelectedOptionStyle = MenuStyle.Highlighted;

		Options = new();
	}

	public void SetOptionList(List<MenuOption> Options)
	{
		this.Options.Clear();
		this.Options = Options;
	}

    public override void OnFocused() => DoStyle = true;
    public override void OnDefocused() => DoStyle = false;

    public override void Draw(RendererBase r)
	{
		switch (TextAlignment)
		{
			case Alignment.Center:
				DrawCenterAligned(r);
				break;

			default:
			case Alignment.Left:
				DrawLeftAligned(r);
				break;
		}
		
		if (Height == 1)
		{
			if (AtTop)
				r.WriteAt(X, Y, "↓");
			else if (AtBottom)
				r.WriteAt(X, Y, "↑");
			else
				r.WriteAt(X, Y, "↕");

			return;
		}

		// Fancy ass unicode arrows ↑ ↓
		if (!AtTop)
		{
			//	RenderContext.VTSetCursorPosition(State.X, State.Y);
			//	RenderContext.VTDrawChar('↑');
			
			r.WriteAt(X, Y, "↑");
		}
		
		if (!AtBottom)
		{
			//	RenderContext.VTSetCursorPosition(State.X, State.Y + State.Height - 1);
			//	RenderContext.VTDrawChar('↓');
			
			r.WriteAt(X, Y + Height - 1, "↓");
		}
	}

	private bool ShouldCancelGetResult = false;

	public async Task<Maybe<MenuOption>> GetResultAsync()
    {
		if (SubmitTask is not null)
			return Maybe<MenuOption>.Fail();

		SubmitTask = Task.Run(delegate
        {
			while (SubmitResult is null)
			{
				if (ShouldCancelGetResult)
				{
					ShouldCancelGetResult = false;
					SubmitResult = null;
					SubmitTask = null;
					return Maybe<MenuOption>.Fail();
				}

				Thread.Sleep(50);
			}

            var temp = SubmitResult;

            SubmitResult = null;
            SubmitTask = null;

			return Maybe<MenuOption>.Success(temp);
        });

		return await SubmitTask;
	}
	
	void DrawLeftAligned(RendererBase r)
		{
			int CurrentYOff = 0;
			int DrawCount = Options.Count > Height ? Height : Options.Count;
			
			for (int i = ScrollY; i < ScrollY + DrawCount; i++)
			{
				if (i == SelectedOption && DoStyle)
					DrawStyledOption(X + 1, Y + CurrentYOff, Options[i], r);
				else
					r.WriteAt(X + 1, Y + CurrentYOff, Options[i].Text, Options[i].TextForeground, Options[i].TextBackground, Style.None);
				
				CurrentYOff++;
			}
		}

	void DrawCenterAligned(RendererBase r)
	{
		int CurrentYOff = 0;
		int LongestOptionLength = Options.Max(op => op.Text.Length);
		int DrawCount = Options.Count > Height ? Height : Options.Count;

		for (int i = ScrollY; i < ScrollY + DrawCount; i++)
		{
			int CurrentX = X + (LongestOptionLength / 2) - (Options[i].Text.Length / 2) + 1;

			if (i == SelectedOption && DoStyle)
				DrawStyledOption(CurrentX, Y + CurrentYOff, Options[i], r);
			else
				r.WriteAt(CurrentX, Y + CurrentYOff, Options[i].Text, Options[i].TextForeground, Options[i].TextBackground, Style.None);
				
			CurrentYOff++;
		}
	}

	void DrawStyledOption(int X, int Y, MenuOption Option, RendererBase r)
	{
		switch (SelectedOptionStyle)
		{
			case MenuStyle.Arrow:
				{
					//	RenderContext.VTSetCursorPosition(X, Y);
					//	RenderContext.VTEnterColorContext(Option.TextForeground, Option.TextBackground, delegate ()
					//	{
					//		RenderContext.VTDrawText(Option.Text);
					//		RenderContext.VTDrawChar(' ');
					//		RenderContext.VTDrawChar('<');
					//	});
						
					r.WriteAt(X, Y, $"{Option.Text} <", Option.TextForeground, Option.TextBackground, Style.None);
					break;
				}

			case MenuStyle.Highlighted:
				{
					//	RenderContext.VTSetCursorPosition(X, Y);
					//	RenderContext.VTInvert();
					//	RenderContext.VTDrawText(Option.Text);
					//	RenderContext.VTRevert();
						
					r.WriteAt(X, Y, Option.Text, Option.TextForeground, Option.TextBackground, Style.Inverted);
					break;
				}
		}
	}
	
	public override void OnInput(InputEvent evt)
	{
		if (evt.Type != InputEventType.Key)
			return;

		switch (evt.Key)
		{
			case ConsoleKey.UpArrow:
				if (SelectedOption == 0)
				{
					SelectedOption = Options.Count - 1;
					ScrollY = ScrollYMax;
				}
				else
				{
					SelectedOption--;
					
					if (SelectedOption < ScrollY)
						ScrollY = SelectedOption;
				}
				
				if (OnSelectionChange is not null)
					OnSelectionChange(SelectedOption, this[SelectedOption].Text);
				break;

			case ConsoleKey.DownArrow:
				if (SelectedOption == Options.Count - 1)
				{
					SelectedOption = 0;
					ScrollY = 0;
				}
				else
				{
					SelectedOption++;
					
					if (SelectedOption - ScrollY > Height - 1)
						ScrollY++;
				}
				
				if (OnSelectionChange is not null)
					OnSelectionChange(SelectedOption, this[SelectedOption].Text);
				break;
			
			case ConsoleKey.Enter:
				this[SelectedOption].Action();

				if (OnSubmit is not null) OnSubmit(SelectedOption, this[SelectedOption].Text);
				if (SubmitTask is not null) SubmitResult = this[SelectedOption];
				break;

			case ConsoleKey.Escape:
				CancelGetResultTask();
				break;

			case ConsoleKey.Backspace:
				Buffer.Clear();
				CurrentBufferIndex = 0;
				break;

            default:
				if (!EnableSearching)
					break;

                char c = evt.Char;

                if (!(char.IsLetterOrDigit(c) || char.IsPunctuation(c) || char.IsWhiteSpace(c) || char.IsSymbol(c)))
                    break;

				if (Stopwatch.GetElapsedTime(SearchTimestamp) > TimeSpan.FromSeconds(1))
				{
					SearchTimestamp = default;
					Buffer.Clear();
					CurrentBufferIndex = 0;
				}

				SearchTimestamp = Stopwatch.GetTimestamp();

                Buffer.Insert(CurrentBufferIndex, c);
                CurrentBufferIndex++;

				// Select closest matching option
				var best = FuzzySharp.Process.ExtractOne(Buffer.ToString(), Options.Select(s => s.Text));
				SelectedOption = best.Index;
				ScrollY = Math.Min(SelectedOption, ScrollYMax);
				break;
        }
	}

	public void CancelGetResultTask()
	{
		if (SubmitTask is not null) ShouldCancelGetResult = true;
	}

	private long SearchTimestamp = 0;
	private StringBuilder Buffer = new();
	private int CurrentBufferIndex = 0;

	private bool IsValidIndex(int Index) => Index >= 0 && Index < Options.Count;
	
	private bool AtTop => ScrollY == 0;
	
	private bool AtBottom => ScrollY == ScrollYMax;
	
	public void AddOption(string Option, Action Action) => AddOption(Option, Action, Color24.White, Color24.Black);
	
	public void AddOption(string Option, Action Action, Color24 Foreground, Color24 Background)
	{
		if (Option is null || Action is null)
			return;

		var NewOption = new MenuOption()
		{
			Index = Options.Count,
			
			Text = Option,
			Action = Action,
			
			TextForeground = Foreground,
			TextBackground = Background
		};

		Options.Add(NewOption);
	}

	public void RemoveAllOptions()
	{
		SelectedOption = 0;
		ScrollY = 0;
		Options.Clear();
	}

	public void CenterTo(ConsoleDimensions d, int XOff = 0, int YOff = 0)
	{
		if (Options.Count == 0)
			return;

		int LongestOptionLength = Options.Max(op => op.Text.Length);

		X = d.HorizontalCenter - (LongestOptionLength / 2) + XOff;
		Y = d.VerticalCenter - (int) Math.Ceiling( OptionCount / 2.0f ) + YOff;

		if (X < 0)
			X = 0;

		if (Y < 0)
			Y = 0;
	}
	
}
