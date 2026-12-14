using System.Diagnostics;

using Cosmo;

namespace Hv2;
using Input;
using System.IO.Pipelines;
using System.Threading.Channels;

public partial class Hv2App
{
	public int Width => Renderer.Width;
	public int Height => Renderer.Height;

	public readonly Renderer Renderer;
	private readonly Dictionary<string, Layer> Layers = [];
	private readonly Layer[] ActiveLayers = [];

	public Widget FocusedWidget
	{
		get;

		set
		{
			if (field is not null)
				field.OnDefocused();

			field = value;

			if (value is not null)
				field.OnFocused();
		}
	}

	public readonly Dictionary<InputEvent, Func<InputEvent, bool>> GlobalKeyActions = [];
	public readonly List<Func<InputEvent, bool>> InputHooks = [];

	private bool Running = false;

	private readonly System.Timers.Timer FPSIntervalTimer;

	private int CurrentFPS;
	public int LastFPS { get; private set; }

    /// <summary>
    /// <para>Sleeps for the value specified in FrameLimiterMs after each mainloop iteration</para>
    /// </summary>
	public bool FrameRateLimiterEnabled { get; set; }

	public TimeSpan MainLoopElapsed { get; private set; }			// Measures MainLoop execution time
	public TimeSpan FrameRateLimiterElapsed { get; private set; }    // Measures time spent sleeping (if FrameRateLimiter is enabled)

	public delegate void InputDelegate(out byte[] Buffer);
	private readonly InputDelegate InputFunc;

	private Hv2App(int LayerCount, bool IsInteractive, int Width, int Height, InputDelegate InputDelegate, Renderer.OutputDelegate OutputDelegate)
	{
		this.IsInteractive = IsInteractive;

		if (IsInteractive)
		{
			TerminalSession = VTTerminalSession.Open();

			Console.InputEncoding = System.Text.Encoding.UTF8;
			Console.OutputEncoding = System.Text.Encoding.UTF8;

			InputFunc = ReadFromStdin;

			Console.CursorVisible = false;
			Renderer = new(Console.WindowWidth, Console.WindowHeight);
		}
		else
		{
			InputFunc = InputDelegate;
			Renderer = new(Width, Height, OutputDelegate);
		}

		InputParser = new(16 * 1024 * 1024);

		GlobalKeyActions = [];
		InputHooks = [];

		ActiveLayers = new Layer[LayerCount];

		Hv2Worker = new(Hv2WorkerProc)
		{
			Name = "Hv2 Worker",
			IsBackground = true
		};

		FPSIntervalTimer = new() { Interval = 1000 };
		FPSIntervalTimer.Elapsed += (obj, args) =>
		{
			LastFPS = CurrentFPS;
			CurrentFPS = 0;
		};

		LastFPS = 0;
		CurrentFPS = 0;

		//	// Enable VT processing manually on Windows (just in case we are running on an old version)
        //	if (OperatingSystem.IsWindows())
        //	{
        //	    IntPtr hOut = k32GetStdHandle(-11);
		//	
        //	    k32GetConsoleMode(hOut, out uint mode);
        //	    mode |= 4;
        //	    k32SetConsoleMode(hOut, mode);
        //	}
	}

	public static Hv2App CreateInteractive(int LayerCount = 3)
		=> new(LayerCount, true, Console.WindowWidth, Console.WindowHeight, null, null);

	public static Hv2App CreateHeadless(int Width, int Height, InputDelegate InputDelegate, Renderer.OutputDelegate OutputDelegate, int LayerCount = 3)
		=> new(LayerCount, false, Width, Height, InputDelegate, OutputDelegate);

	private void ReadFromStdin(out byte[] Buffer)
	{
		Span<byte> buf = stackalloc byte[4096];
		int read = Console.OpenStandardInput().Read(buf);

		if (read == 0)
		{
			Buffer = null;
			return;
		}

		Buffer = new byte[read];
		buf[..read].CopyTo(Buffer);
	}

	public void Resize(int NewWidth, int NewHeight)
	{
		if (IsInteractive)
			throw new Exception("Cannot manually resize when running in an interactive session");

		Renderer.Resize(NewWidth, NewHeight);
	}

	/// <summary>
	/// 
	/// </summary>
	/// <param name="Data">The data to write to the app's input stream</param>
	/// <param name="Length">Optional: Specifies to only write a certain amount of bytes. If 0, Data.Length is used instead.</param>
	/// <returns></returns>
	public void WriteToInput(byte[] Data, int Length = 0)
	{
		if (Length > Data.Length || Length < 0)
			throw new ArgumentOutOfRangeException(nameof(Length), "Specified length cannot be greater than actual buffer length or negative");

		if (IsInteractive)
		{
			throw new Exception("Cannot manually write to input stream when running in an interactive session");
		}
		else
		{
			//	InputStream.Write(Data, 0, Length > 0 ? Length : Data.Length);
			//	InputStream.Seek(0, SeekOrigin.Begin);
			//	InputStream.SetLength(Length > 0 ? Length : Data.Length);
		}
	}

	public static (int X, int Y) GetCoordsFromOffsetEx(Renderer r, int X, int Y, int Offset)
	{
		int NewX = (X + Offset) % r.Width;
		int OffY = (X + Offset) / r.Width;

		return (NewX, Y + OffY);
	}

	private Dimensions LastDimensions = new();
	private Dimensions CurrentDimensions = new();

	private bool DimensionsHaveChanged = false;

    private void ResizeRoutine()
    {
        Stopwatch ResizeTimer = new();

        Dimensions LastDimensions = Dimensions.Current;

        ResizeTimer.Restart();

        while (true)
        {
            Console.CursorVisible = false;

            var CurrentDimensions = Dimensions.Current;

            if (DimensionsAreDifferent(CurrentDimensions, LastDimensions))
                ResizeTimer.Restart();

            LastDimensions = CurrentDimensions;

            if (ResizeTimer.ElapsedMilliseconds >= 100)
            {
                ResizeTimer.Reset();
                return;
            }

            Thread.Sleep(100);
        }
    }

	private void MainLoop()
	{
		while (Running)
		{
			Renderer.FrameRateLimiterEnabled = FrameRateLimiterEnabled;

			long MainLoopStartTicks = Stopwatch.GetTimestamp();

			if (IsInteractive && DimensionsHaveChanged)
				ResizeRoutine();

			HandleInput();
			RenderLayers();

			HandleStatusMessages();

			if (lblCurrentStatusMessage.Visible)
				lblCurrentStatusMessage.Draw(Renderer);

			if (IsInteractive)
			{
				Console.CursorVisible = false;

				UpdateDimensions(ref CurrentDimensions);
				DimensionsHaveChanged = DimensionsAreDifferent(CurrentDimensions, LastDimensions);
				LastDimensions = CurrentDimensions;
			}

			CurrentFPS++;
			MainLoopElapsed = Stopwatch.GetElapsedTime(MainLoopStartTicks);

			// Frame rate limiter
			var FrameRateLimiterStartTicks = Stopwatch.GetTimestamp();

			if (FrameRateLimiterEnabled) // TODO (Carson): Somehow make this better
			{
				Thread.Sleep(10);
			}
		}
	}

	private void HandleInput()
	{
		if (InputBuffer.IsEmpty)
			return;

		InputBuffer.TryDequeue(out var evt);

		if (InputHooks.Count != 0)
			foreach (var hook in InputHooks)
				if (!hook(evt)) return;

		foreach (var l in ActiveLayers)
		{
			if (l is not null)
				foreach (var w in l.Widgets)
					w.OnAllInput(evt);

			if (l is not null && l.KeyActions.TryGetValue(evt, out var LayerKeyAction))
			{
				if (!LayerKeyAction(evt)) return;
				else break;
			}
		}

		// Global KeyActions take precedence before focused widgets
		if (GlobalKeyActions.TryGetValue(evt, out var GlobalKeyAction))
		{
			if (!GlobalKeyAction(evt)) return;
		}
		else
		{
			FocusedWidget?.OnInput(evt);
		}


	}

	private void RenderLayers()
	{
		// I wish I had a way to go down
		// The humble staircase:

		foreach (var l in ActiveLayers)
			if (l is not null)
				foreach (var w in l.Widgets)
					if (w.Visible) w.Draw(Renderer);

		Renderer.Flush();
	}

    public void AddLayer(string ID, Layer p)
    {
        if (ID == "")
            throw new Exception("ID cannot be empty");

		p.Instance = this;
        Layers.Add(ID, p);
    }

    /// <summary>
    /// Retrieves a layer object from the internal dictionary of layers. Can return null.
    /// </summary>
    /// <param name="ID">ID of the layer object to retrieve</param>
    /// <returns>The layer with the specified ID or null if the ID does not correspond to any layer</returns>
    public Layer GetLayer(string ID) => Layers.FirstOrDefault(kvp => kvp.Key == ID).Value;

    public T GetLayer<T>() where T : Layer
    {
        Layer l = Layers.Values.FirstOrDefault(t => t.GetType() == typeof(T));

        if (l is null)
            return null;

        try
        {
            T temp = l as T;
            return temp;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public T GetLayer<T>(string ID) where T : Layer
    {
        Layer l = Layers.FirstOrDefault(kvp => kvp.Key == ID).Value;

        if (l is null)
            return null;

        try
        {
            return l as T;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public Layer GetLayer(int ZIndex)
    {
        bool ZIndexInvalid = ZIndex < 0 || ZIndex >= ActiveLayers.Length;

        if (ZIndexInvalid)
            return null;

        return ActiveLayers[ZIndex];
    }

    /// <summary>
    /// Sets a layer with the specified index to a layer with the specified ID. ID can be left empty to just hide the layer at the specified index.
    /// </summary>
    /// <param name="ID">The ID of the layer that was added with AddLayer(string, Layer). If left as default, it will hide the layer and not show anything in its place.</param>
    /// <param name="ZIndex">The Z Index to draw the layer in. Ranges from 0 to LayerCount - 1 inclusive. Layers with higher Z values are displayed over top of those with smaller ones.</param>
    public void SetLayer(int ZIndex, string ID = "")
    {
        bool EmptyID = ID == "";

        if (!Layers.ContainsKey(ID) && !EmptyID)
            return;

        bool ZIndexInvalid = ZIndex < 0 || ZIndex >= ActiveLayers.Length;

        if (ZIndexInvalid)
            return;

        ActiveLayers[ZIndex]?.Active = false;
        ActiveLayers[ZIndex]?.OnHide(this);
        ActiveLayers[ZIndex] = null;

        if (EmptyID)
            return;

        Layer layer = Layers[ID];

        ActiveLayers[ZIndex] = layer;
        layer.ZIndex = ZIndex;
        layer.OnShow(this);
		layer.Active = true;
    }

    public bool IsLayerVisible(string ID)
    {
        if (!Layers.TryGetValue(ID, out Layer value))
            return false;

        return ActiveLayers.Contains(value);
    }

    /// <summary>
    /// Initiates a center-screen status message to display for the specified time
    /// </summary>
    /// <param name="Message">The message content</param>
    /// <param name="Time">The time that this message will be on the screen</param>
    public void DoStatusMessage(string Message, TimeSpan Time, bool Flashing = true) => 
		PendingStatusMessages.Enqueue(new(Message, Time, Flashing));

	/// <summary>
	/// Initiates a center-screen status message to display for the specified time
	/// </summary>
	/// <param name="Message">The message content</param>
	/// <param name="Time">The time that this message will be on the screen</param>
	/// <param name="Foreground">The message foreground color</param>
	/// <param name="Background">The message background color</param>
	public void DoStatusMessage(string Message, TimeSpan Time, Color24 Foreground, Color24 Background, bool Flashing = true) =>
		PendingStatusMessages.Enqueue(new(Message, Time, Foreground, Background, Flashing));

	public void EndCurrentStatusMessage()
	{
		lblCurrentStatusMessage.Visible = false;
		CurrentStatusMessage = null;
	}

	public void ClearAllStatusMessages(bool IncludingCurrent)
	{
		if (IncludingCurrent) EndCurrentStatusMessage();

		PendingStatusMessages.Clear();
	}

	/// <summary>
	/// Blocking call. Executes the current application.
	/// </summary>
	public void Run()
	{
		Running = true;
		FPSIntervalTimer.Start();

		// Start background worker thread
		Hv2Worker.Start();

		// Start mainloop
        MainLoop();
	}
	
	public void SignalExit()
	{
		if (IsInteractive)
			TerminalSession.Dispose();

		Running = false;
		FPSIntervalTimer.Stop();
		Hv2Worker.Join();
	}

	public void RefreshRenderer() => Renderer.Refresh();
}