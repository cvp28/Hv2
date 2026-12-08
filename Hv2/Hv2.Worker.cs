using System.Diagnostics;
using System.Collections.Concurrent;

using Cosmo;

namespace Hv2;

public partial class Hv2App
{
	private Thread Hv2Worker;
	
	internal ConcurrentQueue<ConsoleKeyInfo> InputBuffer;
	
	private void Hv2WorkerProc()
	{
		while (Running)
		{
			if (Console.KeyAvailable)
				InputBuffer.Enqueue(Console.ReadKey(true));

            HandleStatusMessages();

			Console.CursorVisible = false;

			WindowWidth = Console.WindowWidth;
			WindowHeight = Console.WindowHeight;

            UpdateDimensions(ref CurrentDimensions);
            DimensionsHaveChanged = DimensionsAreDifferent(CurrentDimensions, LastDimensions);
            LastDimensions = CurrentDimensions;

            Thread.Sleep(10);
		}
	}

    private bool DimensionsAreDifferent(Dimensions d, Dimensions d2)
    {
        bool WindowWidthChanged = d.WindowWidth != d2.WindowWidth;
        bool WindowHeightChanged = d.WindowHeight != d2.WindowHeight;
        bool BufferWidthChanged = d.BufferWidth != d2.BufferWidth;
        bool BufferHeightChanged = d.BufferHeight != d2.BufferHeight;

        return WindowWidthChanged || WindowHeightChanged || BufferWidthChanged || BufferHeightChanged;
    }

    private void UpdateDimensions(ref Dimensions d)
    {
        d.WindowWidth = Console.WindowWidth;
        d.WindowHeight = Console.WindowHeight;
        d.BufferWidth = Console.BufferWidth;
        d.BufferHeight = Console.BufferHeight;
    }

    private ConcurrentQueue<StatusMessage> PendingStatusMessages = [];

    private StatusMessage CurrentStatusMessage;
    private long CurrentStatusMessageStartingTimestamp;
    private Label lblCurrentStatusMessage = new(0, 0, string.Empty) { Visible = false };     // We just use a label internally to display status messages

    public TimeSpan StatusMessageFlashInterval = TimeSpan.FromSeconds(0.5);

    private long StatusMessageLastFlash;
    private bool FlashToggle = false;

    private void HandleStatusMessages()
    {
        if (CurrentStatusMessage is null)
        {
            if (!PendingStatusMessages.Any()) return;

            PendingStatusMessages.TryDequeue(out CurrentStatusMessage);

            lblCurrentStatusMessage.Text = CurrentStatusMessage.Message;
            lblCurrentStatusMessage.Foreground = CurrentStatusMessage.Foreground;
            lblCurrentStatusMessage.Background = CurrentStatusMessage.Background;

            lblCurrentStatusMessage.X = (WindowWidth / 2) - (CurrentStatusMessage.Message.Length / 2);
            lblCurrentStatusMessage.Y = WindowHeight / 2;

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
