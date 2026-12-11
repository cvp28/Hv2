global using Keybind = (System.ConsoleKey Key, System.ConsoleModifiers Modifiers);

using System.Diagnostics;

using Cosmo;

namespace Hv2UI;

public partial class Hv2App
{
	public int Width => Renderer.Width;
	public int Height => Renderer.Height;

	public Renderer Renderer;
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

	public readonly Dictionary<Keybind, Func<ConsoleKeyInfo, bool>> GlobalKeyActions = [];
	public readonly List<Func<ConsoleKeyInfo, bool>> InputHooks = [];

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

	public Hv2App(int LayerCount = 3)
	{
		// Initialize based on whether or not Hv2 has been set up to write to stdout or not
		Renderer = new(Console.WindowWidth, Console.WindowHeight);

		GlobalKeyActions = [];
		InputHooks = [];

		ActiveLayers = new Layer[LayerCount];

		Hv2Worker = new(Hv2WorkerProc);

		FPSIntervalTimer = new() { Interval = 1000 };
		FPSIntervalTimer.Elapsed += (obj, args) =>
		{
			LastFPS = CurrentFPS;
			CurrentFPS = 0;
		};

		LastFPS = 0;
		CurrentFPS = 0;

		// Enable VT processing manually on Windows (just in case we are running on an old version)
        if (OperatingSystem.IsWindows())
        {
            IntPtr hOut = k32GetStdHandle(-11);

            k32GetConsoleMode(hOut, out uint mode);
            mode |= 4;
            k32SetConsoleMode(hOut, mode);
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
			CosmoRenderer.FrameRateLimiterEnabled = FrameRateLimiterEnabled;

			long MainLoopStartTicks = Stopwatch.GetTimestamp();

			MainLoopElapsed = ExecuteTimed(delegate
			{
				// Ensure we have the absolute latest window dimensions for the following check
				var CurrentDimensions = Dimensions.Current;

				// Only resize the renderer if there will actually be any renderable space
				if (CurrentDimensions.WindowWidth > 0 && CurrentDimensions.WindowHeight > 0)
					Renderer.Resize();

                    Console.CursorVisible = false;

                    Thread.Sleep(500);
                }

				Console.CursorVisible = false;
				Thread.Sleep(500);
			}
			if (lblCurrentStatusMessage.Visible)
				lblCurrentStatusMessage.Draw(Renderer);

			CurrentFPS++;
			MainLoopElapsed = Stopwatch.GetElapsedTime(MainLoopStartTicks);


			// Frame rate limiter
			var FrameRateLimiterStartTicks = Stopwatch.GetTimestamp();

			if (FrameRateLimiterEnabled) // TODO (Carson): Somehow make this better
            {
				Thread.Sleep(10);

				//	// Hardcoded 60 FPS limit for now
				//	var sleep_time = TimeSpan.FromSeconds(1.0 / 60) - MainLoopElapsed;
				//	
				//	if (sleep_time.Milliseconds > 0)
				//	{
				//		PlatformEnableHighResolutionTiming();
				//		Thread.Sleep((int)Math.Floor(sleep_time.TotalMilliseconds));
				//		PlatformDisableHighResolutionTiming();
				//	}
			}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]	// Avoid function call overhead for what is basically just a macro for simple timing
	private TimeSpan ExecuteTimed(Action Action)
	{
        var StartTicks = Stopwatch.GetTimestamp();
        Action();
        return Stopwatch.GetElapsedTime(StartTicks);
    }

	private void HandleInput()
	{
		if (InputBuffer.IsEmpty)
			return;

		InputBuffer.TryDequeue(out var cki);

		if (InputHooks.Count != 0)
			foreach (var hook in InputHooks)
				if (!hook(cki)) return;

		foreach (var l in ActiveLayers)
			if (l is not null && l.KeyActions.TryGetValue((cki.Key, cki.Modifiers), out var LayerKeyAction))
			{
				if (!LayerKeyAction(cki)) return;
				else break;
			}

		// Global KeyActions take precedence before focused widgets
		if (GlobalKeyActions.TryGetValue((cki.Key, cki.Modifiers), out var GlobalKeyAction))
		{
			if (!GlobalKeyAction(cki)) return;
		}
		else
		{
			FocusedWidget?.OnInput(cki);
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

        ActiveLayers[ZIndex]?.OnHide();
        ActiveLayers[ZIndex] = null;

        if (EmptyID)
            return;

        Layer layer = Layers[ID];
        ActiveLayers[ZIndex] = layer;
        layer.ZIndex = ZIndex;
        layer.OnShow();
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
		Running = false;
		FPSIntervalTimer.Stop();
	}

	public void RefreshRenderer() => Renderer.Refresh();
}