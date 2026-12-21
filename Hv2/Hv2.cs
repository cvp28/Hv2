using System.Diagnostics;
using System.Collections.Frozen;
using System.Collections.Concurrent;

using Cosmo;

namespace Hv2;

using Input;
using Widgets;

public partial class Hv2App
{
	public int Width => Renderer.Width;
	public int Height => Renderer.Height;

	public readonly RendererBase Renderer;
	private readonly Dictionary<string, Layer> Layers = [];
	private readonly Layer[] ActiveLayers = [];

	public Widget FocusedWidget
	{
		get;

		set
		{
			field?.OnDefocused();
			field = value;
			field?.OnFocused();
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
	public bool FrameRateLimiterEnabled {
		get;
		set
		{
			Renderer.FrameRateLimiterEnabled = value;
			field = value;
		}
	}

	public TimeSpan MainLoopElapsed { get; private set; }			// Measures MainLoop execution time
	public TimeSpan FrameRateLimiterElapsed { get; private set; }    // Measures time spent sleeping (if FrameRateLimiter is enabled)

	public delegate bool InputDelegate(out byte[] Buffer);
	private readonly InputDelegate TryGetInput;

	private Hv2App(int LayerCount, bool IsInteractive, int Width, int Height, InputDelegate InputDelegate, RendererBase.OutputDelegate OutputDelegate, bool MultithreadedRenderingEnabled = true)
	{
		this.IsInteractive = IsInteractive;

		if (IsInteractive)
		{
			TerminalSession = VTTerminalSession.Open();

			Console.InputEncoding = System.Text.Encoding.UTF8;
			Console.OutputEncoding = System.Text.Encoding.UTF8;

			TryGetInput = ReadFromStdin;

			Console.CursorVisible = false;

			if (MultithreadedRenderingEnabled)
				Renderer = new MultiThreadedRenderer(Console.WindowWidth, Console.WindowHeight);
			else
				Renderer = new SingleThreadedRenderer(Console.WindowWidth, Console.WindowHeight);
		}
		else
		{
			TryGetInput = InputDelegate;

			if (MultithreadedRenderingEnabled)
				Renderer = new MultiThreadedRenderer(Width, Height, OutputDelegate);
			else
				Renderer = new SingleThreadedRenderer(Width, Height, OutputDelegate);
		}

		InputParser = new(16 * 1024 * 1024);

		GlobalKeyActions = [];
		InputHooks = [];

		ActiveLayers = new Layer[LayerCount];

		DispatchQueue = FrozenDictionary.Create<DispatchPoint, ConcurrentQueue<Action>>([
			new(DispatchPoint.BeforeSizing, new()),
			new(DispatchPoint.AfterSizing, new()),

			new(DispatchPoint.BeforeInput, new()),
			new(DispatchPoint.AfterInput, new()),

			new(DispatchPoint.BeforeRendering, new()),
			new(DispatchPoint.AfterRendering, new()),

			new(DispatchPoint.BeforeStatusMessages, new()),
			new(DispatchPoint.AfterStatusMessages, new())
		]);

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

	public static Hv2App CreateInteractive(int LayerCount = 3, bool Multithreaded = true)
		=> new(LayerCount, true, Console.WindowWidth, Console.WindowHeight, null, null, Multithreaded);

	public static Hv2App CreateHeadless(int Width, int Height, InputDelegate InputDelegate, RendererBase.OutputDelegate OutputDelegate, int LayerCount = 3, bool Multithreaded = true)
		=> new(LayerCount, false, Width, Height, InputDelegate, OutputDelegate, Multithreaded);

	private const int StdinReadBufferSizeBytes = 4096;

	private bool ReadFromStdin(out byte[] Buffer)
	{
		Span<byte> buf = stackalloc byte[StdinReadBufferSizeBytes];
		int read = Console.OpenStandardInput().Read(buf);

		if (read == 0)
		{
			Buffer = null;
			return false;
		}

		Buffer = new byte[read];
		buf[..read].CopyTo(Buffer);

		return true;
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

	public static (int X, int Y) GetCoordsFromOffsetEx(RendererBase r, int X, int Y, int Offset)
	{
		int NewX = (X + Offset) % r.Width;
		int OffY = (X + Offset) / r.Width;

		return (NewX, Y + OffY);
	}

	private ConsoleDimensions LastDimensions = new();
	private ConsoleDimensions CurrentDimensions = new();

    private static void ResizeRoutine()
    {
        Stopwatch ResizeTimer = new();

        var LastDimensions = new ConsoleDimensions();

        ResizeTimer.Restart();

        while (true)
        {
            Console.CursorVisible = false;

            var CurrentDimensions = new ConsoleDimensions();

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

			HandleConsoleDimensions();
			HandleInput();
			RenderLayers();
			HandleStatusMessages();

			Renderer.Flush();

			CurrentFPS++;
			MainLoopElapsed = Stopwatch.GetElapsedTime(MainLoopStartTicks);

			// Lazy frame limiter implementation but whatever
			if (FrameRateLimiterEnabled) Thread.Sleep(10);
		}
	}

	private long LastDimensionsCheck = 0;

	private static bool DimensionsAreDifferent(ConsoleDimensions d, ConsoleDimensions d2)
	{
		bool WindowWidthChanged = d.WindowWidth != d2.WindowWidth;
		bool WindowHeightChanged = d.WindowHeight != d2.WindowHeight;
		bool BufferWidthChanged = d.BufferWidth != d2.BufferWidth;
		bool BufferHeightChanged = d.BufferHeight != d2.BufferHeight;

		return WindowWidthChanged || WindowHeightChanged || BufferWidthChanged || BufferHeightChanged;
	}

	private void HandleConsoleDimensions()
	{
		EmptyDispatchQueue(DispatchPoint.BeforeSizing);

		if (IsInteractive && Stopwatch.GetElapsedTime(LastDimensionsCheck).TotalMilliseconds >= 250)
		{
			Console.CursorVisible = false;

			CurrentDimensions = new();

			if (DimensionsAreDifferent(CurrentDimensions, LastDimensions))
				ResizeRoutine();

			LastDimensions = CurrentDimensions;
			LastDimensionsCheck = Stopwatch.GetTimestamp();
		}

		EmptyDispatchQueue(DispatchPoint.AfterSizing);
	}

	private void HandleInput()
	{
		EmptyDispatchQueue(DispatchPoint.BeforeInput);

		if (InputBuffer.IsEmpty)
			return;

		// Process as many input events as are available in this frame to keep things responsive when frame rate is limited
		while (InputBuffer.TryDequeue(out var evt))
		{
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

		EmptyDispatchQueue(DispatchPoint.AfterInput);
	}

	private void RenderLayers()
	{
		EmptyDispatchQueue(DispatchPoint.BeforeRendering);

		// I wish I had a way to go down
		// The humble staircase:

		foreach (var l in ActiveLayers)
			if (l is not null)
				foreach (var w in l.Widgets)
					if (w.Visible) w.Draw(Renderer);

		EmptyDispatchQueue(DispatchPoint.AfterRendering);
	}

	private readonly ConcurrentQueue<StatusMessage> PendingStatusMessages = [];

	private StatusMessage CurrentStatusMessage;
	private long CurrentStatusMessageStartingTimestamp;
	private readonly Label lblCurrentStatusMessage = new(0, 0, string.Empty) { Visible = false };     // We just use a label internally to display status messages

	public TimeSpan StatusMessageFlashInterval = TimeSpan.FromSeconds(0.5);

	private long StatusMessageLastFlash;
	private bool FlashToggle = false;

	private void HandleStatusMessages()
	{
		EmptyDispatchQueue(DispatchPoint.BeforeStatusMessages);

		if (CurrentStatusMessage is null)
		{
			if (PendingStatusMessages.IsEmpty) return;

			PendingStatusMessages.TryDequeue(out CurrentStatusMessage);

			lblCurrentStatusMessage.Text = CurrentStatusMessage.Message;
			lblCurrentStatusMessage.Foreground = CurrentStatusMessage.Foreground;
			lblCurrentStatusMessage.Background = CurrentStatusMessage.Background;

			lblCurrentStatusMessage.X = (Renderer.Width / 2) - (CurrentStatusMessage.Message.Length / 2);
			lblCurrentStatusMessage.Y = Renderer.Width / 2;

			lblCurrentStatusMessage.Visible = true;

			CurrentStatusMessageStartingTimestamp = Stopwatch.GetTimestamp();
			StatusMessageLastFlash = CurrentStatusMessageStartingTimestamp;
		}
		else
		{
			var StatusMessageElapsed = Stopwatch.GetElapsedTime(CurrentStatusMessageStartingTimestamp);

			if (CurrentStatusMessage.Flashing)
			{
				var LastFlashElapsed = Stopwatch.GetElapsedTime(StatusMessageLastFlash);

				if (LastFlashElapsed >= StatusMessageFlashInterval)
				{
					FlashToggle = !FlashToggle;
					StatusMessageLastFlash = Stopwatch.GetTimestamp();
				}

				lblCurrentStatusMessage.Foreground = FlashToggle ? Color24.White : CurrentStatusMessage.Foreground;
			}

			if (StatusMessageElapsed >= CurrentStatusMessage.Time) EndCurrentStatusMessage();
		}

		if (lblCurrentStatusMessage.Visible)
			lblCurrentStatusMessage.Draw(Renderer);

		EmptyDispatchQueue(DispatchPoint.AfterStatusMessages);
	}

	// Somewhere a CPU cache just burst into flames
	private readonly FrozenDictionary<DispatchPoint, ConcurrentQueue<Action>> DispatchQueue = [];

	private void EmptyDispatchQueue(DispatchPoint When)
	{
		var Queue = DispatchQueue[When];

		while (Queue.TryDequeue(out var Action))
			Action();
	}

	public void Dispatch(Action Action, DispatchPoint When = DispatchPoint.BeforeSizing)
		=> DispatchQueue[When].Enqueue(Action);

	public void AddLayer<T>(string ID) where T : Layer, new()
    {
        if (ID == "")
            throw new Exception("ID cannot be empty");

		if (Layers.ContainsKey(ID))
			throw new Exception($"A layer with ID '{ID}' has already been added");

		T NewLayer = new() { Instance = this };
		NewLayer.InitializeWidgets();

        Layers.Add(ID, NewLayer);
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

		if (Renderer is MultiThreadedRenderer mtr)
			mtr.Join();

		FPSIntervalTimer.Stop();
		Hv2Worker.Join();
	}

	public void RefreshRenderer() => Renderer.Refresh();
}