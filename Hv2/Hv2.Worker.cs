using System.Threading.Channels;
using System.Diagnostics;
using System.Collections.Concurrent;

using Cosmo;

namespace Hv2;
using Input;

public partial class Hv2App
{
	private readonly Thread Hv2Worker;

    // If we're running directly in an interactive terminal, this terminal session should be used
    // Else, if we're running in "headless" mode (input/output redirected), use streams below
    private readonly VTTerminalSession TerminalSession;

    private readonly VTInputParser InputParser;

    /// <summary>
    /// Denotes if the current app is running directly in an interactive terminal (not headless)
    /// </summary>
    public readonly bool IsInteractive;

    //private readonly Channel<byte> InputStream;

	internal readonly ConcurrentQueue<InputEvent> InputBuffer = [];

	private void Hv2WorkerProc()
	{
		while (Running)
		{
            //  if (InputStream.Reader.TryRead(out byte b))
            //      InputParser.Feed(b);

            InputFunc(out var Buffer);

            if (Buffer is null)
            {
				Thread.Sleep(10);
				continue;
            }

            foreach (var b in Buffer)
                InputParser.Feed(b);

            // If we made it out of the previous loop with a pending escape, we'll assume the user pressed the Escape key
            // I believe this is a safe assumption because other input types should come in as whole sequences that will be read continuously to their end
            // If a single 0x1B sequence makes it to this point, it should be an authentic Escape keypress and not just a sequence being cutoff
            if (InputParser.HasPendingEscape)
                InputParser.FlushEscape();

            while (InputParser.TryReadEvent(out var evt))
                InputBuffer.Enqueue(evt);

            Thread.Sleep(10);
		}
	}

    private static bool DimensionsAreDifferent(Dimensions d, Dimensions d2)
    {
        bool WindowWidthChanged = d.WindowWidth != d2.WindowWidth;
        bool WindowHeightChanged = d.WindowHeight != d2.WindowHeight;
        bool BufferWidthChanged = d.BufferWidth != d2.BufferWidth;
        bool BufferHeightChanged = d.BufferHeight != d2.BufferHeight;

        return WindowWidthChanged || WindowHeightChanged || BufferWidthChanged || BufferHeightChanged;
    }

    private static void UpdateDimensions(ref Dimensions d)
    {
        d.WindowWidth = Console.WindowWidth;
        d.WindowHeight = Console.WindowHeight;
        d.BufferWidth = Console.BufferWidth;
        d.BufferHeight = Console.BufferHeight;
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
    }
}
