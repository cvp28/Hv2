global using Keybind = (System.ConsoleKey Key, System.ConsoleModifiers Modifiers);

using System.Text;
using System.Diagnostics;
using System.Runtime.CompilerServices;

using Cosmo;

namespace Hv2;

public partial class Hv2App
{
	public int WindowWidth { get; private set; }
	public int WindowHeight { get; private set; }

	public Renderer Renderer;
	public readonly Dictionary<string, Layer> Layers = [];
	private Layer[] ActiveLayers;

	private Widget _FocusedWidget;

	public Widget FocusedWidget
	{
		get => _FocusedWidget;

		set
		{
			_FocusedWidget?.OnDefocused();
			_FocusedWidget = value;
			_FocusedWidget?.OnFocused();
		}
	}

	public Dictionary<Keybind, Action<ConsoleKeyInfo>> GlobalKeyActions;
	public List<Action<ConsoleKeyInfo>> InputHooks;

	private bool Running = false;

	private System.Timers.Timer FPSIntervalTimer;

	private int CurrentFPS;
	public int LastFPS { get; private set; }

    /// <summary>
    /// <para>Sleeps for the value specified in FrameLimiterMs after each mainloop iteration</para>
    /// </summary>
    public bool FrameRateLimiterEnabled { get; set; }
    public int FrameRateLimiterMs { get; set; }

	private TimeSpan MainLoopElapsed;			// Measures MainLoop execution time
	private TimeSpan FrameLimiterElapsed;	// Measures time spent sleeping (if FrameRateLimiter is enabled)

	public Hv2App(int LayerCount, bool FrameRateLimiterEnabled = false, int FrameRateLimiterMs = 10)
	{
		Renderer = new();

		GlobalKeyActions = [];
		InputHooks = [];

		ActiveLayers = new Layer[LayerCount];

		WindowWidth = Console.WindowWidth;
		WindowHeight = Console.WindowHeight;

		InputBuffer = new();

		Console.OutputEncoding = Encoding.UTF8;

		Hv2Worker = new(Hv2WorkerProc);

		FPSIntervalTimer = new() { Interval = 1000 };
		FPSIntervalTimer.Elapsed += (obj, args) =>
		{
			LastFPS = CurrentFPS;
			CurrentFPS = 0;
		};

		LastFPS = 0;
		CurrentFPS = 0;

		MainLoopElapsed = TimeSpan.Zero;
		FrameLimiterElapsed = TimeSpan.Zero;

        this.FrameRateLimiterEnabled = FrameRateLimiterEnabled;
		this.FrameRateLimiterMs = FrameRateLimiterMs;

		// Enable VT processing manually on Windows (just in case we are running on an old version)
        if (OperatingSystem.IsWindows())
        {
            IntPtr hOut = k32GetStdHandle(-11);

            k32GetConsoleMode(hOut, out uint mode);
            mode |= 4;
            k32SetConsoleMode(hOut, mode);
        }
	}

	public (int X, int Y) GetCoordsFromOffsetEx(int X, int Y, int Offset)
	{
		int NewX = (X + Offset) % WindowWidth;
		int OffY = (X + Offset) / WindowWidth;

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

			MainLoopElapsed = ExecuteTimed(delegate
			{
                if (DimensionsHaveChanged)
                {
                    // Ensure we have the absolute latest window dimensions for the following check
                    var CurrentDimensions = Dimensions.Current;

                    // Only resize the renderer if there will actually be any renderable space
                    if (CurrentDimensions.WindowWidth > 0 && CurrentDimensions.WindowHeight > 0)
                        Renderer.Resize();

                    Console.CursorVisible = false;

                    Thread.Sleep(500);
                }

                HandleInput();  // Do input
                RenderLayers(); // Do rendering

                // Render current status message if set (label being visible means the message should be set)
                if (lblCurrentStatusMessage.Visible)
                    lblCurrentStatusMessage.Draw(Renderer);
            });

			FrameLimiterElapsed = ExecuteTimed(delegate
			{
                if (FrameRateLimiterEnabled)
                    Thread.Sleep(FrameRateLimiterMs);
			});

			CurrentFPS++;
		}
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
				hook(cki);

		foreach (var l in ActiveLayers)
			if (l.KeyActions.TryGetValue((cki.Key, cki.Modifiers), out var LayerKeyAction))
			{
				LayerKeyAction(cki);
				break;
			}

		// Global KeyActions take precedence before focused widgets
		if (GlobalKeyActions.TryGetValue((cki.Key, cki.Modifiers), out var GlobalKeyAction))
		{
			GlobalKeyAction(cki);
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
    public void SetLayer(int ZIndex, string ID = "", params dynamic[] Args)
    {
        bool EmptyID = ID == "";

        if (!Layers.ContainsKey(ID) && !EmptyID)
            return;

        bool ZIndexInvalid = ZIndex < 0 || ZIndex >= ActiveLayers.Length;

        if (ZIndexInvalid)
            return;

        ActiveLayers[ZIndex]?.OnHide();
        ActiveLayers[ZIndex] = null;

        ActiveLayers[ZIndex] = Layers[ID];
        ActiveLayers[ZIndex].ZIndex = ZIndex;

        Layers[ID].OnShow(Args);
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

	private Action PlatformEnableHighResolutionTiming = OperatingSystem.IsWindows() ?
		delegate	// Windows Impl
		{
			winmmTimeBeginPeriod(1);
		}
		:
		delegate	// Unix Impl
		{
            // empty for now :P
        };

	private Action PlatformDisableHighResolutionTiming = OperatingSystem.IsWindows() ?
        delegate    // Windows Impl
        {
            winmmTimeEndPeriod(1);
        }
		:
        delegate    // Unix Impl
        {
			// empty for now :P
        };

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